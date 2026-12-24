using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.App.ViewModels.Desktop;

namespace Ntlike.App.Services.Desktop;

/// <summary>Services des pages « Bureau », « Réseau et sécurité » et « Support ».</summary>
[AppServiceModule]
public static class DesktopServices
{
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<SecretStore>();
        services.TryAddSingleton<IconFiles>();
        services.TryAddSingleton<AdditionInspector>();
        services.TryAddSingleton<AdditionServices>();
        services.TryAddSingleton<ILocalNetwork, LocalNetwork>();
    }
}
