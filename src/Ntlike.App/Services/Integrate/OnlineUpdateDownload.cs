using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.App.Services.Downloads;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Integrate;

/// <summary>Services des mises à jour en ligne.</summary>
[AppServiceModule]
public static class OnlineServices
{
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(sp => new FileDownloader(sp.GetRequiredService<DownloadConnection>().Client));
        services.TryAddSingleton<IUpdateCatalog>(sp => new UpdateCatalogClient(sp.GetRequiredService<DownloadConnection>().Client));
        services.TryAddSingleton<IOnlineUpdateResolver, OnlineUpdateResolver>();
        services.TryAddSingleton<OnlineUpdateDownloader>();
        services.TryAddSingleton(_ => new PackageCache(PackageCache.DefaultFolder));
        services.TryAddSingleton(sp => new UpdateStorage(sp.GetRequiredService<PackageCache>()));
    }
}

/// <summary>Télécharge des mises à jour et des pilotes du catalogue par la file des téléchargements.</summary>
public sealed class OnlineUpdateDownloader(
    IUpdateCatalog catalog, FileDownloader downloader, DownloadQueue queue, IProcessRunner runner, IToolLocator? tools = null)
{
    /// <summary>File commune des téléchargements.</summary>
    public DownloadQueue Queue => queue;

    /// <summary>Dossier d'un pilote extrait.</summary>
    /// <param name="workspaceRoot">Racine de l'espace de travail.</param>
    /// <param name="update">Pilote.</param>
    public static string DriverFolder(string workspaceRoot, CatalogUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        var name = string.Concat(update.Title.Split([.. "<>:\"/\\|?*".ToCharArray(), .. Enumerable.Range(0, 32).Select(i => (char)i)])).Trim(' ', '.');
        name = (name.Length > 80 ? name[..80].TrimEnd(' ', '.') : name) + " " + update.Id[..Math.Min(8, update.Id.Length)];
        return Join(Join(workspaceRoot, "Drivers"), name.Trim());
    }

    /// <summary>Ajoute une mise à jour à la file.</summary>
    /// <param name="store">Dossier de destination.</param>
    /// <param name="update">Mise à jour.</param>
    /// <param name="kind">Type.</param>
    /// <param name="architecture">Architecture des fichiers gardés ; inconnue = toutes.</param>
    /// <param name="completed">Fichiers obtenus (fil de l'interface).</param>
    public DownloadItem Add(UpdateStore store, CatalogUpdate update, UpdateKind kind, ImageArchitecture architecture, Action<IReadOnlyList<string>> completed) =>
        queue.Add(new OnlineUpdateDownload(catalog, downloader, store, update, kind, architecture, completed));

    /// <summary>Ajoute un pilote à la file ; il est extrait dans <paramref name="folder"/>.</summary>
    public DownloadItem AddDriver(CatalogUpdate update, string folder, Action completed) =>
        queue.Add(new OnlineDriverDownload(catalog, downloader, runner, tools ?? DefaultToolLocator.Instance, update, folder, completed));

    private static string Join(string root, string name) =>
        OperatingSystem.IsWindows() || !Path.IsPathRooted(root) ? WinPath.Combine(root, name) : Path.Combine(root, name);
}

/// <summary>Téléchargement d'un résultat du catalogue.</summary>
public abstract class OnlineDownload(CatalogUpdate update) : DownloadJob
{
    public CatalogUpdate Update { get; } = update ?? throw new ArgumentNullException(nameof(update));

    public override string Key => "catalogue|" + Update.Id;

    public override string Title { get; } = NameOf(update);

    /// <summary>« Cumulative Windows 11 25H2 · KB5072033 ».</summary>
    internal static string NameOf(CatalogUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (update.IsDriver)
        {
            return update.Title;
        }

        var title = UpdateTitle.Parse(update.Title, update.Products);
        return title.Short + (title.Kb is { } kb ? $" · KB{kb}" : string.Empty);
    }

    /// <summary>Demande les fichiers au catalogue.</summary>
    private protected static async Task<IReadOnlyList<CatalogFile>> FindFilesAsync(IUpdateCatalog catalog, CatalogUpdate update, ImageArchitecture architecture, CancellationToken cancellationToken)
    {
        try
        {
            return UpdateStore.Select(await catalog.GetFilesAsync(update.Id, CatalogRead.Normal, cancellationToken).ConfigureAwait(false), architecture);
        }
        catch (UpdateCatalogException ex)
        {
            throw new DownloadException(ex.Kind == CatalogErrorKind.Network ? DownloadErrorKind.Network : DownloadErrorKind.InvalidCatalog, ex.Message, ex);
        }
    }
}

/// <summary>Mise à jour : ses fichiers restent dans le dossier des mises à jour.</summary>
internal sealed class OnlineUpdateDownload(
    IUpdateCatalog catalog,
    FileDownloader downloader,
    UpdateStore store,
    CatalogUpdate update,
    UpdateKind kind,
    ImageArchitecture architecture,
    Action<IReadOnlyList<string>> completed) : OnlineDownload(update)
{
    private IReadOnlyList<CatalogFile> _files = [];
    private IReadOnlyList<string> _paths = [];

    public override async Task RunAsync(IProgress<DownloadProgress> progress, CancellationToken cancellationToken)
    {
        _files = await FindFilesAsync(catalog, Update, architecture, cancellationToken).ConfigureAwait(false);
        _paths = store.PathsOf(await store.DownloadAsync(downloader, Update, kind, _files, progress, cancellationToken).ConfigureAwait(false));
    }

    public override void Discard() => store.Discard(Update, _files);

    public override void Complete() => completed(_paths);
}

/// <summary>Pilote : le <c>.cab</c> est extrait puis supprimé.</summary>
internal sealed class OnlineDriverDownload(
    IUpdateCatalog catalog, FileDownloader downloader, IProcessRunner runner, IToolLocator tools, CatalogUpdate update, string folder, Action completed)
    : OnlineDownload(update)
{
    private IReadOnlyList<string> _cabinets = [];

    public override async Task RunAsync(IProgress<DownloadProgress> progress, CancellationToken cancellationToken)
    {
        if (DriverCabinet.IsExtracted(folder))
        {
            return;
        }

        var files = await FindFilesAsync(catalog, Update, ImageArchitecture.Unknown, cancellationToken).ConfigureAwait(false);
        if (files.Count == 0)
        {
            throw new DownloadException(DownloadErrorKind.NotFound, "Le catalogue ne propose aucun fichier .cab.");
        }

        _cabinets = files.Select((f, i) => files.Count == 1 ? folder + ".cab" : $"{folder}.{i + 1}.cab").ToList();
        foreach (var (file, path) in files.Zip(_cabinets))
        {
            await downloader.DownloadAsync(
                new DownloadRequest { Address = file.Address, Destination = path, Sha256 = file.Sha256, Sha1 = file.Sha1 }, progress, cancellationToken).ConfigureAwait(false);
        }

        progress.Report(new DownloadProgress(DownloadStage.Prepare, 0, null));
        await DriverCabinet.ExtractAsync(_cabinets, folder, runner, tools, cancellationToken).ConfigureAwait(false);
        Discard();
    }

    public override void Discard()
    {
        foreach (var path in _cabinets)
        {
            FileDownloader.Discard(path);
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Encore ouvert (antivirus) : le fichier reste, sans conséquence.
            }
        }
    }

    public override void Complete() => completed();
}
