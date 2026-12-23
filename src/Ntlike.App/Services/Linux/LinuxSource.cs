using Ntlike.App.Services.Source;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Linux;

/// <summary>Lecture d'une image, remplaçable dans les tests : <see cref="LinuxImageProbe.Read(string, IProgress{double}?, CancellationToken)"/>.</summary>
public delegate LinuxImageInfo? LinuxImageRead(string path, IProgress<double>? progress, CancellationToken cancellationToken);

/// <summary>Ouvre les images Linux ; laisse tout le reste au chemin des images Windows.</summary>
public sealed class LinuxSource(ProjectSession session, PresetDocumentService presets, SourceInspector windows, ActivityLog log, LinuxImageRead read)
{
    /// <summary>Images d'installation de Windows : le reste se lit pour savoir ce que c'est.</summary>
    private static readonly string[] WindowsExtensions = [".wim", ".esd", ".swm"];

    /// <summary>Vrai s'il faut lire le fichier ou le dossier pour savoir si c'est une image Linux.</summary>
    public static bool CanRead(string path) => path.Length > 0 && !WindowsExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Image Linux contenue dans ce fichier ou ce dossier ; null si ce n'en est pas une. Ne change rien.</summary>
    /// <exception cref="SourceOperationException">Image Linux incomplète, abîmée ou d'un format que NTLike ne lit pas.</exception>
    public async Task<LinuxImageInfo?> ReadAsync(string path, IProgress<SourceProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var name = WinPath.GetFileName(path) is { Length: > 0 } fileName ? fileName : path;
        var report = progress is null ? null : new ImmediateProgress<double>(p => progress.Report(new SourceProgress($"Lecture de {name}…", p * 100)));
        try
        {
            return await Task.Run(() => read(path, report, cancellationToken), cancellationToken).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or ArgumentException)
        {
            // L'ouverture habituelle l'expliquera.
            return null;
        }
        catch (EndOfStreamException ex)
        {
            throw new SourceOperationException($"Image incomplète : {name}", "Téléchargez-la ou copiez-la de nouveau.", ex);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            throw new SourceOperationException($"Image illisible : {name}", ex.Message, ex);
        }
    }

    /// <summary>Fait de cette image la source du projet.</summary>
    /// <returns>Faux si l'utilisateur garde son preset pour une image Windows : rien n'a changé.</returns>
    public async Task<bool> OpenAsync(string path, LinuxImageInfo image, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (session.Preset.System != PresetSystem.Linux && !presets.CreateEmpty(PresetSystem.Linux))
        {
            return false;
        }

        // Referme l'image Windows ouverte : une seule source à la fois.
        await windows.CloseAsync(cancellationToken).ConfigureAwait(true);
        session.LinuxImage = image;
        session.SourcePath = path;
        session.Settings.AddRecentSource(path);
        log.Success($"Image ouverte : {path} ({image.Name ?? image.Label ?? image.Kind.ToString()}).");
        return true;
    }

    /// <summary>Ouvre l'image si elle est reconnue comme une image Linux.</summary>
    /// <returns>Faux si ce n'en est pas une : rien n'a changé.</returns>
    /// <exception cref="SourceOperationException">Image Linux incomplète, abîmée ou d'un format que NTLike ne lit pas.</exception>
    public async Task<bool> TryOpenAsync(string path, CancellationToken cancellationToken = default)
    {
        if (await ReadAsync(path, null, cancellationToken).ConfigureAwait(true) is not { } image)
        {
            return false;
        }

        await OpenAsync(path, image, cancellationToken).ConfigureAwait(true);
        return true;
    }

    /// <summary>Oublie l'image Linux ; le preset reste.</summary>
    public void Close() => session.LinuxImage = null;

    /// <summary>Une image Windows vient d'être ouverte : le preset d'une image Linux ne lui convient pas.</summary>
    public void Leave()
    {
        Close();
        if (session.Preset.System == PresetSystem.Linux)
        {
            presets.CreateEmpty(PresetSystem.Windows);
        }
    }
}
