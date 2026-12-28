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

/// <summary>Ce qu'une image contient des fonctions protégées, lu dans ses ruches, ses dossiers et par DISM.</summary>
public sealed partial record ProtectedImageContent
{
    private static readonly RemovalList[] Lists =
    [
        RemovalList.Appx, RemovalList.SystemApps, RemovalList.Capabilities, RemovalList.Features, RemovalList.Packages, RemovalList.Paths, RemovalList.Tasks, RemovalList.Services,
        RemovalList.InboxDrivers,
    ];

    /// <summary>Éléments de chaque fonction, par identifiant.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<ProtectedItem>> Functions { get; init; } = new Dictionary<string, IReadOnlyList<ProtectedItem>>();

    /// <summary>Listes illisibles dans cette image.</summary>
    public IReadOnlyList<RemovalList> Unread { get; init; } = [];

    /// <summary>Lit une image montée. Sans <paramref name="dism"/>, applications, capacités et fonctionnalités ne sont pas lues.</summary>
    public static async Task<ProtectedImageContent> ReadAsync(
        IReadOnlyList<ProtectedFunction> functions, IImageInventory inventory, IDismService? dism, string imageRoot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(functions);
        ArgumentNullException.ThrowIfNull(inventory);
        var items = functions.ToDictionary(f => f.Id, _ => new List<ProtectedItem>(), StringComparer.OrdinalIgnoreCase);
        var unread = new List<RemovalList>();
        var image = DismImageRef.Offline(imageRoot);
        foreach (var list in Lists)
        {
            var concerned = functions.Where(f => f.Of(list).Count > 0 || (list == RemovalList.Paths && f.Folders.Count > 0)).ToList();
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

        // Un service protégé emporte ceux dont il dépend, comme lors des retraits.
        void AddServices(List<ProtectedFunction> concerned, IReadOnlyList<ImageServiceInfo> services)
        {
            var byName = services.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var function in concerned)
            {
                var pending = new Queue<ImageServiceInfo>(services.Where(s => function.Needs(RemovalList.Services, s.Name)));
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while (pending.TryDequeue(out var service))
                {
                    if (!seen.Add(service.Name))
                    {
                        continue;
                    }

                    items[function.Id].Add(new ProtectedItem(RemovalList.Services, service.Name, service.Name, service.StartMode != ServiceStartMode.Disabled));
                    foreach (var dependency in service.Dependencies)
                    {
                        if (byName.TryGetValue(dependency, out var next))
                        {
                            pending.Enqueue(next);
                        }
                    }
                }
            }
        }

        async Task ReadPathsAsync(List<ProtectedFunction> concerned)
        {
            var folders = new Dictionary<string, IReadOnlyList<ImageFileInfo>>(StringComparer.OrdinalIgnoreCase);
            foreach (var function in concerned)
            {
                foreach (var path in function.Paths.Concat(function.Folders))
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
    public ProtectionReport Compare(IReadOnlyList<ProtectedFunction> functions, ProtectedImageContent? source, IReadOnlyList<KeptRemoval>? kept = null)
    {
        ArgumentNullException.ThrowIfNull(functions);
        var unread = Unread.Union(source?.Unread ?? []).ToList();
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
                    NotInstalled = now.Where(i => !i.Active && i.List is (RemovalList.Capabilities or RemovalList.Features) && !missing.Exists(m => m.Name == i.Name)).Select(i => i.Name).ToList(),
                    Kept = (kept ?? []).Where(k => k.Function.Id == function.Id && IsPresent(k, now)).Select(k => k.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                };
            }).ToList(),
        };

        static ProtectionState State(IReadOnlyList<ProtectedItem>? before, IReadOnlyList<ProtectedItem> now, int missing) =>
            missing > 0 ? ProtectionState.Incomplete
            : (before ?? now).All(i => !i.Active) && now.All(i => !i.Active) ? ProtectionState.Absent
            : before is null ? ProtectionState.Present
            : ProtectionState.Complete;
    }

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
