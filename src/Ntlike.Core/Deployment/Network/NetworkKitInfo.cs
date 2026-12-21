using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Network;

/// <summary>Origine effective de l'image WinPE du kit, après prise en compte des outils et de la source.</summary>
internal enum KitBuildSource
{
    /// <summary>Aucune image construite (scripts et instructions seulement).</summary>
    None,

    /// <summary>WinPE de l'ADK (<c>winpe.wim</c> et dossier <c>Media</c> du module WinPE).</summary>
    Adk,

    /// <summary>Index 1 du boot.wim du support Windows, exporté.</summary>
    MediaBootImage,
}

/// <summary>Kit de déploiement réseau tel qu'il sera produit (utilisé par les artefacts FOG et WDS).</summary>
/// <param name="Enabled">Le kit est demandé (<c>Deployment.Network.Enabled</c>).</param>
/// <param name="Source">Origine effective de l'image WinPE.</param>
/// <param name="MediaDirectory">Dossier du support WinPE du kit (<c>{output}\NetworkKit\Media</c>).</param>
/// <param name="BootImage">Image WinPE du kit (<c>Media\sources\boot.wim</c>).</param>
/// <param name="Architecture">Architecture du WinPE.</param>
internal sealed record NetworkKitInfo(bool Enabled, KitBuildSource Source, string MediaDirectory, string BootImage, ImageArchitecture Architecture)
{
    /// <summary>Le plan construit l'image WinPE du kit.</summary>
    public bool BuildsBootImage => Enabled && Source != KitBuildSource.None;

    /// <summary>Fichier du support du kit à héberger pour wimboot (<c>BCD</c>, <c>boot.sdi</c> ou <c>boot.wim</c>).</summary>
    public string HostedFileSource(string file) => file switch
    {
        "BCD" => WinPath.Combine(MediaDirectory, "Boot", "BCD"),
        "boot.sdi" => WinPath.Combine(MediaDirectory, "Boot", "boot.sdi"),
        _ => BootImage,
    };

    /// <summary>Cible de planification de l'image WinPE du kit (portée <c>kit#1</c>).</summary>
    public ImageTarget Target(WorkspaceLayout layout) => new()
    {
        Kind = ImageTargetKind.Kit,
        ImageFile = BootImage,
        Index = 1,
        Name = "NTLike WinPE",
        Architecture = Architecture,
        MountDirectory = layout.MountDirectoryFor(ImageTargetKind.Kit),
    };
}
