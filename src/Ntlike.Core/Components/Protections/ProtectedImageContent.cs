using System.Text.RegularExpressions;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Components.Protections;

/// <summary>Élément d'une fonction protégée trouvé dans une image.</summary>
/// <param name="List">Nature.</param>
/// <param name="Key">Nom sans version : une mise à jour ne change pas l'élément.</param>
/// <param name="Name">Nom dans l'image.</param>
/// <param name="Active">Faux pour un service désactivé, une capacité ou une fonctionnalité non installée.</param>
public sealed record ProtectedItem(RemovalList List, string Key, string Name, bool Active);

/// <summary>Services et chemins retirés par un preset, protections et niveau appliqués (motifs, <c>!</c> compris).</summary>
public sealed record RequestedRemovals(IReadOnlyList<string> Services, IReadOnlyList<string> Paths)
{
    /// <summary>Retraits que rien n'empêche d'après le catalogue seul.</summary>
    public static RequestedRemovals Of(Preset preset) =>
        new(RemovalPatterns.Normalize(RemovalLists.Of(preset, RemovalList.Services)), RemovalPatterns.Normalize(RemovalLists.Of(preset, RemovalList.Paths)));

    /// <summary>Vrai pour un élément que ces retraits désignent.</summary>
    internal Func<ProtectedItem, bool> Matcher()
    {
        var services = RemovalPatterns.Parse(Services);
        var paths = RemovalPatterns.Parse(Paths);
        var removed = paths.Remove.Select(Relative).ToList();
        var kept = paths.Keep.Select(Relative).ToList();
        return item => item.List switch
        {
            RemovalList.Services => services.Match(item.Name) is not null,
            RemovalList.Paths => removed.Exists(p => ProtectedPaths.IsInside(item.Name, p))
                && !kept.Exists(p => ProtectedPaths.IsInside(item.Name, p) || ProtectedPaths.IsInside(p, item.Name)),
            _ => false,
        };

        static string Relative(string path) => ImagePathGuard.Check(path).RelativePath ?? path;
    }
}

/// <summary>Ce qu'une image contient des fonctions protégées, lu dans ses ruches, ses dossiers et par DISM.</summary>
public sealed partial record ProtectedImageContent
{
    private static readonly RemovalList[] Lists =
    [
        RemovalList.Appx, RemovalList.SystemApps, RemovalList.Capabilities, RemovalList.Features, RemovalList.Packages, RemovalList.Services, RemovalList.Paths, RemovalList.Tasks,
        RemovalList.InboxDrivers,
    ];

    /// <summary>Éléments de chaque fonction, par identifiant.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<ProtectedItem>> Functions { get; init; } = new Dictionary<string, IReadOnlyList<ProtectedItem>>();

    /// <summary>Listes illisibles dans cette image.</summary>
    public IReadOnlyList<RemovalList> Unread { get; init; } = [];

    /// <summary>
    /// Lit une image montée. Sans <paramref name="dism"/>, applications, capacités et fonctionnalités ne sont pas lues. Les services
    /// et les fichiers de <paramref name="source"/> sont cherchés même si ce qui menait à eux n'est plus là.
    /// </summary>
    public static async Task<ProtectedImageContent> ReadAsync(
        IReadOnlyList<ProtectedFunction> functions,
        IImageInventory inventory,
        IDismService? dism,
        string imageRoot,
        CancellationToken cancellationToken,
        ProtectedImageContent? source = null)
    {
        ArgumentNullException.ThrowIfNull(functions);
        ArgumentNullException.ThrowIfNull(inventory);
        var items = functions.ToDictionary(f => f.Id, _ => new List<ProtectedItem>(), StringComparer.OrdinalIgnoreCase);
        var unread = new List<RemovalList>();
        var image = DismImageRef.Offline(imageRoot);
        var serviceFiles = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var list in Lists)
        {
            var concerned = functions.Where(f => Concerns(f, list)).ToList();
            if (concerned.Count == 0)
            {
                continue;
            }

            if (dism is null && list is (RemovalList.Appx or RemovalList.Capabilities or RemovalList.Features))
            {
                unread.Add(list);
                continue;
            }

            try
            {
                switch (list)
                {
                    case RemovalList.Paths:
                        await ReadPathsAsync(concerned).ConfigureAwait(false);
                        break;
                    case RemovalList.Services:
                        AddServices(concerned, await inventory.GetServicesAsync(imageRoot, cancellationToken).ConfigureAwait(false));
                        break;
                    default:
                        foreach (var (item, names) in await ReadListAsync(list).ConfigureAwait(false))
                        {
                            foreach (var function in concerned.Where(f => f.Needs(list, names)))
                            {
                                items[function.Id].Add(item);
                            }
                        }

                        break;
                }
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                unread.Add(list);
            }
        }

        return new ProtectedImageContent
        {
            Functions = items.ToDictionary(i => i.Key, i => (IReadOnlyList<ProtectedItem>)i.Value.DistinctBy(x => (x.List, x.Key.ToUpperInvariant(), x.Active)).ToList(), StringComparer.OrdinalIgnoreCase),
            Unread = unread,
        };

        async Task<IEnumerable<(ProtectedItem Item, string?[] Names)>> ReadListAsync(RemovalList list) => list switch
        {
            RemovalList.Appx => (await dism!.GetProvisionedAppxAsync(image, cancellationToken).ConfigureAwait(false))
                .Select(a => (new ProtectedItem(list, a.DisplayName, a.DisplayName, true), new string?[] { a.DisplayName, a.PackageName })),
            RemovalList.Capabilities => (await dism!.GetCapabilitiesAsync(image, cancellationToken).ConfigureAwait(false))
                .Select(c => (new ProtectedItem(list, WithoutVersion(c.Name), c.Name, c.State is InstallState.Installed or InstallState.InstallPending), new string?[] { c.Name })),
            RemovalList.Features => (await dism!.GetFeaturesAsync(image, cancellationToken).ConfigureAwait(false))
                .Select(f => (new ProtectedItem(list, f.Name, f.Name, f.State is FeatureState.Enabled or FeatureState.EnablePending), new string?[] { f.Name })),
            RemovalList.Packages => (await inventory.GetPackagesAsync(imageRoot, cancellationToken).ConfigureAwait(false)).Where(p => p.IsInstalled)
                .Select(p => (new ProtectedItem(list, WithoutVersion(p.Identity), p.Identity, true), new string?[] { p.Identity })),
            RemovalList.SystemApps => (await inventory.GetSystemAppsAsync(imageRoot, cancellationToken).ConfigureAwait(false))
                .Select(a => (new ProtectedItem(list, a.FolderName, a.FolderName, true), new[] { a.FolderName, a.PackageFullName })),
            RemovalList.Tasks => (await inventory.GetTasksAsync(imageRoot, cancellationToken).ConfigureAwait(false))
                .Select(t => (new ProtectedItem(list, t.Path, t.Path, true), new string?[] { t.Path })),
            _ => (await inventory.GetDriversAsync(imageRoot, cancellationToken).ConfigureAwait(false)).Where(d => d.IsInbox)
                .Select(d => (new ProtectedItem(list, d.InfName, d.InfName, true), new string?[] { d.InfName })),
        };

        IEnumerable<ProtectedItem> Origin(ProtectedFunction function, RemovalList list) =>
            source?.Functions.GetValueOrDefault(function.Id)?.Where(i => i.List == list) ?? [];

        // Un service protégé emporte ceux dont il dépend, comme lors des retraits.
        void AddServices(List<ProtectedFunction> concerned, IReadOnlyList<ImageServiceInfo> services)
        {
            var needs = new ServiceNeeds(services);
            foreach (var function in concerned)
            {
                // Un service d'origine reste compté même si celui qui en dépendait n'est plus là.
                var needed = needs.Of(function).UnionBy(services.IntersectBy(Origin(function, RemovalList.Services).Select(i => i.Name), s => s.Name, StringComparer.OrdinalIgnoreCase), s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
                items[function.Id].AddRange(needed.Select(s => new ProtectedItem(RemovalList.Services, s.Name, s.Name, s.StartMode != ServiceStartMode.Disabled)));
                serviceFiles[function.Id] = needed.SelectMany(ServiceNeeds.FilesOf).ToList();
            }
        }

        async Task ReadPathsAsync(List<ProtectedFunction> concerned)
        {
            var folders = new Dictionary<string, IReadOnlyList<ImageFileInfo>>(StringComparer.OrdinalIgnoreCase);
            foreach (var function in concerned)
            {
                var paths = function.Paths.Concat(function.Folders).Concat(serviceFiles.GetValueOrDefault(function.Id) ?? []).Concat(Origin(function, RemovalList.Paths).Select(i => i.Name));
                foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var separator = path.LastIndexOf('\\');
                    var parent = separator < 0 ? string.Empty : path[..separator];
                    if (!folders.TryGetValue(parent, out var content))
                    {
                        folders[parent] = content = await ListAsync(parent).ConfigureAwait(false);
                    }

                    items[function.Id].AddRange(content.Where(f => Wildcard.IsMatch(f.Name, path[(separator + 1)..])).Select(f => new ProtectedItem(RemovalList.Paths, f.RelativePath, f.RelativePath, true)));
                }
            }
        }

        async Task<IReadOnlyList<ImageFileInfo>> ListAsync(string folder)
        {
            try
            {
                return await inventory.ListFolderAsync(imageRoot, folder, cancellationToken).ConfigureAwait(false);
            }
            catch (DirectoryNotFoundException)
            {
                return [];
            }
        }
    }

    /// <summary>Compare une image à son contenu d'origine ; sans celui-ci, dit seulement ce qui est présent.</summary>
    /// <param name="functions">Fonctions protégées.</param>
    /// <param name="source">Contenu lu avant les retraits, ou null.</param>
    /// <param name="kept">Retraits du preset non faits (<see cref="EffectiveRemovals.Kept"/>).</param>
    /// <param name="requested">
    /// Services et chemins que le preset retire encore : ce qui reste d'eux est conservé parce qu'un service de la fonction en a besoin,
    /// ce que seule l'image dit.
    /// </param>
    public ProtectionReport Compare(
        IReadOnlyList<ProtectedFunction> functions, ProtectedImageContent? source, IReadOnlyList<KeptRemoval>? kept = null, RequestedRemovals? requested = null)
    {
        ArgumentNullException.ThrowIfNull(functions);
        var unread = Unread.Union(source?.Unread ?? []).ToList();
        var isRequested = requested?.Matcher() ?? (_ => false);
        return new ProtectionReport
        {
            Unread = unread,
            Functions = functions.Select(function =>
            {
                var now = Functions.GetValueOrDefault(function.Id) ?? [];
                var before = source?.Functions.GetValueOrDefault(function.Id);
                var present = now.ToLookup(i => (i.List, i.Key.ToUpperInvariant()));
                var missing = (before ?? []).Where(i => i.Active && !unread.Contains(i.List))
                    .Select(i => (Item: i, Found: present[(i.List, i.Key.ToUpperInvariant())].ToList()))
                    .Where(i => !i.Found.Exists(f => f.Active))
                    .Select(i => new MissingProtectedItem(i.Item.List, i.Item.Name, i.Found.Count > 0))
                    .ToList();
                return new ProtectedFunctionResult(function.Id, function.Name, State(before, now, missing.Count))
                {
                    ItemCount = now.Count(i => i.Active),
                    Missing = missing,
                    Unread = unread.Where(l => Concerns(function, l)).ToList(),
                    NotInstalled = now.Where(i => !i.Active && i.List is (RemovalList.Capabilities or RemovalList.Features) && !missing.Exists(m => m.Name == i.Name)).Select(i => i.Name).ToList(),
                    Kept = (kept ?? []).Where(k => k.Function.Id == function.Id && IsPresent(k, now)).Select(k => k.Name)
                        .Concat(now.Where(isRequested).Select(i => i.Name)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                };
            }).ToList(),
        };

        static ProtectionState State(IReadOnlyList<ProtectedItem>? before, IReadOnlyList<ProtectedItem> now, int missing) =>
            missing > 0 ? ProtectionState.Incomplete
            : (before ?? now).All(i => !i.Active) && now.All(i => !i.Active) ? ProtectionState.Absent
            : before is null ? ProtectionState.Present
            : ProtectionState.Complete;
    }

    private static bool Concerns(ProtectedFunction function, RemovalList list) =>
        function.Of(list).Count > 0 || (list == RemovalList.Paths && function.Folders.Count + function.Services.Count > 0);

    /// <summary>« Conservé » n'est dit que de ce que l'image contient.</summary>
    private static bool IsPresent(KeptRemoval kept, IReadOnlyList<ProtectedItem> items) =>
        kept.IsOption || items.Any(i => i.List == kept.List && (kept.List == RemovalList.Paths
            ? ProtectedPaths.IsInside(kept.Removal, i.Name) || ProtectedPaths.IsInside(i.Name, kept.Removal)
            : Wildcard.IsMatch(i.Name, kept.Removal) || Wildcard.IsMatch(i.Name, kept.Name + "*")));

    /// <summary>
    /// <c>nom~jeton~architecture~langue~version</c> sans la version, ni le numéro que la pile de maintenance porte dans son nom
    /// (<c>Package_for_ServicingStack_5074</c>) : chaque mise à jour la remplace par une autre.
    /// </summary>
    private static string WithoutVersion(string identity)
    {
        var separator = identity.LastIndexOf('~');
        return ServicingStackNumber().Replace(separator < 0 ? identity : identity[..separator], string.Empty);
    }

    [GeneratedRegex(@"(?<=^Package_for_ServicingStack)_\d+(?=~|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ServicingStackNumber();
}
