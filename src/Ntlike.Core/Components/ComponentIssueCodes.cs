namespace Ntlike.Core.Components;

/// <summary>
/// Codes des problèmes signalés par la planification des composants (<see cref="ComponentPlanner"/>). La plage
/// <c>NTL-COMP-0xx</c> est réservée au planificateur ; la validation statique du preset utilise <c>NTL-COMP-1xx</c>.
/// </summary>
public static class ComponentIssueCodes
{
    /// <summary>Avertissement : un motif retire un composant dont Windows dépend (<c>protected</c> du catalogue).</summary>
    public const string ProtectedComponent = "NTL-COMP-001";

    /// <summary>Avertissement : un motif de suppression désigne un composant risqué ou dangereux du catalogue.</summary>
    public const string RiskyComponent = "NTL-COMP-002";

    /// <summary>Avertissement : motif presque sans partie fixe (ex. <c>*</c>), il retire presque tout.</summary>
    public const string PatternTooBroad = "NTL-COMP-003";

    /// <summary>Erreur : chemin à supprimer invalide (absolu, <c>..</c>, caractères interdits, nom court 8.3…).</summary>
    public const string InvalidRemovePath = "NTL-COMP-004";

    /// <summary>Avertissement : chemin à supprimer indispensable au système ou à NTLike.</summary>
    public const string CriticalRemovePath = "NTL-COMP-005";

    /// <summary>N'est plus signalé : la validation du preset avertit déjà (<c>NTL-COMP-108</c>).</summary>
    public const string RemovePathsDanger = "NTL-COMP-006";

    /// <summary>Erreur : une fonctionnalité à activer contient un joker (nom exact requis).</summary>
    public const string FeatureNameWildcard = "NTL-COMP-007";

    /// <summary>
    /// Avertissement : la source <c>{media}</c> n'existe pas (source sans support) : <c>/Source</c> omis. Erreur pour NetFx3,
    /// qui ne peut pas être activé hors ligne sans source.
    /// </summary>
    public const string SourceWithoutMedia = "NTL-COMP-008";

    /// <summary>Avertissement : .NET Framework 3.5 n'est plus une fonctionnalité facultative sur cette build.</summary>
    public const string NetFx3NotAFeature = "NTL-COMP-009";

    /// <summary>Erreur : capacité à ajouter sans identité complète (<c>Nom~~~~0.0.1.0</c>) ni correspondance dans le catalogue.</summary>
    public const string CapabilityIdentityIncomplete = "NTL-COMP-010";

    /// <summary>Information : identité de capacité complétée d'après le catalogue.</summary>
    public const string CapabilityIdentityCompleted = "NTL-COMP-011";

    /// <summary>Erreur : capacité à ajouter avec joker (identité exacte requise).</summary>
    public const string CapabilityNameWildcard = "NTL-COMP-012";

    /// <summary>Avertissement : capacités ajoutées sans source (échec probable 0x800F081F).</summary>
    public const string CapabilityWithoutSource = "NTL-COMP-013";

    /// <summary>Erreur : paquet Appx/MSIX à provisionner introuvable (ou dépendance, licence).</summary>
    public const string AppxFileMissing = "NTL-COMP-014";

    /// <summary>Avertissement : extension inattendue pour un paquet Appx/MSIX.</summary>
    public const string AppxUnexpectedExtension = "NTL-COMP-015";

    /// <summary>Erreur : chemin de paquet Appx/MSIX vide.</summary>
    public const string AppxPathEmpty = "NTL-COMP-016";

    /// <summary>Avertissement : dossier source (fonctionnalités, capacités) introuvable sur l'ordinateur de construction.</summary>
    public const string SourceNotFound = "NTL-COMP-017";

    /// <summary>Avertissement : un composant requis par winget est supprimé alors que la post-installation utilise winget.</summary>
    public const string RequiredByWinget = "NTL-COMP-018";

    /// <summary>Avertissement : Winre.wim est supprimé après avoir été traité par le plan.</summary>
    public const string WinREPathRemoved = "NTL-COMP-019";

    /// <summary>Information : application provisionnée sans dépendances déclarées.</summary>
    public const string AppxWithoutDependencies = "NTL-COMP-020";

    /// <summary>Erreur : fichier de configuration de Sysmon introuvable.</summary>
    public const string SysmonConfigurationMissing = "NTL-COMP-021";

    /// <summary>Avertissement : version ou édition de Windows qui ignore la stratégie contre le retour des applications.</summary>
    public const string AppsReturnUnsupported = "NTL-COMP-022";
}
