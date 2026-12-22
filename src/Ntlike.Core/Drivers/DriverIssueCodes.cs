namespace Ntlike.Core.Drivers;

/// <summary>
/// Codes des problèmes signalés pendant la planification des pilotes (plage NTL-DRV-0xx ; la validation du preset utilise
/// NTL-DRV-1xx).
/// </summary>
public static class DriverIssueCodes
{
    /// <summary>Source de pilotes sans chemin (erreur).</summary>
    public const string PathEmpty = "NTL-DRV-001";

    /// <summary>Fichier ou dossier introuvable, ou chemin <c>{media}</c> sans support (erreur).</summary>
    public const string NotFound = "NTL-DRV-002";

    /// <summary>Dossier sans aucun fichier .inf (avertissement).</summary>
    public const string NoInf = "NTL-DRV-003";

    /// <summary>Pilotes ignorés car ils ne déclarent pas l'architecture de l'image (avertissement).</summary>
    public const string ArchitectureSkipped = "NTL-DRV-004";

    /// <summary>Source non inspectée à la planification (entrées non lisibles) : passée telle quelle à DISM (information).</summary>
    public const string NotInspected = "NTL-DRV-005";

    /// <summary><c>/ForceUnsigned</c> ignoré : l'option ne concerne que les images x64 (avertissement).</summary>
    public const string ForceUnsignedIgnored = "NTL-DRV-006";

    /// <summary>Fichier .inf illisible ou sans section reconnue : conservé et laissé à DISM (avertissement).</summary>
    public const string InfUnreadable = "NTL-DRV-007";

    /// <summary>Aucun pilote de la source ne s'applique à l'image : source ignorée pour elle (avertissement).</summary>
    public const string AllSkipped = "NTL-DRV-008";

    /// <summary>Fichier qui n'est pas un .inf (erreur).</summary>
    public const string NotAnInf = "NTL-DRV-009";

    /// <summary>Motif qui retire tous les pilotes tiers (avertissement).</summary>
    public const string RemovePatternTooBroad = "NTL-DRV-010";
}
