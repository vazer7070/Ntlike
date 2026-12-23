namespace Ntlike.Core.Linux.Packages;

/// <summary>Paquet installé dans une image.</summary>
public sealed record LinuxPackage
{
    /// <summary>Nom ; suivi de <c>:architecture</c> si elle n'est pas celle du système (<c>libc6:i386</c>).</summary>
    public required string Name { get; init; }

    public string Version { get; init; } = string.Empty;

    public string Architecture { get; init; } = string.Empty;

    /// <summary>Taille installée, en octets.</summary>
    public long Size { get; init; }

    /// <summary>Section (deb), groupe (rpm) ou groupes (pacman).</summary>
    public string Section { get; init; } = string.Empty;

    /// <summary>Résumé écrit par la distribution, le plus souvent en anglais.</summary>
    public string Summary { get; init; } = string.Empty;

    /// <summary>Installé comme dépendance, et non demandé.</summary>
    public bool IsAutomatic { get; init; }

    /// <summary>Protégé par le gestionnaire de paquets.</summary>
    public bool IsEssential { get; init; }

    /// <summary>Priorité « required » d'un paquet deb : jamais inutile.</summary>
    public bool IsRequired { get; init; }

    /// <summary>Gardé à sa version.</summary>
    public bool IsHeld { get; init; }

    /// <summary>Une liste par dépendance : les paquets installés qui la satisfont, dont un seul suffit.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Depends { get; init; } = [];

    /// <summary>Paquets recommandés installés, de la même façon ; ils retiennent, mais ne font rien partir.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Recommends { get; init; } = [];

    /// <summary>Paquets suggérés installés, de la même façon.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Suggests { get; init; } = [];

    /// <summary>Liste de paquets sans contenu propre (<c>ubuntu-desktop</c>).</summary>
    public bool IsMeta => Section[(Section.LastIndexOf('/') + 1)..] is "metapackages" or "tasks";

    public override string ToString() => Name;
}

/// <summary>Application du menu et ce qui la fournit.</summary>
/// <param name="Id">Fichier du menu (<c>org.gnome.Nautilus.desktop</c>).</param>
/// <param name="Name">Nom traduit si l'image contient la traduction.</param>
public sealed record LinuxApplication(string Id, string Name)
{
    /// <summary>Paquet qui la fournit, ou null.</summary>
    public string? Package { get; init; }

    /// <summary>Snap qui la fournit, ou null.</summary>
    public string? Snap { get; init; }

    /// <summary>Absente du menu.</summary>
    public bool IsHidden { get; init; }
}

/// <summary>Snap livré avec l'image.</summary>
/// <param name="Name">Nom.</param>
/// <param name="Size">Taille du fichier, en octets.</param>
public sealed record LinuxInstalledSnap(string Name, long Size)
{
    public string? Channel { get; init; }

    public string? Revision { get; init; }

    public bool IsClassic { get; init; }

    /// <summary>Présent dans la graine : installé au premier démarrage.</summary>
    public bool IsSeeded { get; init; }
}

/// <summary>Application ou environnement Flatpak installé pour tout le système.</summary>
/// <param name="Id">Identifiant (<c>org.videolan.VLC</c>).</param>
/// <param name="Size">Taille en octets.</param>
public sealed record LinuxInstalledFlatpak(string Id, long Size)
{
    /// <summary>Nom traduit de l'application, ou null.</summary>
    public string? Name { get; init; }

    public string Architecture { get; init; } = string.Empty;

    public string Branch { get; init; } = string.Empty;

    /// <summary>Environnement partagé par des applications (<c>org.gnome.Platform</c>).</summary>
    public bool IsRuntime { get; init; }

    /// <summary>Environnement employé par l'application (<c>org.gnome.Platform/x86_64/48</c>), ou null.</summary>
    public string? Runtime { get; init; }
}
