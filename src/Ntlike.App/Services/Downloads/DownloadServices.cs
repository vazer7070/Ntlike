using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.App.Services.Source;
using Ntlike.App.ViewModels.Downloads;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Linux;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;

namespace Ntlike.App.Services.Downloads;

/// <summary>Services de la page « Télécharger ».</summary>
[AppServiceModule]
public static class DownloadServices
{
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<DownloadConnection>();
        services.TryAddSingleton<ISleepBlocker, SleepBlocker>();
        services.AddSingleton(sp => new DownloadCatalogService(
            sp.GetRequiredService<DownloadConnection>().Client,
            sp.GetRequiredService<IProcessRunner>(),
            DownloadCatalogService.DefaultCacheFolder,
            tools: sp.GetService<IToolLocator>(),
            direct: sp.GetRequiredService<DownloadConnection>().Direct));
        services.AddSingleton<IDownloadCatalogs>(sp => new MicrosoftCatalogs(sp.GetRequiredService<DownloadCatalogService>()));
        services.AddSingleton(sp => new LinuxDownloadService(sp.GetRequiredService<DownloadConnection>().Client, LinuxDownloadService.DefaultCacheFolder));
        services.AddSingleton<ILinuxCatalogs>(sp => new PublisherCatalogs(sp.GetRequiredService<LinuxDownloadService>()));
        services.AddSingleton(sp => new ImageDownloader(
            new FileDownloader(sp.GetRequiredService<DownloadConnection>().Client),
            new MediaPreparer(sp.GetRequiredService<IDismService>())));
        services.AddSingleton<DownloadQueue>();
        services.AddSingleton<IDownloadStatus>(sp => sp.GetRequiredService<DownloadQueue>());
        services.AddSingleton<IBackgroundActivity, DownloadActivity>();
        services.TryAddSingleton<ICompositions, Compositions>();
        services.AddSingleton<CompositionRunner>();
        services.AddSingleton<ComposeViewModel>();
    }
}

/// <summary>Client HTTP commun, libéré avec l'application.</summary>
public sealed class DownloadConnection : IDisposable
{
    public HttpClient Client { get; } = DownloadHttp.CreateClient();

    /// <summary>Client qui lit une redirection sans la suivre.</summary>
    public HttpClient Direct { get; } = DownloadHttp.CreateClient(followRedirects: false);

    public void Dispose()
    {
        Client.Dispose();
        Direct.Dispose();
    }
}

/// <summary>Catalogues d'images Windows (remplaçables dans les tests).</summary>
public interface IDownloadCatalogs
{
    /// <summary>Images d'une famille ; <paramref name="refresh"/> relit les catalogues chez Microsoft.</summary>
    Task<DownloadCatalog> LoadAsync(WindowsFamily family, bool refresh, CancellationToken cancellationToken);

    /// <summary>Ajoute les versions de l'index des versions anciennes, sans lire leurs catalogues.</summary>
    Task<DownloadCatalog> LoadOlderAsync(WindowsFamily family, CancellationToken cancellationToken) => LoadAsync(family, refresh: false, cancellationToken);

    /// <summary>Lit le catalogue d'une version ancienne.</summary>
    Task<DownloadCatalog> LoadVersionAsync(WindowsFamily family, string version, CancellationToken cancellationToken) => LoadAsync(family, refresh: false, cancellationToken);

    /// <summary>Lit les pages d'évaluation d'une version ; <paramref name="refresh"/> les relit même si le cache est récent.</summary>
    Task<DownloadCatalog> LoadEvaluationsAsync(WindowsFamily family, string version, bool refresh, CancellationToken cancellationToken) =>
        LoadAsync(family, refresh: false, cancellationToken);

    /// <summary>Ajoute un catalogue <c>products.xml</c> ou <c>.cab</c> récupéré par l'utilisateur.</summary>
    Task<IReadOnlyList<DownloadableImage>> ImportAsync(string addressOrFile, CancellationToken cancellationToken);

    /// <summary>Page publique de téléchargement d'une famille.</summary>
    string? PageOf(WindowsFamily family);
}

internal sealed class MicrosoftCatalogs(DownloadCatalogService service) : IDownloadCatalogs
{
    public Task<DownloadCatalog> LoadAsync(WindowsFamily family, bool refresh, CancellationToken cancellationToken) =>
        Task.Run(() => service.LoadAsync(family, refresh, cancellationToken), cancellationToken);

    public Task<DownloadCatalog> LoadOlderAsync(WindowsFamily family, CancellationToken cancellationToken) =>
        Task.Run(() => service.LoadOlderAsync(family, refresh: false, cancellationToken), cancellationToken);

    public Task<DownloadCatalog> LoadVersionAsync(WindowsFamily family, string version, CancellationToken cancellationToken) =>
        Task.Run(() => service.LoadVersionAsync(family, version, refresh: false, cancellationToken), cancellationToken);

    public Task<DownloadCatalog> LoadEvaluationsAsync(WindowsFamily family, string version, bool refresh, CancellationToken cancellationToken) =>
        Task.Run(() => service.LoadEvaluationsAsync(family, version, refresh, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<DownloadableImage>> ImportAsync(string addressOrFile, CancellationToken cancellationToken) =>
        Task.Run(() => service.ImportAsync(addressOrFile, cancellationToken), cancellationToken);

    public string? PageOf(WindowsFamily family) => service.PageOf(family);
}
