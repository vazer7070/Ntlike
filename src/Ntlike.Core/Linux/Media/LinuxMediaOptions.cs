namespace Ntlike.Core.Linux.Media;

/// <summary>Contenu du support et menu de démarrage (<c>linux.media</c>).</summary>
public sealed class LinuxMediaOptions
{
    /// <summary>Paramètres du noyau pour le support seulement (<c>nomodeset</c>).</summary>
    public List<string> KernelParameters { get; set; } = new();

    /// <summary>Paramètres retirés de ceux de l'image (<c>splash</c>) ; <c>*</c> accepté.</summary>
    public List<string> RemoveKernelParameters { get; set; } = new();

    /// <summary>Attente du menu en secondes ; null = inchangée, 0 = démarre aussitôt, -1 = attend un choix.</summary>
    public int? MenuTimeout { get; set; }

    /// <summary>Entrée choisie par défaut : titre, ou numéro à partir de 1 ; null = inchangée.</summary>
    public string? MenuDefault { get; set; }

    /// <summary>Entrées retirées du menu : titre, <c>*</c> accepté.</summary>
    public List<string> RemoveEntries { get; set; } = new();

    /// <summary>Fichiers et dossiers copiés sur le support.</summary>
    public List<LinuxMediaCopy> Copy { get; set; } = new();

    /// <summary>Chemins retirés du support ; <c>*</c> accepté, et <c>!</c> devant un chemin à garder.</summary>
    public List<string> Remove { get; set; } = new();

    /// <summary>Joint au support les paquets que les modifications téléchargeraient : l'installation se passe du réseau.</summary>
    public bool EmbedPackages { get; set; } = true;
}

/// <summary>Copie sur le support.</summary>
public sealed class LinuxMediaCopy
{
    /// <summary>Fichier ou dossier de l'ordinateur.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Chemin sur le support, depuis sa racine.</summary>
    public string Path { get; set; } = string.Empty;
}
