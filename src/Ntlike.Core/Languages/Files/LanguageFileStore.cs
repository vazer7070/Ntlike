using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Languages.Sources;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Languages.Files;

/// <summary>Supports de langues et de fonctionnalités de Microsoft, téléchargés dans un espace de travail et gardés s'ils sont signés.</summary>
public sealed class LanguageFileStore(FileDownloader downloader, IProcessRunner runner, IToolLocator? tools = null)
{
    private readonly IToolLocator _tools = tools ?? DefaultToolLocator.Instance;

    /// <summary>Faux pour les essais, dont le certificat n'est connu d'aucun Windows.</summary>
    internal bool ChecksAuthority { get; init; } = true;

    /// <summary>Dossier des supports d'un espace de travail.</summary>
    public static string DefaultRoot(string workspaceRoot) => UpdateStore.Join(UpdateStore.DefaultRoot(workspaceRoot), "Langues");

    /// <summary>Fichier d'un support téléchargé.</summary>
    public static string PathOf(string root, LanguageMedia media)
    {
        ArgumentNullException.ThrowIfNull(media);
        return UpdateStore.Join(root, media.FileName);
    }

    /// <summary>Télécharge et contrôle un support ; sans effet s'il est déjà là.</summary>
    /// <returns>Chemin du fichier.</returns>
    /// <exception cref="DownloadException">Fichier non reçu, ou qui n'est pas de Microsoft : il n'est pas gardé.</exception>
    public Task<string> GetAsync(LanguageMedia media, string path, IProgress<OnlineUpdateProgress>? progress = null, CancellationToken cancellationToken = default) =>
        ReceiveAsync(media, path, progress is null ? null : new Relay(media?.Name ?? string.Empty, progress), cancellationToken);

    /// <summary>Même travail ; l'avancement est celui de la file des téléchargements.</summary>
    /// <exception cref="DownloadException">Fichier non reçu, ou qui n'est pas de Microsoft : il n'est pas gardé.</exception>
    public async Task<string> ReceiveAsync(LanguageMedia media, string path, IProgress<DownloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(media);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (File.Exists(path))
        {
            return path;
        }

        // Le nom définitif n'est donné qu'à un fichier contrôlé : un arrêt pendant le contrôle ne laisse rien d'utilisable.
        var received = Received(path);
        if (!File.Exists(received))
        {
            await downloader.DownloadAsync(new DownloadRequest { Address = media.Address, Destination = received }, progress, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            if (LanguageSource.IsImagePath(path))
            {
                var check = new LanguageFileCheck(runner, _tools) { ChecksAuthority = ChecksAuthority };
                await Task.Run(() => check.RunAsync(received, progress is null ? null : new CheckRelay(new FileInfo(received).Length, progress), cancellationToken), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await ProgramSignature.CheckAsync(received, "Microsoft", ["Microsoft Corporation"], runner, _tools, cancellationToken).ConfigureAwait(false);
            }

            File.Move(received, path);
        }
        catch (DownloadException)
        {
            File.Delete(received);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DownloadException(DownloadErrorKind.Disk, "Fichier reçu impossible à ranger.", ex);
        }

        return path;
    }

    /// <summary>Supprime ce qu'un téléchargement abandonné a laissé.</summary>
    /// <param name="path">Fichier demandé à <see cref="ReceiveAsync"/>.</param>
    public static void Discard(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        FileDownloader.Discard(Received(path));
        File.Delete(Received(path));
    }

    private static string Received(string path) => path + ".recu";

    private sealed class Relay(string name, IProgress<OnlineUpdateProgress> progress) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => progress.Report(new OnlineUpdateProgress(
            value.Stage == DownloadStage.Verify ? $"Contrôle de {name}"
                : $"Téléchargement de {name} : {DownloadText.Amount(value.Bytes, value.Total)}" + (value.BytesPerSecond is { } rate ? $", {DownloadText.Rate(rate)}" : string.Empty),
            value.Percent));
    }

    private sealed class CheckRelay(long size, IProgress<DownloadProgress> progress) : IProgress<double>
    {
        public void Report(double value) => progress.Report(new DownloadProgress(DownloadStage.Verify, size, size) { StagePercent = value });
    }
}
