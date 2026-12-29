using Ntlike.Core.Components;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages;
using Ntlike.Core.Presets;

namespace Ntlike.App.Services.Integrate;

/// <summary>Capacité connue : nom et description en français.</summary>
/// <param name="CapabilityName">Début de l'identité, avant le premier <c>~</c> (<c>OpenSSH.Server</c>).</param>
/// <param name="PerLanguage">Déclinée par langue (<c>Language.Speech~~~fr-FR~0.0.1.0</c>).</param>
/// <param name="Notes">Remarque utile à l'ajout, ou null.</param>
internal sealed record CapabilityDescription(string CapabilityName, string Name, string Category, string? Description = null, bool PerLanguage = false, string? Notes = null);

/// <summary>Capacité proposée à l'ajout, avec son identité complète.</summary>
internal sealed record CapabilitySuggestion(string Identity, CapabilityDescription Description);

/// <summary>Identité d'une capacité : <c>Nom~Éditeur~Architecture~Langue~Version</c>.</summary>
/// <param name="Name">Nom, avant le premier <c>~</c>.</param>
/// <param name="Language">Langue (<c>fr-FR</c>), vide si la capacité n'en a pas.</param>
internal readonly record struct CapabilityIdentity(string Name, string Language)
{
    /// <summary>Composant d'une langue précise (les polices, communes à une écriture, portent une étiquette <c>und-…</c>).</summary>
    public bool IsLanguageFeature => Language.Length > 0 && !Language.StartsWith("und", StringComparison.OrdinalIgnoreCase);

    public static CapabilityIdentity Parse(string identity)
    {
        var parts = identity.Trim().Split('~');
        return new CapabilityIdentity(parts[0], parts.Length > 3 ? parts[3] : string.Empty);
    }
}

/// <summary>
/// Noms français des capacités et suggestions d'ajout quand aucune image n'est montée. Le catalogue du moteur est utilisé en
/// premier ; il ne connaît ni les outils RSAT ni <c>Language.Basic</c>, décrits ici. L'image montée fait toujours foi : ses
/// propres capacités remplacent ces suggestions.
/// </summary>
internal static class CapabilityNames
{
    public const string RemoteAdministration = "Outils RSAT";

    public const string Languages = "Langues";

    public const string Other = "Autres";

    private const string RsatPrefix = "Rsat.";
    private const string FontsPrefix = "Language.Fonts.";
    private const string Version = "0.0.1.0";
    private const string PerLanguageSuffix = " (par langue)";

    /// <summary>Capacités absentes du catalogue du moteur.</summary>
    private static readonly CapabilityDescription[] Additional =
    [
        new("Language.Basic", "Composants de base", Languages, "Correction orthographique, prédiction de texte et césure. Les autres composants de la langue en dépendent.", PerLanguage: true),
        Rsat("ActiveDirectory.DS-LDS", "Active Directory (AD DS et AD LDS)", "Utilisateurs et ordinateurs, Sites et services, Domaines et approbations, Centre d'administration et module PowerShell."),
        Rsat("BitLocker.Recovery", "Récupération BitLocker", "Visionneuse des mots de passe de récupération BitLocker enregistrés dans Active Directory."),
        Rsat("CertificateServices", "Services de certificats (AD CS)", "Consoles Autorité de certification et Modèles de certificats."),
        Rsat("DHCP", "Serveur DHCP", "Console DHCP et module PowerShell."),
        Rsat("Dns", "Serveur DNS", "Console DNS, commande dnscmd et module PowerShell."),
        Rsat("FailoverCluster.Management", "Clusters de basculement", "Gestionnaire du cluster de basculement et module PowerShell."),
        Rsat("FileServices", "Services de fichiers", "Gestion du système de fichiers DFS et gestionnaire de ressources du serveur de fichiers."),
        Rsat("GroupPolicy.Management", "Stratégies de groupe", "Console Gestion des stratégies de groupe (GPMC) et module PowerShell."),
        Rsat("IPAM.Client", "Gestion des adresses IP (IPAM)", "Client du serveur IPAM, utilisé depuis le Gestionnaire de serveur."),
        Rsat("LLDP", "Data Center Bridging (LLDP)", "Module PowerShell des agents LLDP."),
        Rsat("NetworkController", "Contrôleur de réseau", "Module PowerShell du contrôleur de réseau."),
        Rsat("NetworkLoadBalancing", "Équilibrage de la charge réseau", "Gestionnaire d'équilibrage de la charge réseau et module PowerShell."),
        Rsat("RemoteAccess.Management", "Accès à distance", "Console Gestion de l'accès à distance (DirectAccess et VPN) et module PowerShell."),
        Rsat("RemoteDesktop.Services", "Services Bureau à distance", "Gestionnaire de licences et diagnostic des licences Bureau à distance."),
        Rsat("ServerManager", "Gestionnaire de serveur", "Rôles et fonctionnalités des serveurs distants."),
        Rsat("Shielded.VM", "Machines virtuelles protégées", "Assistants de préparation des machines virtuelles dotées d'une protection maximale."),
        Rsat("StorageMigrationService.Management", "Migration du stockage", "Administration du service de migration du stockage."),
        Rsat("StorageReplica", "Réplica de stockage", "Module PowerShell du réplica de stockage."),
        Rsat("SystemInsights.Management", "System Insights", "Module PowerShell de l'analyse prédictive de Windows Server."),
        Rsat("VolumeActivation", "Activation en volume", "Outils d'activation en volume : serveur KMS et activation par Active Directory."),
        Rsat("WSUS", "Windows Server Update Services", "Console WSUS et module PowerShell."),
    ];

    /// <summary>Nom et description d'une capacité, ou null si elle n'est pas connue.</summary>
    public static CapabilityDescription? Describe(string identity)
    {
        var name = CapabilityIdentity.Parse(identity).Name;
        return Additional.FirstOrDefault(d => d.CapabilityName.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? (CatalogMatcher.FindCapability(identity) is { } entry ? FromCatalog(entry) : null)
            ?? (FeatureOnDemandCatalog.Find(identity) is { } documented ? FromDocumentation(documented) : null)
            ?? (name.StartsWith(FontsPrefix, StringComparison.OrdinalIgnoreCase)
                ? new CapabilityDescription(name, $"Polices supplémentaires ({name[FontsPrefix.Length..]})", Languages, "Polices nécessaires à l'affichage d'autres écritures.")
                : null);
    }

    /// <summary>Capacités à proposer sans image montée.</summary>
    /// <param name="edition">Édition choisie, ou null.</param>
    /// <param name="language">Langue des composants linguistiques.</param>
    public static IReadOnlyList<CapabilitySuggestion> Suggest(WimImageInfo? edition, string language)
    {
        var isServer = edition?.InstallationType?.StartsWith("Server", StringComparison.OrdinalIgnoreCase);
        var catalog = CapabilityCatalog.Default.ForBuild(edition?.Build)
            .Where(e => e.CanAdd && (e.PerLanguage || e.Identity is not null))
            .Where(e => isServer != false || !e.Tags.Contains("serveur", StringComparer.OrdinalIgnoreCase))
            .Select(e => new CapabilitySuggestion(e.PerLanguage ? ForLanguage(e.CapabilityName, language) : e.Identity!, FromCatalog(e)));

        // Sur Windows Server, les outils d'administration sont des fonctionnalités, pas des capacités.
        var additional = Additional
            .Where(d => isServer != true || !IsRemoteAdministration(d.CapabilityName))
            .Select(d => new CapabilitySuggestion(d.PerLanguage ? ForLanguage(d.CapabilityName, language) : $"{d.CapabilityName}~~~~{Version}", d));
        var documented = FeatureOnDemandCatalog.ForImage(edition?.Build, null)
            .Where(f => isServer is not { } server || f.System is null || server != (f.System == "client"))
            .Where(f => isServer != true || !IsRemoteAdministration(f.Name))
            .Select(f => new CapabilitySuggestion(f.Identity, FromDocumentation(f)));
        var parts = LanguageCatalog.Find(language)?.Capabilities(Enum.GetValues<LanguageFeature>()).Select(c => c.Identity).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return
        [
            .. catalog.Concat(additional).Concat(documented)
                .Where(s => FeatureOnDemandCatalog.Find(s.Identity)?.AppliesTo(edition?.Build) != false)
                .Where(s => parts is null || LanguageCapability.Parse(s.Identity) is null || parts.Contains(s.Identity))
                .Concat((parts ?? []).Where(p => LanguageCapability.Parse(p)?.Feature == LanguageFeature.Fonts).Select(p => new CapabilitySuggestion(p, Describe(p)!)))
                .DistinctBy(s => CapabilityIdentity.Parse(s.Identity)),
        ];
    }

    /// <summary>
    /// Identité utilisée à la construction pour une entrée du preset : un nom court (<c>OpenSSH.Server</c>) est complété
    /// d'après le catalogue. Null si elle est inutilisable (joker, nom court inconnu).
    /// </summary>
    public static string? Complete(string? entry)
    {
        var name = entry?.Trim() ?? string.Empty;
        return name.Length == 0 || name.IndexOfAny(['*', '?']) >= 0 ? null
            : name.Contains('~') ? name
            : CapabilityCatalog.Default.Entries.FirstOrDefault(e => e.Identity is not null && e.CapabilityName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Identity;
    }

    /// <summary>Taille publiée par Microsoft, ou null.</summary>
    public static long? SizeOf(string identity) => FeatureOnDemandCatalog.Find(identity)?.Size;

    /// <summary>Contrôle d'une identité saisie : message d'erreur, ou null.</summary>
    public static string? Validate(string value) =>
        value.IndexOfAny(['*', '?']) >= 0 ? "identité exacte attendue, sans joker."
        : value.Any(char.IsWhiteSpace) || value.Contains('"') ? "espace et guillemets interdits."
        : Complete(value) is null ? "identité complète attendue (Nom~~~~0.0.1.0)."
        : null;

    public static bool IsRemoteAdministration(string identity) => identity.StartsWith(RsatPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Autres capacités dont celle-ci dépend (documentation de Microsoft) ; la construction les ajoute avant elle.</summary>
    public static IReadOnlyList<string> Dependencies(string identity) => FeatureOnDemandCatalog.Requirements(identity);

    private static string ForLanguage(string capabilityName, string language) => $"{capabilityName}~~~{language}~{Version}";

    private static CapabilityDescription Rsat(string tool, string name, string description) =>
        new($"{RsatPrefix}{tool}.Tools", name, RemoteAdministration, description, Notes: "Éditions Professionnel, Entreprise et Éducation.");

    private static CapabilityDescription FromDocumentation(FeatureOnDemand feature) => new(feature.Name, feature.Label, feature.Category, feature.Label);

    /// <summary>Les remarques du catalogue sur les composants de langue portent sur leur suppression : elles ne sont pas reprises.</summary>
    private static CapabilityDescription FromCatalog(CapabilityCatalogEntry entry) => new(
        entry.CapabilityName,
        entry.Name.Replace(PerLanguageSuffix, string.Empty, StringComparison.Ordinal),
        entry.Category ?? Other,
        entry.Description,
        entry.PerLanguage,
        entry is { CanAdd: true, PerLanguage: false } ? entry.Notes : null);
}
