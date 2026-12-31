using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Conversion;

/// <summary>Nature d'une source de conversion.</summary>
public enum ConversionSourceKind
{
    /// <summary>Fichier WIM, ESD ou jeu SWM.</summary>
    Image,

    /// <summary>Dossier d'un support d'installation.</summary>
    MediaFolder,

    /// <summary>ISO d'un support d'installation.</summary>
    Iso,

    /// <summary>VHD ou VHDX qui contient un Windows.</summary>
    VirtualDisk,
}

/// <summary>Édition lue dans la description d'une image, sans DISM.</summary>
/// <param name="Info">Index, nom, architecture, version, langues et taille.</param>
public sealed record ConversionImage(WimImageInfo Info)
{
    /// <summary>Nom montré par le programme d'installation, ou null.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Description montrée par le programme d'installation, ou null.</summary>
    public string? DisplayDescription { get; init; }

    /// <summary>Identifiant d'édition que lit le programme d'installation (<c>FLAGS</c>), ou null.</summary>
    public string? Flags { get; init; }

    /// <summary>L'édition sous le nom que DISM montre, comme <c>ntlike info</c> ; une conversion garde les deux séparés.</summary>
    public WimImageInfo AsShown()
    {
        if (string.IsNullOrWhiteSpace(DisplayName) || DisplayName == Info.Name)
        {
            return Info;
        }

        var shown = Info.Copy();
        (shown.Name, shown.ImageName) = (DisplayName, Info.Name.Length > 0 ? Info.Name : null);
        return shown;
    }
}

/// <summary>Programme d'installation d'un support, d'après boot.wim.</summary>
/// <param name="Architecture">Architecture de Windows PE.</param>
/// <param name="Build">Version, ou null.</param>
/// <param name="Revision">Révision (UBR), ou null.</param>
public sealed record SetupVersion(ImageArchitecture Architecture, int? Build, int? Revision);

/// <summary>Image, support ou disque lu une fois avant de planifier (<see cref="ConversionSourceReader"/>).</summary>
public sealed record ConversionSource
{
    /// <summary>ISO, dossier du support, première partie d'un jeu SWM, WIM, ESD, VHD ou VHDX.</summary>
    public required string Path { get; init; }

    public required ConversionSourceKind Kind { get; init; }

    /// <summary>Format de l'image d'installation ; null pour un disque virtuel.</summary>
    public InstallImageFormat? Format { get; init; }

    /// <summary>Nom de l'image d'installation dans <c>sources</c> ; null hors d'un support.</summary>
    public string? MediaImage { get; init; }

    /// <summary>Fichiers de l'image d'installation, dans l'ordre des parties.</summary>
    public IReadOnlyList<string> Parts { get; init; } = [];

    /// <summary>Identifiant de l'image d'installation : il change quand elle est refaite.</summary>
    public Guid ImageId { get; init; }

    /// <summary>Éditions, par index ; un seul Windows, sans nom, pour un disque virtuel.</summary>
    public IReadOnlyList<ConversionImage> Images { get; init; } = [];

    /// <summary>Taille de l'image d'installation, ou du disque.</summary>
    public long ImageBytes { get; init; }

    /// <summary>Taille des autres fichiers du support.</summary>
    public long OtherBytes { get; init; }

    /// <summary>Taille du plus gros fichier de l'image d'installation.</summary>
    public long LargestPartBytes { get; init; }

    /// <summary>Étiquette de l'ISO, ou null.</summary>
    public string? Label { get; init; }

    /// <summary>L'image a une table d'intégrité.</summary>
    public bool HasIntegrity { get; init; }

    /// <summary>Numéro de l'édition qui démarre (boot.wim, Winre.wim), ou 0.</summary>
    public int BootIndex { get; init; }

    /// <summary>Contenu de <c>sources\ei.cfg</c>, ou null.</summary>
    public string? EditionConfig { get; init; }

    /// <summary>Le support a un <c>sources\PID.txt</c>.</summary>
    public bool HasProductKeyFile { get; init; }

    /// <summary>Contenu d'<c>autounattend.xml</c>, ou null ; il peut contenir des secrets.</summary>
    internal string? AnswerFile { get; init; }

    /// <summary>Programme d'installation du support, ou null.</summary>
    public SetupVersion? Setup { get; init; }

    public bool IsMedia => Kind is ConversionSourceKind.Iso or ConversionSourceKind.MediaFolder;

    /// <summary>Nom court.</summary>
    public string Name => WinPath.GetFileName(WinPath.TrimTrailingSeparator(Path)) is { Length: > 0 } name ? name : Path;

    /// <summary>Un enregistrement affiche ses propriétés : le fichier de réponses n'y est pas.</summary>
    public override string ToString() => Path;
}
