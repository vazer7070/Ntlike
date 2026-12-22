namespace Ntlike.Core.Linux.Images;

/// <summary>Nature d'une image, qui décide où s'appliquent les modifications.</summary>
public enum LinuxImageKind
{
    /// <summary>Ubuntu et dérivées : couches squashfs dans <c>casper/</c>.</summary>
    Casper,

    /// <summary>Debian live : <c>live/filesystem.squashfs</c>.</summary>
    DebianLive,

    /// <summary>Installeur Debian : paquets dans <c>pool/</c>, aucun système racine.</summary>
    DebianInstaller,

    /// <summary>Fedora, RHEL et dérivées : installeur Anaconda (<c>images/install.img</c>), aucun système racine à livrer.</summary>
    Anaconda,

    /// <summary>Fedora live : <c>LiveOS/squashfs.img</c>.</summary>
    LiveOs,

    /// <summary>Arch Linux : <c>arch/x86_64/airootfs.sfs</c>.</summary>
    Archiso,

    /// <summary>Système racine seul : squashfs, archive, distribution WSL.</summary>
    RootFileSystem,

    /// <summary>Disque : raw, qcow2, vhdx, vmdk.</summary>
    Disk,
}

/// <summary>Famille de paquets.</summary>
public enum LinuxFamily
{
    Unknown,

    Debian,

    RedHat,

    Suse,

    Arch,
}

/// <summary>Couche squashfs à l'intérieur d'une image.</summary>
/// <param name="Name">Nom sans extension (<c>minimal.standard</c>).</param>
/// <param name="Offset">Position dans le fichier de l'image.</param>
/// <param name="Size">Taille en octets.</param>
public sealed record LinuxLayer(string Name, long Offset, long Size);

/// <summary>Image Linux reconnue.</summary>
public sealed record LinuxImageInfo
{
    public required LinuxImageKind Kind { get; init; }

    public LinuxFamily Family { get; init; }

    /// <summary>Nom complet (« Ubuntu 24.04.5 LTS »).</summary>
    public string? Name { get; init; }

    public string? Version { get; init; }

    public string? Architecture { get; init; }

    /// <summary>Couches du système racine, de la plus basse à la plus haute, lues dans le fichier de l'image.</summary>
    public IReadOnlyList<LinuxLayer> Layers { get; init; } = [];

    /// <summary>Étiquette du volume ISO.</summary>
    public string? Label { get; init; }

    /// <summary>Vrai si l'image contient un système racine modifiable tout de suite ; sinon les étapes s'exécutent après l'installation.</summary>
    public bool HasRoot => Kind is not (LinuxImageKind.DebianInstaller or LinuxImageKind.Anaconda);
}
