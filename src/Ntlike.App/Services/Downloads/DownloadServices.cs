using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.Core.Downloads;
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
        services.AddSingleton<IDownloadCatalogs>(sp => new MicrosoftCatalogs(new DownloadCatalogService(
            sp.GetRequiredService<DownloadConnection>().Client,
            sp.GetRequiredService<IProcessRunner>(),
            DownloadCatalogService.DefaultCacheFolder,
            tools: sp.GetService<IToolLocator>())));
        services.AddSingleton(sp => new ImageDownloader(
            new FileDownloader(sp.GetRequiredService<DownloadConnection>().Client),
            new MediaPreparer(sp.GetRequiredService<IDismService>())));
        services.AddSingleton<DownloadQueue>();
        services.AddSingleton<IDownloadStatus>(sp => sp.GetRequiredService<DownloadQueue>());
    }
}

/// <summary>Client HTTP commun, libéré avec l'application.</summary>
public sealed class DownloadConnection : IDisposable
{
    public HttpClient Client { get; } = DownloadHttp.CreateClient();

    public void Dispose() => Client.Dispose();
}

/// <summary>Catalogues d'images Windows (remplaçables dans les tests).</summary>
public interface IDownloadCatalogs
{
    /// <summary>Images d'une famille ; <paramref name="refresh"/> relit les catalogues chez Microsoft.</summary>
    Task<DownloadCatalog> LoadAsync(WindowsFamily family, bool refresh, CancellationToken cancellationToken);

    /// <summary>Ajoute un catalogue <c>products.xml</c> ou <c>.cab</c> récupéré par l'utilisateur.</summary>
    Task<IReadOnlyList<DownloadableImage>> ImportAsync(string addressOrFile, CancellationToken cancellationToken);

    /// <summary>Page publique de téléchargement d'une famille.</summary>
    string? PageOf(WindowsFamily family);
}

internal sealed class MicrosoftCatalogs(DownloadCatalogService service) : IDownloadCatalogs
{
    public Task<DownloadCatalog> LoadAsync(WindowsFamily family, bool refresh, CancellationToken cancellationToken) =>
        Task.Run(() => service.LoadAsync(family, refresh, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<DownloadableImage>> ImportAsync(string addressOrFile, CancellationToken cancellationToken) =>
        Task.Run(() => service.ImportAsync(addressOrFile, cancellationToken), cancellationToken);

    public string? PageOf(WindowsFamily family) => service.PageOf(family);
}
