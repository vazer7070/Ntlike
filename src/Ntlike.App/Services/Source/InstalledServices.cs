using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.ViewModels.Installed;

namespace Ntlike.App.Services.Source;

/// <summary>Services de la page « Windows installé ».</summary>
[AppServiceModule]
public static class InstalledServices
{
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<InstalledContext>();
    }
}
