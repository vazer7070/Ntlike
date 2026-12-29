using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.App.ViewModels.Exchange;
using Ntlike.Core.Import;
using Ntlike.Core.Inventory;
using Ntlike.Core.Security;

namespace Ntlike.App.Services.Exchange;

/// <summary>Fenêtres d'import, de comparaison, d'historique et de copie anonyme.</summary>
public interface IExchangeWindows
{
    /// <summary>Montre la fenêtre et attend sa fermeture.</summary>
    /// <returns>Vrai si l'utilisateur a validé.</returns>
    bool Show(ExchangeWindowViewModel window);
}

/// <summary>Aucune fenêtre (hôte sans interface).</summary>
public sealed class NoExchangeWindows : IExchangeWindows
{
    public bool Show(ExchangeWindowViewModel window) => false;
}

/// <summary>Import, fusion, historique et export ; l'interface WPF fournit les fenêtres et le registre de l'ordinateur.</summary>
[AppServiceModule]
public static class ExchangeServices
{
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IExchangeWindows, NoExchangeWindows>();
        services.TryAddSingleton<ComputerRegistryRead>(_ => (_, _) => Task.FromResult<OfflineRegistryKey?>(null));
        services.TryAddSingleton(sp => new PresetHistory(protectors: sp.GetServices<ISecretProtector>()));
        services.TryAddSingleton(sp => new PresetAutosave(protectors: sp.GetServices<ISecretProtector>()));
        services.TryAddSingleton<AutosaveService>();
        services.TryAddSingleton<PresetExchangeViewModel>();
    }
}
