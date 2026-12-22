using Ntlike.App.Services.Source;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;

namespace Ntlike.App.Services.Linux;

/// <summary>Ouvre les images Linux ; laisse tout le reste au chemin des images Windows.</summary>
public sealed class LinuxSource(ProjectSession session, PresetDocumentService presets, SourceInspector windows, ActivityLog log)
{
    /// <summary>Extensions qui peuvent être celles d'une image Linux ; un dossier et un fichier .wim n'en sont jamais.</summary>
    private static readonly string[] Extensions = [".iso", ".img", ".raw", ".qcow2", ".vhdx", ".vmdk", ".squashfs", ".sfs", ".tar", ".gz", ".xz", ".zst", ".wsl"];

    /// <summary>Vrai s'il faut lire le fichier pour savoir si c'est une image Linux.</summary>
    public static bool CanRead(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Ouvre l'image si elle est reconnue comme une image Linux.</summary>
    /// <returns>Faux si ce n'en est pas une : rien n'a changé.</returns>
    public async Task<bool> TryOpenAsync(string path, CancellationToken cancellationToken = default)
    {
        LinuxImageInfo? image;
        try
        {
            image = await Task.Run(() => LinuxImageProbe.Read(path), cancellationToken).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Dossier, fichier absent ou illisible : l'ouverture habituelle l'expliquera.
            return false;
        }

        if (image is null)
        {
            return false;
        }

        if (session.Preset.System != PresetSystem.Linux && !presets.CreateEmpty(PresetSystem.Linux))
        {
            return true;
        }

        // Referme l'image Windows ouverte : une seule source à la fois.
        await windows.CloseAsync(cancellationToken).ConfigureAwait(true);
        session.LinuxImage = image;
        session.SourcePath = path;
        session.Settings.AddRecentSource(path);
        log.Success($"Image ouverte : {path} ({image.Name ?? image.Label}).");
        return true;
    }

    /// <summary>Une image Windows vient d'être ouverte : le preset d'une image Linux ne lui convient pas.</summary>
    public void Leave()
    {
        session.LinuxImage = null;
        if (session.Preset.System == PresetSystem.Linux)
        {
            presets.CreateEmpty(PresetSystem.Windows);
        }
    }
}
