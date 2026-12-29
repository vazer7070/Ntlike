using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.App.Services.Downloads;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.App.Services.Integrate;

/// <summary>Choix d'un pack de pilotes dans une boîte.</summary>
public interface IDriverPackPicker
{
    /// <summary>Ouvre la boîte sur les packs d'un modèle.</summary>
    /// <param name="query">Modèle cherché ; null = tous.</param>
    /// <param name="current">Choix à modifier, ou null.</param>
    /// <returns>Le pack choisi ; null si la boîte est fermée sans choix.</returns>
    Task<DriverPackReference?> PickAsync(DriverPackQuery? query, DriverPackReference? current = null);
}

/// <summary>Aucune boîte (hôte sans interface).</summary>
public sealed class NoDriverPackPicker : IDriverPackPicker
{
    public Task<DriverPackReference?> PickAsync(DriverPackQuery? query, DriverPackReference? current = null) => Task.FromResult<DriverPackReference?>(null);
}

/// <summary>Services des packs de pilotes ; l'interface WPF fournit <see cref="IDriverPackPicker"/>.</summary>
[AppServiceModule]
public static class DriverPackServices
{
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(sp => new FileDownloader(sp.GetRequiredService<DownloadConnection>().Client));
        services.TryAddSingleton<IDriverPackCatalog>(sp => new DriverPackCatalogClient(
            sp.GetRequiredService<DownloadConnection>().Client, sp.GetRequiredService<IProcessRunner>(), DriverPackCatalogClient.DefaultCacheFolder, sp.GetService<IToolLocator>()));
        services.TryAddSingleton(sp => new DriverPackStore(sp.GetRequiredService<FileDownloader>(), sp.GetRequiredService<IProcessRunner>(), sp.GetService<IToolLocator>()));
        services.TryAddSingleton<IDriverPackResolver, DriverPackResolver>();
        services.TryAddSingleton<IComputerIdentityReader, ComputerIdentityReader>();
        services.TryAddSingleton<IDriverPackPicker, NoDriverPackPicker>();
        services.TryAddSingleton<DriverPackDownloader>();
        services.TryAddTransient<DriverPackSearchViewModel>();
        services.TryAddTransient<DriverPackPickerViewModel>();
        services.TryAddTransient<DriverPacksViewModel>();
        services.TryAddTransient<DriverShelfViewModel>();
    }
}
