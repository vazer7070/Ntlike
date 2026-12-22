namespace Ntlike.Core.Linux.Output;

/// <summary>Résultats d'une image Linux (<c>linux.output</c>).</summary>
public sealed class LinuxOutputOptions
{
    /// <summary>Compression du système de fichiers racine.</summary>
    public LinuxCompression Compression { get; set; } = LinuxCompression.Same;

    /// <summary>Fichier produit ; vide = nom déduit du preset dans <c>{output}</c>.</summary>
    public string? Path { get; set; }

    /// <summary>Étiquette de l'ISO ; null = celle de la source, que les chargeurs de démarrage recherchent.</summary>
    public string? Label { get; set; }
}

/// <summary>Compression du système de fichiers racine.</summary>
public enum LinuxCompression
{
    /// <summary>Celle de la source.</summary>
    Same,

    Zstd,

    Xz,

    Gzip,
}
