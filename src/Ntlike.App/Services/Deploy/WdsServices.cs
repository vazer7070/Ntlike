using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ntlike.App.Services.Deploy;

/// <summary>Services des pages « WDS » et « Kit réseau ».</summary>
[AppServiceModule]
public static class WdsServices
{
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IWdsServerClient, WdsServerClient>();
        services.TryAddSingleton<WdsNetworkKitPlans>();
    }
}
