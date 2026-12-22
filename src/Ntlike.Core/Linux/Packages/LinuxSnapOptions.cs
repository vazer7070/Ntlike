namespace Ntlike.Core.Linux.Packages;

/// <summary>Snaps d'une image Ubuntu (<c>linux.snaps</c>).</summary>
public sealed class LinuxSnapOptions
{
    /// <summary>Snaps à retirer.</summary>
    public List<string> Remove { get; set; } = new();

    /// <summary>Retire tous les snaps, snapd compris, et empêche son retour.</summary>
    public bool RemoveSnapd { get; set; }

    /// <summary>Snaps à ajouter.</summary>
    public List<LinuxSnap> Install { get; set; } = new();
}

/// <summary>Snap ajouté.</summary>
public sealed class LinuxSnap
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Canal (<c>latest/stable</c>) ; null = celui par défaut.</summary>
    public string? Channel { get; set; }

    /// <summary>Confinement classique.</summary>
    public bool Classic { get; set; }

    /// <summary>Fichier <c>.snap</c> de l'ordinateur ; null = téléchargé du magasin.</summary>
    public string? File { get; set; }
}
