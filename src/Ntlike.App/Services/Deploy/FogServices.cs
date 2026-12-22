using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Deployment.Pxe;

namespace Ntlike.App.Services.Deploy;

/// <summary>Services des pages « FOG » et « PXE ».</summary>
[AppServiceModule]
public static class FogServices
{
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<FogConnector>();
        services.TryAddSingleton<FogSystemAccess>();
        services.TryAddSingleton<IPxeProbeNetwork>(_ => new PxeProbeNetwork());
        services.TryAddSingleton<PxeCards>();
        services.AddSingleton<FogConnection>();
        services.AddSingleton<ViewModels.Deploy.FogContext>();
    }
}
