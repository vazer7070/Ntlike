namespace Ntlike.Core.Linux.Files;

/// <summary>Fichiers d'une image Linux (<c>linux.files</c>).</summary>
public sealed class LinuxFileOptions
{
    /// <summary>Fichiers texte écrits dans l'image.</summary>
    public List<LinuxTextFile> Write { get; set; } = new();

    /// <summary>Fichiers et dossiers copiés depuis l'ordinateur de construction.</summary>
    public List<LinuxFileCopy> Copy { get; set; } = new();

    /// <summary>
    /// Chemins retirés de l'image ; <c>*</c> et <c>?</c> valent pour un nom, <c>**</c> pour tous les niveaux, et <c>!</c> devant un chemin le
    /// garde. La dernière ligne qui désigne un élément l'emporte.
    /// </summary>
    public List<string> Remove { get; set; } = new();

    /// <summary>Textes remplacés dans des fichiers de l'image.</summary>
    public List<LinuxFileEdit> Edit { get; set; } = new();

    /// <summary>Liens symboliques créés.</summary>
    public List<LinuxFileLink> Links { get; set; } = new();

    /// <summary>Droits et propriétaires changés.</summary>
    public List<LinuxFilePermission> Permissions { get; set; } = new();
}

/// <summary>Fichier texte écrit dans l'image.</summary>
public sealed class LinuxTextFile
{
    /// <summary>Chemin absolu dans l'image, sensible à la casse.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Contenu, écrit avec des fins de ligne LF.</summary>
    public string Content { get; set; } = string.Empty;

    /// <summary>Droits en octal (<c>0644</c>) ; un fichier complété garde les siens.</summary>
    public string Mode { get; set; } = "0644";

    /// <summary>Propriétaire et groupe (<c>root:root</c>).</summary>
    public string Owner { get; set; } = "root:root";

    /// <summary>Ajoute le contenu à la fin du fichier au lieu de le remplacer.</summary>
    public bool Append { get; set; }
}

/// <summary>Fichier ou dossier de l'ordinateur de construction copié dans l'image.</summary>
public sealed class LinuxFileCopy
{
    /// <summary>Chemin sur l'ordinateur de construction (jetons <c>{preset}</c>, <c>{workspace}</c>…).</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Chemin absolu dans l'image ; terminé par « / », ou dossier de l'image, il reçoit la source. Un dossier copié rejoint celui qui existe.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Droits des fichiers, en octal ; null = 0644, ou 0755 pour un programme.</summary>
    public string? Mode { get; set; }

    /// <summary>Propriétaire et groupe (<c>root:root</c>).</summary>
    public string Owner { get; set; } = "root:root";
}

/// <summary>Remplacement dans un fichier de l'image.</summary>
public sealed class LinuxFileEdit
{
    /// <summary>Chemin absolu dans l'image ; <c>*</c> accepté.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Texte recherché, d'une ou de plusieurs lignes ; toutes ses occurrences sont remplacées.</summary>
    public string Find { get; set; } = string.Empty;

    /// <summary>Texte qui le remplace.</summary>
    public string Replace { get; set; } = string.Empty;

    /// <summary>
    /// <see cref="Find"/> est une expression régulière étendue (« sed -E »), et <see cref="Replace"/> reprend ses groupes (<c>\1</c>, <c>&amp;</c>
    /// pour tout le texte trouvé). Elle s'applique à chaque ligne, ou au fichier entier si elle contient <c>\n</c>.
    /// </summary>
    public bool Regex { get; set; }
}

/// <summary>Lien symbolique.</summary>
public sealed class LinuxFileLink
{
    /// <summary>Chemin du lien dans l'image.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Destination.</summary>
    public string Target { get; set; } = string.Empty;
}

/// <summary>Droits et propriétaire d'un élément de l'image.</summary>
public sealed class LinuxFilePermission
{
    /// <summary>Chemin absolu dans l'image ; <c>*</c> accepté.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Droits en octal (<c>0640</c>) ou en lettres (<c>u+rwX,o-w</c>) ; null = inchangés.</summary>
    public string? Mode { get; set; }

    /// <summary>Droits des dossiers ; null = ceux de <see cref="Mode"/>, avec le droit d'entrer là où il donne celui de lire.</summary>
    public string? FolderMode { get; set; }

    /// <summary>Propriétaire et groupe ; null = inchangés.</summary>
    public string? Owner { get; set; }

    /// <summary>S'applique aussi à tout le contenu du dossier.</summary>
    public bool Recursive { get; set; }
}
