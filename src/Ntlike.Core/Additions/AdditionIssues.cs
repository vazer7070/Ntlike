namespace Ntlike.Core.Additions;

/// <summary>Codes des problèmes de fichiers et de secrets des ajouts, relevés pendant la planification (voir <see cref="Presets.AdditionPresetIssues"/> pour le preset).</summary>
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

    /// <summary>Clé d'un profil Wi-Fi chiffrée par le poste d'origine, illisible sur un autre (avertissement).</summary>
    public const string WifiKeyUnreadable = "NTL-ADD-006";

    /// <summary>Éléments d'une GPO que la stratégie locale ne prend pas en charge, comme les Préférences (avertissement).</summary>
    public const string PolicyPartlyImported = "NTL-ADD-007";
}
