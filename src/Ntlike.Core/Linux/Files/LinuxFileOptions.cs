namespace Ntlike.Core.Linux.Files;

/// <summary>Fichiers d'une image Linux (<c>linux.files</c>).</summary>
public sealed class LinuxFileOptions
{
    /// <summary>Fichiers texte écrits dans l'image.</summary>
    public List<LinuxTextFile> Write { get; set; } = new();

    /// <summary>Fichiers et dossiers copiés depuis l'ordinateur de construction.</summary>
    public List<LinuxFileCopy> Copy { get; set; } = new();

    /// <summary>Chemins retirés de l'image.</summary>
    public List<string> Remove { get; set; } = new();
}

/// <summary>Fichier texte écrit dans l'image.</summary>
public sealed class LinuxTextFile
{
    /// <summary>Chemin absolu dans l'image, sensible à la casse.</summary>
    public string Path { get; set; } = string.Empty;

    public string Content { get; set; } = string.Empty;

    /// <summary>Droits en octal (<c>0644</c>).</summary>
    public string Mode { get; set; } = "0644";
}

/// <summary>Fichier ou dossier de l'ordinateur de construction copié dans l'image.</summary>
public sealed class LinuxFileCopy
{
    /// <summary>Chemin sur l'ordinateur de construction (jetons <c>{preset}</c>, <c>{workspace}</c>…).</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Chemin absolu dans l'image.</summary>
    public string Path { get; set; } = string.Empty;
}
