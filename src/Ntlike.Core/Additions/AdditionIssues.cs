namespace Ntlike.Core.Additions;

/// <summary>
/// Codes des ajouts à Windows. <c>NTL-ADD-1xx</c> et <c>NTL-ADD-2xx</c> : contrôles du preset, communs à la validation et à la
/// planification ; <c>NTL-ADD-0xx</c> : fichiers et secrets, lus pendant la planification.
/// </summary>
public static class AdditionIssues
{
    /// <summary>Fichier introuvable (erreur).</summary>
    public const string FileNotFound = "NTL-ADD-001";

    /// <summary>Fichier illisible ou d'un format inattendu (erreur).</summary>
    public const string FileInvalid = "NTL-ADD-002";

    /// <summary>Clé Wi-Fi ou mot de passe refusé (erreur, avertissement pour un .pfx).</summary>
    public const string SecretInvalid = "NTL-ADD-003";

    /// <summary>Fichier non lu pendant la planification : ajout impossible (avertissement).</summary>
    public const string FileNotRead = "NTL-ADD-004";

    /// <summary>Dossier sans élément à ajouter (avertissement).</summary>
    public const string NothingFound = "NTL-ADD-005";

    public const string CertificateFile = "NTL-ADD-101";
    public const string CertificateWithoutKey = "NTL-ADD-102";
    public const string WifiName = "NTL-ADD-110";
    public const string WifiKeyMissing = "NTL-ADD-111";
    public const string WifiKeyIgnored = "NTL-ADD-112";
    public const string HostsAddress = "NTL-ADD-120";
    public const string HostsNames = "NTL-ADD-121";
    public const string FirewallText = "NTL-ADD-130";
    public const string FirewallPorts = "NTL-ADD-131";
    public const string FirewallPortsProtocol = "NTL-ADD-132";
    public const string FirewallAddresses = "NTL-ADD-133";
    public const string FirewallProfile = "NTL-ADD-134";
    public const string VariableName = "NTL-ADD-140";
    public const string VariableValue = "NTL-ADD-141";
    public const string VariableEssential = "NTL-ADD-142";
    public const string ServiceName = "NTL-ADD-150";
    public const string ServiceCommand = "NTL-ADD-151";
    public const string ServiceUnquoted = "NTL-ADD-152";
    public const string ServiceStart = "NTL-ADD-153";
    public const string TaskName = "NTL-ADD-160";
    public const string TaskProgram = "NTL-ADD-161";
    public const string TaskTime = "NTL-ADD-162";
    public const string ShortcutName = "NTL-ADD-170";
    public const string ShortcutTarget = "NTL-ADD-171";
    public const string ShortcutIgnored = "NTL-ADD-172";
    public const string FontPath = "NTL-ADD-180";
    public const string PrinterName = "NTL-ADD-190";
    public const string PrinterDriver = "NTL-ADD-191";
    public const string PolicyPath = "NTL-ADD-200";
    public const string PowerDuration = "NTL-ADD-210";
    public const string AppearanceImage = "NTL-ADD-220";
}
