namespace Ntlike.Core.Presets;

/// <summary>Par où le poste lit le système pendant une installation par le réseau.</summary>
public enum LinuxNetworkSource
{
    /// <summary>Serveur web. Les images Ubuntu entières tiennent alors dans la mémoire du poste.</summary>
    Http,

    /// <summary>Partage NFS : peu de mémoire.</summary>
    Nfs,
}

/// <summary>Installation par le réseau de l'image Linux produite : fichiers à servir et script iPXE.</summary>
public sealed class LinuxNetworkOptions
{
    /// <summary>Prépare les fichiers à servir.</summary>
    public bool Enabled { get; set; }

    public LinuxNetworkSource Source { get; set; }

    /// <summary>Adresse web du dossier servi ; null = <c>http://SERVEUR/ntlike/NOM</c>, où le serveur est celui de PXE.</summary>
    public string? Url { get; set; }

    /// <summary>Partage NFS du système, <c>serveur:/dossier</c> ; null = <c>SERVEUR:/images/ntlike/NOM</c>.</summary>
    public string? NfsPath { get; set; }

    /// <summary>
    /// Envoie les fichiers au serveur FOG par SSH (<c>deployment.fog.ssh</c>). Sans accès SSH, ils sont écrits dans <see cref="Folder"/>.
    /// </summary>
    public bool Publish { get; set; } = true;

    /// <summary>Dossier du serveur, publié à l'adresse <see cref="Url"/> ; null = <c>ntlike/NOM</c> sous la racine web de FOG.</summary>
    public string? ServerFolder { get; set; }

    /// <summary>Dossier de l'ordinateur ou partage qui reçoit les fichiers ; null = <c>{output}\PXE\NOM</c>, seulement sans envoi.</summary>
    public string? Folder { get; set; }

    /// <summary>Entrée du menu de l'image à démarrer, par son titre (<c>*</c> et <c>?</c> admis) ; null = celle que l'image démarre seule.</summary>
    public string? Entry { get; set; }

    /// <summary>Montre les entrées de l'image pendant ce nombre de secondes (0 = sans fin) ; null = aucun menu.</summary>
    public int? MenuSeconds { get; set; }

    /// <summary>Paramètres ajoutés au noyau.</summary>
    public List<string> KernelParameters { get; set; } = new();

    /// <summary>Paramètres retirés, <c>*</c> et <c>?</c> admis.</summary>
    public List<string> RemoveKernelParameters { get; set; } = new();

    /// <summary>
    /// Installeur Debian : dossier ou adresse du noyau <c>linux</c> et de <c>initrd.gz</c> prévus pour le réseau ; null = ceux de l'image,
    /// sinon ceux de la distribution.
    /// </summary>
    public string? BootFiles { get; set; }

    /// <summary>Donne au poste installé le nom de son hôte dans FOG.</summary>
    public bool FogHostName { get; set; } = true;

    /// <summary>Postes particuliers, reconnus à leur adresse MAC.</summary>
    public List<LinuxNetworkMachine> Machines { get; set; } = new();
}

/// <summary>Poste installé par le réseau.</summary>
public sealed class LinuxNetworkMachine
{
    /// <summary>Adresse MAC de la carte qui démarre.</summary>
    public string Mac { get; set; } = string.Empty;

    /// <summary>Nom donné au système installé ; null = celui des réponses.</summary>
    public string? Name { get; set; }

    /// <summary>Entrée du menu de l'image ; null = la même que les autres postes.</summary>
    public string? Entry { get; set; }

    /// <summary>Paramètres du noyau de ce seul poste.</summary>
    public List<string> KernelParameters { get; set; } = new();
}
