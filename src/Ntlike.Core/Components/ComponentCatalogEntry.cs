using System.Text.Json.Serialization;
using Ntlike.Core.Catalog;

namespace Ntlike.Core.Components;

/// <summary>Type de composant d'image décrit par les catalogues du module Composants.</summary>
public enum ComponentKind
{
    /// <summary>Application Appx/MSIX provisionnée (<c>/Get-ProvisionedAppxPackages</c>).</summary>
    Appx,

    /// <summary>Capacité, ou fonctionnalité à la demande (<c>/Get-Capabilities</c>).</summary>
    Capability,

    /// <summary>Fonctionnalité facultative (<c>/Get-Features</c>).</summary>
    Feature,

    /// <summary>Paquet CBS du magasin de composants (<c>/Get-Packages</c>).</summary>
    Package,
}

/// <summary>État par défaut habituel d'une fonctionnalité facultative dans une image propre.</summary>
public enum FeatureDefaultState
{
    /// <summary>Variable selon l'édition ou la build : lire l'état réel avec <c>/Get-Features</c>.</summary>
    Unknown,

    /// <summary>Activée.</summary>
    Enabled,

    /// <summary>Désactivée, charge utile présente dans l'image.</summary>
    Disabled,

    /// <summary>Désactivée et charge utile absente de l'image (une source est nécessaire pour l'activer, ex. <c>NetFx3</c>).</summary>
    DisabledWithPayloadRemoved,
}

/// <summary>
/// Entrée commune des catalogues de composants (<c>appx.json</c>, <c>capabilities.json</c>, <c>features.json</c>,
/// <c>packages.json</c>). Chaque entrée désigne un composant par un ou plusieurs <see cref="NamePatterns"/> exprimés dans
/// l'espace de noms de son type (nom d'identité Appx, nom de capacité avant le premier <c>~</c>, nom exact de
/// fonctionnalité, identité de paquet CBS).
/// </summary>
public abstract class ComponentCatalogEntry : CatalogEntry
{
    /// <summary>Type de composant.</summary>
    [JsonIgnore]
    public abstract ComponentKind Kind { get; }

    /// <summary>
    /// Composant protégé : NTLike refuse (erreur de planification) tout motif de suppression qui le désigne, même par joker.
    /// Réservé aux composants dont la suppression casse Windows, ses applications ou sa maintenance.
    /// </summary>
    public bool Protected { get; set; }

    /// <summary>Autres noms du même composant (même espace de noms que le nom principal), ex. un ancien nom de paquet.</summary>
    public List<string> AlternateNames { get; set; } = new();

    /// <summary>
    /// Exemples concrets de noms (ou d'identités complètes pour les paquets) couverts par l'entrée lorsqu'un nom contient
    /// des jokers (familles de frameworks, motifs de paquets) : ils servent à détecter les motifs de preset qui les
    /// toucheraient. Facultatif pour une entrée sans joker.
    /// </summary>
    public List<string> Samples { get; set; } = new();

    /// <summary>Nom principal (sans espace superflu) dans l'espace de noms du type.</summary>
    [JsonIgnore]
    public abstract string PrimaryName { get; }

    /// <summary>Noms couverts par l'entrée (principal puis alternatifs), éventuellement avec jokers <c>*</c> et <c>?</c>.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> NamePatterns =>
        new[] { PrimaryName }
            .Concat(AlternateNames.Select(n => n.Trim()))
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Motifs à écrire dans le preset pour désigner ce composant (ex. <c>Microsoft.BingWeather</c>, <c>App.StepsRecorder~*</c>).</summary>
    [JsonIgnore]
    public virtual IReadOnlyList<string> PresetPatterns => NamePatterns;

    /// <summary>Vrai si le risque justifie un avertissement lors de la suppression (<see cref="RiskLevel.Risky"/> ou plus).</summary>
    [JsonIgnore]
    public bool WarnsOnRemoval => Risk >= RiskLevel.Risky;

    public override string ToString() => $"{Id} ({PrimaryName})";
}

/// <summary>Application provisionnée connue (<c>appx.json</c>).</summary>
public sealed class AppxCatalogEntry : ComponentCatalogEntry
{
    /// <inheritdoc />
    public override ComponentKind Kind => ComponentKind.Appx;

    /// <summary>
    /// Nom d'identité du paquet (DisplayName, début du PackageName avant le premier <c>_</c>), ex. <c>Microsoft.BingWeather</c>.
    /// Peut contenir des jokers pour une famille (ex. <c>Microsoft.VCLibs.*</c>).
    /// </summary>
    public string PackageName { get; set; } = string.Empty;

    /// <summary>Indispensable à winget (App Installer, source winget) : sa suppression fait échouer les logiciels winget de la post-installation.</summary>
    public bool RequiredByWinget { get; set; }

    /// <inheritdoc />
    public override string PrimaryName => PackageName.Trim();
}

/// <summary>Capacité (fonctionnalité à la demande) connue (<c>capabilities.json</c>).</summary>
public sealed class CapabilityCatalogEntry : ComponentCatalogEntry
{
    /// <inheritdoc />
    public override ComponentKind Kind => ComponentKind.Capability;

    /// <summary>Nom de la capacité avant le premier <c>~</c>, ex. <c>App.StepsRecorder</c>, <c>Language.Speech</c>.</summary>
    public string CapabilityName { get; set; } = string.Empty;

    /// <summary>Identité complète vérifiée (ex. <c>OpenSSH.Server~~~~0.0.1.0</c>), utilisée pour un ajout ; null si elle varie ou n'est pas vérifiée.</summary>
    public string? Identity { get; set; }

    /// <summary>Capacité déclinée par langue (<c>Language.Speech~~~fr-FR~0.0.1.0</c>) : la suppression vise toutes les langues.</summary>
    public bool PerLanguage { get; set; }

    /// <summary>Proposée à l'ajout (<c>/Add-Capability</c> depuis une source de fonctionnalités à la demande).</summary>
    public bool CanAdd { get; set; }

    /// <summary>Proposée à la suppression (<c>/Remove-Capability</c>).</summary>
    public bool CanRemove { get; set; } = true;

    /// <inheritdoc />
    public override string PrimaryName => CapabilityName.Trim();

    /// <summary>Motifs de preset : <c>Nom~*</c> (toutes versions et langues).</summary>
    public override IReadOnlyList<string> PresetPatterns => NamePatterns.Select(n => n + "~*").ToList();
}

/// <summary>Fonctionnalité facultative connue (<c>features.json</c>).</summary>
public sealed class FeatureCatalogEntry : ComponentCatalogEntry
{
    /// <inheritdoc />
    public override ComponentKind Kind => ComponentKind.Feature;

    /// <summary>Nom exact de la fonctionnalité (<c>/FeatureName</c>), ex. <c>SMB1Protocol</c>.</summary>
    public string FeatureName { get; set; } = string.Empty;

    /// <summary>État habituel dans une image propre (indicatif : l'état réel dépend de l'édition et de la build).</summary>
    public FeatureDefaultState DefaultState { get; set; }

    /// <summary>Sous-fonctionnalités connues (désactivées avec leur parent).</summary>
    public List<string> Children { get; set; } = new();

    /// <summary>Proposée à l'activation (<c>/Enable-Feature /All</c>).</summary>
    public bool CanEnable { get; set; }

    /// <summary>Proposée à la désactivation (<c>/Disable-Feature</c>).</summary>
    public bool CanDisable { get; set; } = true;

    /// <inheritdoc />
    public override string PrimaryName => FeatureName.Trim();
}

/// <summary>Motif de paquet CBS connu (<c>packages.json</c>, avancé).</summary>
public sealed class PackageCatalogEntry : ComponentCatalogEntry
{
    /// <inheritdoc />
    public override ComponentKind Kind => ComponentKind.Package;

    /// <summary>Motif à jokers sur l'identité complète du paquet, ex. <c>Package_for_RollupFix~*</c>.</summary>
    public string IdentityPattern { get; set; } = string.Empty;

    /// <inheritdoc />
    public override string PrimaryName => IdentityPattern.Trim();
}
