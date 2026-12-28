namespace Ntlike.Core.Downloads;

/// <summary>Cause d'un échec de téléchargement.</summary>
public enum DownloadErrorKind
{
    /// <summary>Adresse invalide ou refusée.</summary>
    InvalidAddress,

    /// <summary>Fichier absent du serveur (404, 410).</summary>
    NotFound,

    /// <summary>Accès refusé par le serveur (401, 403).</summary>
    Forbidden,

    /// <summary>Le proxy demande une authentification (407).</summary>
    ProxyAuthentication,

    /// <summary>Autre réponse d'erreur du serveur.</summary>
    Server,

    /// <summary>Serveur injoignable ou connexion perdue.</summary>
    Network,

    /// <summary>Place insuffisante sur le disque.</summary>
    DiskFull,

    /// <summary>Écriture ou lecture impossible sur le disque.</summary>
    Disk,

    /// <summary>Empreinte différente de celle attendue.</summary>
    ChecksumMismatch,

    /// <summary>Taille différente de celle attendue.</summary>
    SizeMismatch,

    /// <summary>Le serveur coupe la connexion et ne permet pas de reprendre.</summary>
    ResumeNotSupported,

    /// <summary>Le serveur coupe la connexion et n'identifie pas la version du fichier : l'empreinte permettrait la reprise.</summary>
    VersionUnknown,

    /// <summary>Le fichier proposé est dans une autre langue.</summary>
    WrongLanguage,

    /// <summary>Fichier chiffré par Microsoft.</summary>
    Encrypted,

    /// <summary>Le fichier reçu n'est pas une image.</summary>
    NotAnImage,

    /// <summary>Catalogue illisible.</summary>
    InvalidCatalog,

    /// <summary>Préparation de l'image impossible.</summary>
    Preparation,

    /// <summary>Un autre téléchargement écrit déjà ce fichier.</summary>
    InUse,
}

/// <summary>Échec d'un téléchargement ; le message est une phrase en français, affichable telle quelle.</summary>
public sealed class DownloadException : Exception
{
    public DownloadException(DownloadErrorKind kind, string message, Exception? innerException = null)
        : base(message, innerException) => Kind = kind;

    public DownloadErrorKind Kind { get; }

    /// <summary>Une nouvelle tentative, plus tard, peut réussir en gardant ce qui est déjà reçu.</summary>
    public bool CanRetry => Kind is DownloadErrorKind.Network or DownloadErrorKind.Server or DownloadErrorKind.DiskFull
        or DownloadErrorKind.Disk or DownloadErrorKind.InUse or DownloadErrorKind.ProxyAuthentication or DownloadErrorKind.Preparation;
}
