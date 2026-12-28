using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Services;
using Ntlike.Core.Linux.Settings;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Cli.Commands.Catalog;

/// <summary>Catalogues intégrés.</summary>
internal enum CatalogKind
{
    Tweaks,
    Services,
    Appx,
    Capabilities,
    Features,
    Packages,
    Software,
    Protections,

    LinuxSettings,
    LinuxServices,
    LinuxRemove,
    LinuxInstall,
    LinuxRepositories,
    LinuxSoftware,
}

/// <summary>Éléments à ajouter à une liste du preset.</summary>
/// <param name="Path">Liste (ex. <c>linux.repositories.add</c>).</param>
/// <param name="Values">Textes ou objets.</param>
internal sealed record CatalogWrite(string Path, IReadOnlyList<object> Values);

/// <summary>Entrée de catalogue présentée par la ligne de commande : partie commune, et valeur à écrire dans un preset.</summary>
/// <param name="Kind">Catalogue.</param>
/// <param name="Entry">Entrée d'origine.</param>
/// <param name="Reference">Nom technique : service, application, capacité, fonctionnalité, paquet ou identifiant winget.</param>
/// <param name="PresetPath">Liste du preset qui reçoit l'entrée (ex. <c>registry.tweaks</c>).</param>
/// <param name="PresetValues">Éléments à ajouter à cette liste (texte ou objet).</param>
internal sealed record CatalogItem(CatalogKind Kind, CatalogEntry Entry, string? Reference, string PresetPath, IReadOnlyList<object> PresetValues)
{
    private const string KindList = "tweaks, services, appx, capabilities, features, packages, software, protections, linux-settings, linux-services, linux-remove, linux-install, linux-repositories, linux-software";

    /// <summary>Autres listes à remplir pour la même entrée : le dépôt d'un logiciel Linux.</summary>
    public IReadOnlyList<CatalogWrite> Also { get; init; } = [];

    /// <summary>Entrées d'un catalogue, dans l'ordre du catalogue.</summary>
    /// <param name="kind">Catalogue.</param>
    /// <param name="system">Catalogues Linux : système dont les entrées sont gardées ; null = toutes.</param>
    public static IReadOnlyList<CatalogItem> List(CatalogKind kind, LinuxImageInfo? system = null) => kind switch
    {
        _ when LinuxCatalogs.IsLinux(kind) => LinuxCatalogs.List(kind, system),
        CatalogKind.Tweaks => TweakCatalog.Default.Entries
            .Select(e => new CatalogItem(kind, e, null, "registry.tweaks", [e.Id]))
            .ToList(),
        CatalogKind.Services => ServiceCatalog.Default.Entries
            .Select(e => new CatalogItem(kind, e, e.ServiceName, "services.changes", [new ServiceChange { Name = e.ServiceName, StartMode = e.SuggestedStartMode ?? ServiceStartMode.Manual }]))
            .ToList(),
        CatalogKind.Appx => Components(kind, ComponentCatalogs.Appx.Entries, "components.removeAppx"),
        CatalogKind.Capabilities => Components(kind, ComponentCatalogs.Capabilities.Entries, "components.removeCapabilities"),
        CatalogKind.Features => Components(kind, ComponentCatalogs.Features.Entries, "components.disableFeatures"),
        CatalogKind.Packages => Components(kind, ComponentCatalogs.Packages.Entries, "components.removePackages"),
        CatalogKind.Software => SoftwareCatalog.Entries.Select(Software).ToList(),
        CatalogKind.Protections => ProtectionCatalog.Default.Entries.Select(e => new CatalogItem(kind, e, null, "components.protect", [e.Id])).ToList(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>Catalogue désigné par un argument (singulier ou pluriel, anglais ou français courant).</summary>
    /// <exception cref="CliException">Catalogue inconnu.</exception>
    public static CatalogKind ParseKind(string? value) => TextSearch.Normalize(value).Replace(' ', '-') switch
    {
        "tweaks" or "tweak" or "reglages" or "reglage" => CatalogKind.Tweaks,
        "services" or "service" => CatalogKind.Services,
        "appx" or "apps" or "applications" => CatalogKind.Appx,
        "capabilities" or "capability" or "capacites" or "capacite" => CatalogKind.Capabilities,
        "features" or "feature" or "fonctionnalites" or "fonctionnalite" => CatalogKind.Features,
        "packages" or "package" or "paquets" or "paquet" => CatalogKind.Packages,
        "software" or "logiciels" or "logiciel" => CatalogKind.Software,
        "protections" or "protection" => CatalogKind.Protections,
        "linux-settings" or "linuxsettings" or "reglages-linux" => CatalogKind.LinuxSettings,
        "linux-services" or "linuxservices" or "services-linux" => CatalogKind.LinuxServices,
        "linux-remove" or "linuxremove" or "linux-removals" => CatalogKind.LinuxRemove,
        "linux-install" or "linuxinstall" or "linux-groups" => CatalogKind.LinuxInstall,
        "linux-repositories" or "linuxrepositories" or "depots-linux" or "depots" => CatalogKind.LinuxRepositories,
        "linux-software" or "linuxsoftware" or "logiciels-linux" => CatalogKind.LinuxSoftware,
        _ => throw new CliException(ExitCodes.InvalidArguments, $"Catalogue inconnu : « {value} ».", $"Catalogues disponibles : {KindList}."),
    };

    /// <summary>Entrée désignée par son identifiant, ou par son nom technique ; null si elle n'existe pas.</summary>
    public static CatalogItem? Find(CatalogKind kind, string id, LinuxImageInfo? system = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var wanted = id.Trim();
        var items = List(kind, system);
        return items.FirstOrDefault(i => string.Equals(i.Entry.Id, wanted, StringComparison.OrdinalIgnoreCase))
               ?? items.FirstOrDefault(i => string.Equals(i.Reference, wanted, StringComparison.OrdinalIgnoreCase))
               ?? items.FirstOrDefault(i => i.Entry is LinuxServiceInfo service && service.Units.Contains(LinuxUnitName.Full(wanted), StringComparer.Ordinal));
    }

    /// <summary>Nom du catalogue sur la ligne de commande.</summary>
    public static string Argument(CatalogKind kind) => LinuxCatalogs.IsLinux(kind) ? "linux-" + kind.ToString()["Linux".Length..].ToLowerInvariant() : kind.ToString().ToLowerInvariant();

    /// <summary>Vrai si l'entrée correspond aux filtres (vides = ignorés).</summary>
    public bool Matches(string? search, string? category, int? build) =>
        (string.IsNullOrWhiteSpace(category) || TextSearch.Normalize(Entry.Category).Contains(TextSearch.Normalize(category), StringComparison.Ordinal))
        && Entry.AppliesToBuild(build)
        && TextSearch.Matches(search, [Entry.Id, Entry.Name, Entry.Description, Entry.Category, Entry.Notes, Reference, .. Entry.Tags]);

    /// <summary>Réglage recommandé pour la plupart des postes.</summary>
    public bool Recommended => Entry is TweakEntry { Recommended: true } or LinuxSetting { Recommended: true };

    /// <summary>Composant dont le système dépend.</summary>
    public bool Protected => Entry is ComponentCatalogEntry { Protected: true } or LinuxServiceInfo { IsEssential: true };

    /// <summary>Libellé français d'un niveau de risque (identique à l'interface graphique).</summary>
    public static string RiskLabel(RiskLevel risk) => risk switch
    {
        RiskLevel.Safe => "Sûr",
        RiskLevel.Caution => "Prudence",
        RiskLevel.Risky => "Risqué",
        RiskLevel.Dangerous => "Dangereux",
        _ => risk.ToString(),
    };

    /// <summary>Couleur d'un niveau de risque.</summary>
    public static string RiskColor(RiskLevel risk) => risk switch
    {
        RiskLevel.Safe => "green",
        RiskLevel.Caution => "blue",
        RiskLevel.Risky => "yellow",
        _ => "red",
    };

    private static List<CatalogItem> Components<TEntry>(CatalogKind kind, IEnumerable<TEntry> entries, string path)
        where TEntry : ComponentCatalogEntry =>
        entries.Select(e => new CatalogItem(kind, e, e.PrimaryName, path, e.Protected ? [] : e.PresetPatterns.ToList<object>())).ToList();

    private static CatalogItem Software(SoftwareCatalogEntry entry)
    {
        object[] values = entry.Supports(SoftwareInstallMethod.Winget) ? [SoftwareCatalog.CreateItem(entry, SoftwareInstallMethod.Winget)]
            : entry.Supports(SoftwareInstallMethod.Chocolatey) ? [SoftwareCatalog.CreateItem(entry, SoftwareInstallMethod.Chocolatey)]
            : [];
        return new CatalogItem(CatalogKind.Software, entry, entry.WingetId ?? entry.ChocolateyId, "postSetup.software", values);
    }
}

/// <summary>Entrée de catalogue en JSON.</summary>
internal sealed record CatalogItemJson
{
    public required CatalogKind Kind { get; init; }

    public required string Id { get; init; }

    public required string Name { get; init; }

    public string? Description { get; init; }

    public string? Category { get; init; }

    public required RiskLevel Risk { get; init; }

    /// <summary>Nom technique (service, application, capacité, fonctionnalité, paquet, identifiant winget).</summary>
    public string? Reference { get; init; }

    public bool? Recommended { get; init; }

    public bool? Protected { get; init; }

    public string? Notes { get; init; }

    public int? MinBuild { get; init; }

    public int? MaxBuild { get; init; }

    public IReadOnlyList<string>? Tags { get; init; }

    /// <summary>Liste du preset qui reçoit l'entrée.</summary>
    public string? PresetPath { get; init; }

    /// <summary>Éléments à ajouter à cette liste.</summary>
    public IReadOnlyList<object>? PresetValues { get; init; }

    /// <summary>Autres listes à remplir pour la même entrée.</summary>
    public IReadOnlyList<CatalogWrite>? PresetAlso { get; init; }

    /// <summary>Entrée complète, telle qu'elle figure dans le catalogue (<c>catalog show</c>).</summary>
    public object? Entry { get; init; }

    public static CatalogItemJson Of(CatalogItem item, bool complete)
    {
        ArgumentNullException.ThrowIfNull(item);
        var entry = item.Entry;
        return new CatalogItemJson
        {
            Kind = item.Kind,
            Id = entry.Id,
            Name = entry.Name,
            Description = entry.Description,
            Category = entry.Category,
            Risk = entry.Risk,
            Reference = item.Reference,
            Recommended = item.Recommended ? true : null,
            Protected = item.Protected ? true : null,
            Notes = entry.Notes,
            MinBuild = entry.MinBuild,
            MaxBuild = entry.MaxBuild,
            Tags = entry.Tags.Count == 0 ? null : entry.Tags,
            PresetPath = item.PresetValues.Count == 0 ? null : item.PresetPath,
            PresetValues = item.PresetValues.Count == 0 ? null : item.PresetValues,
            PresetAlso = item.Also.Count == 0 ? null : item.Also,
            Entry = complete ? entry : null,
        };
    }
}
