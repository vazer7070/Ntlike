using Ntlike.App.Services.Remove;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;

namespace Ntlike.App.ViewModels.Remove;

/// <summary>Lignes de la page « Composants » : contenu de l'image, complété par les entrées des catalogues qu'elle n'a pas.</summary>
internal sealed class ComponentRowFactory(IComponentOwner owner)
{
    private const string LanguageSeparator = " — ";

    /// <param name="contents">Contenu de l'image montée, ou null : catalogues seuls.</param>
    /// <param name="build">Build visée, ou null si elle est inconnue.</param>
    public IReadOnlyList<ComponentRow> Create(BundleCatalog bundles, ImageComponents? contents, int? build) =>
    [
        .. bundles.Entries.Where(b => b.AppliesToBuild(build)).Select(Bundle),
        .. Appx(contents, build),
        .. SystemApps(contents, build),
        .. Capabilities(contents, build),
        .. Features(contents, build),
        .. Packages(contents, build),
    ];

    private ComponentRow Bundle(RemovalBundle bundle) => new(owner, ComponentGroup.Bundle, bundle.Name, bundle.Id, new RemovalTarget([bundle.Id], []))
    {
        Bundle = bundle,
        Description = bundle.Description,
        Notes = bundle.Notes,
        Risk = bundle.Risk,
        Status = bundle.Category,
    };

    private IEnumerable<ComponentRow> Appx(ImageComponents? contents, int? build)
    {
        var packages = contents?.Appx ?? [];
        foreach (var package in packages.Where(p => !string.IsNullOrWhiteSpace(p.PackageName)))
        {
            var name = string.IsNullOrWhiteSpace(package.DisplayName)
                ? CatalogMatcher.IdentityName(ComponentKind.Appx, package.PackageName)
                : package.DisplayName.Trim();
            yield return Item(ComponentGroup.Appx, CatalogMatcher.FindEntry(package), name, Target(name, package.PackageName), [package.PackageName], package.Version);
        }

        foreach (var row in Missing(ComponentGroup.Appx, AppxCatalog.Default.ForBuild(build), contents, e => packages.Any(p => ReferenceEquals(CatalogMatcher.FindEntry(p), e))))
        {
            yield return row;
        }
    }

    private IEnumerable<ComponentRow> SystemApps(ImageComponents? contents, int? build)
    {
        // « SxS » et « Shared » rangent des dépendances : ce ne sont pas des applications.
        var apps = (contents?.SystemApps ?? []).Where(a => a.FolderName.Contains('_')).ToList();
        foreach (var app in apps)
        {
            var known = SystemAppDirectory.Find(app.FolderName);
            var part = ShellPart.Find(app.FolderName);
            yield return new ComponentRow(
                owner,
                ComponentGroup.SystemApp,
                known?.Name ?? app.DisplayName ?? app.FolderName[..app.FolderName.LastIndexOf('_')],
                app.FolderName,
                new RemovalTarget([part?.Pattern ?? app.FolderName], [RemovalListEditor.Unit(app.FolderName, app.PackageFullName, app.FolderName[..app.FolderName.LastIndexOf('_')])]))
            {
                Description = known?.Effect ?? (app.Applications.Count == 0 ? null : (app.Applications.Count == 1 ? "Application : " : "Applications : ") + string.Join(", ", app.Applications)),
                Risk = known?.Risk,
                Status = app.Version,
                Size = app.SizeBytes,
                Identities = [app.PackageFullName ?? app.FolderName],
            };
        }

        foreach (var known in SystemAppDirectory.Entries.Where(e => e.AppliesToBuild(build) && !apps.Any(a => string.Equals(a.FolderName, e.Folder, StringComparison.OrdinalIgnoreCase))))
        {
            yield return new ComponentRow(owner, ComponentGroup.SystemApp, known.Name, known.Folder, Target(known.Folder))
            {
                Description = known.Effect,
                Risk = known.Risk,
                IsInImage = contents is null,
                Identities = [known.Folder],
            };
        }
    }

    private IEnumerable<ComponentRow> Capabilities(ImageComponents? contents, int? build)
    {
        var present = (contents?.Capabilities ?? [])
            .Where(c => !string.IsNullOrWhiteSpace(c.Name) && c.State is not (InstallState.NotPresent or InstallState.Removed or InstallState.UninstallPending))
            .ToList();
        foreach (var capability in present)
        {
            var entry = CatalogMatcher.FindEntry(capability);
            var name = CatalogMatcher.IdentityName(ComponentKind.Capability, capability.Name);
            var language = LanguageOf(capability.Name);
            var pattern = language.Length == 0 ? name + "~*" : $"{name}~*~{language}~*";
            var target = new RemovalTarget([pattern], [RemovalListEditor.Unit(capability.Name, name)]);
            yield return Item(ComponentGroup.Capability, entry, WithLanguage(entry?.Name ?? name, language), target, [capability.Name], identity: capability.Name);
        }

        foreach (var row in Missing(ComponentGroup.Capability, CapabilityCatalog.Default.ForBuild(build).Where(e => e.CanRemove), contents, e => present.Any(c => ReferenceEquals(CatalogMatcher.FindEntry(c), e))))
        {
            yield return row;
        }
    }

    private IEnumerable<ComponentRow> Features(ImageComponents? contents, int? build)
    {
        var present = (contents?.Features ?? [])
            .Where(f => !string.IsNullOrWhiteSpace(f.Name) && f.State != FeatureState.DisabledWithPayloadRemoved)
            .ToList();
        foreach (var feature in present)
        {
            var status = feature.State is FeatureState.Enabled or FeatureState.EnablePending ? "Activée" : "Désactivée";
            yield return Item(ComponentGroup.Feature, CatalogMatcher.FindEntry(feature), feature.Name, Target(feature.Name), [feature.Name], status);
        }

        foreach (var row in Missing(ComponentGroup.Feature, FeatureCatalog.Default.ForBuild(build).Where(e => e.CanDisable), contents, e => present.Any(f => ReferenceEquals(CatalogMatcher.FindEntry(f), e))))
        {
            yield return row;
        }
    }

    /// <summary>
    /// Une ligne par nom de paquet : ses versions, architectures et ressources linguistiques se retirent ensemble. Un paquet qui
    /// n'existe que par langue (module linguistique) a une ligne par langue.
    /// </summary>
    private IEnumerable<ComponentRow> Packages(ImageComponents? contents, int? build)
    {
        var present = new HashSet<PackageCatalogEntry>();
        foreach (var byName in (contents?.Packages ?? []).GroupBy(p => p.Identity.Split('~')[0], StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var perLanguage = byName.All(p => LanguageOf(p.Identity).Length > 0);
            foreach (var group in byName.GroupBy(p => perLanguage ? LanguageOf(p.Identity) : string.Empty, StringComparer.OrdinalIgnoreCase))
            {
                var packages = group.ToList();
                var entry = CatalogMatcher.FindPackage(packages[0].Identity);
                if (entry is not null)
                {
                    present.Add(entry);
                }

                var pattern = !packages[0].Identity.Contains('~') ? byName.Key
                    : group.Key.Length == 0 ? byName.Key + "~*" : $"{byName.Key}~*~{group.Key}~*";
                var status = packages.Any(p => p.IsInstalled) ? "Installé" : "Non installé";
                yield return Item(
                    ComponentGroup.Package,
                    entry,
                    WithLanguage(entry?.Name ?? byName.Key, group.Key),
                    new RemovalTarget([pattern], packages.Select(p => RemovalListEditor.Unit(p.Identity)).ToList()),
                    packages.Select(p => p.Identity).ToList(),
                    packages.All(p => p.IsHidden) ? status + ", masqué" : status,
                    byName.Key,
                    packages.All(p => p.IsHidden));
            }
        }

        foreach (var row in Missing(ComponentGroup.Package, PackageCatalog.Default.ForBuild(build), contents, present.Contains))
        {
            yield return row;
        }
    }

    private ComponentRow Item(
        ComponentGroup group,
        ComponentCatalogEntry? entry,
        string name,
        RemovalTarget target,
        IReadOnlyList<string> identities,
        string? status = null,
        string? identity = null,
        bool isHidden = false) => new(owner, group, identity is null ? entry?.Name ?? name : name, identity ?? name, target)
        {
            Description = entry?.Description,
            Notes = entry?.Notes,
            Risk = entry?.Risk,
            Identities = identities,
            Status = status,
            IsHidden = isHidden,
        };

    /// <summary>Entrées du catalogue absentes de l'image, ou tout le catalogue sans image.</summary>
    private IEnumerable<ComponentRow> Missing<TEntry>(ComponentGroup group, IEnumerable<TEntry> entries, ImageComponents? contents, Func<TEntry, bool> isPresent)
        where TEntry : ComponentCatalogEntry =>
        entries.Where(e => !isPresent(e)).Select(e => new ComponentRow(
            owner,
            group,
            e.Name,
            e.PrimaryName,
            new RemovalTarget(e.PresetPatterns, [new RemovalUnit(e.PresetPatterns[0], pattern => CatalogMatcher.Matches(e, pattern))]))
        {
            Description = e.Description,
            Notes = e.Notes,
            Risk = e.Risk,
            IsInImage = contents is null,
            Identities = e.PresetPatterns,
        });

    private static RemovalTarget Target(string name, params string?[] names) => new([name], [RemovalListEditor.Unit(name, names)]);

    private static string WithLanguage(string name, string language) => language.Length == 0 ? name : name + LanguageSeparator + language;

    /// <summary>Langue d'une identité (<c>Nom~éditeur~architecture~langue~version</c>), ou vide.</summary>
    private static string LanguageOf(string identity) => identity.Split('~') is { Length: >= 5 } parts ? parts[3] : string.Empty;
}
