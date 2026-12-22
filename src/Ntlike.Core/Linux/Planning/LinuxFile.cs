namespace Ntlike.Core.Linux.Planning;

/// <summary>Fichier à écrire sur un support, dans une image ou dans un dossier : texte calculé, ou copie d'un fichier de l'ordinateur.</summary>
/// <remarks>Classe et non enregistrement : <c>ToString</c> ne montre pas le contenu.</remarks>
public sealed class LinuxFile
{
    /// <summary>Chemin relatif à la racine du support ou du dossier, avec « / » (<c>ntlike/run.sh</c>).</summary>
    public required string Path { get; init; }

    /// <summary>Texte (fins de ligne LF) ; null si <see cref="Source"/> est renseigné.</summary>
    public string? Content { get; init; }

    /// <summary>Fichier ou dossier de l'ordinateur ; null si <see cref="Content"/> est renseigné.</summary>
    public string? Source { get; init; }

    /// <summary>Droits en octal.</summary>
    public string Mode { get; init; } = "0644";

    /// <summary>Le contenu porte un secret : jamais montré, journalisé ni exporté.</summary>
    public bool Sensitive { get; init; }

    public override string ToString() => Path;
}
