using Ntlike.Core.Downloads.Linux;

namespace Ntlike.App.Services.Downloads;

/// <summary>Listes des distributions Linux (remplaçables dans les tests).</summary>
public interface ILinuxCatalogs
{
    /// <summary>Systèmes proposés.</summary>
    IReadOnlyList<LinuxDownloadSystem> Systems { get; }

    /// <summary>Versions d'un système ; <paramref name="refresh"/> relit les sites même si le cache est récent.</summary>
    Task<LinuxVersionList> GetVersionsAsync(string system, bool refresh, CancellationToken cancellationToken);

    /// <summary>Fichiers d'une version.</summary>
    Task<LinuxFileList> GetFilesAsync(string system, string version, bool refresh, CancellationToken cancellationToken);

    /// <summary>Complète un fichier avant son téléchargement : taille exacte, empreinte.</summary>
    Task<LinuxDownload> ResolveAsync(LinuxDownload file, CancellationToken cancellationToken);
}

internal sealed class PublisherCatalogs(LinuxDownloadService service) : ILinuxCatalogs
{
    public IReadOnlyList<LinuxDownloadSystem> Systems => service.Systems;

    public Task<LinuxVersionList> GetVersionsAsync(string system, bool refresh, CancellationToken cancellationToken) =>
        Task.Run(() => service.GetVersionsAsync(system, refresh, cancellationToken), cancellationToken);

    public Task<LinuxFileList> GetFilesAsync(string system, string version, bool refresh, CancellationToken cancellationToken) =>
        Task.Run(() => service.GetFilesAsync(system, version, refresh, cancellationToken), cancellationToken);

    public Task<LinuxDownload> ResolveAsync(LinuxDownload file, CancellationToken cancellationToken) =>
        Task.Run(() => service.ResolveAsync(file, cancellationToken), cancellationToken);
}
