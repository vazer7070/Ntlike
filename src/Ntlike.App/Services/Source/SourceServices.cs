using Microsoft.Extensions.DependencyInjection;

namespace Ntlike.App.Services.Source;

/// <summary>Services du domaine « Source » : ISO, éditions, montage pour consultation, espace de travail et fichiers de preset.</summary>
[AppServiceModule]
public static class SourceServices
{
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IsoMountService>();
        services.AddSingleton<SourceInspector>();
        services.AddSingleton<ImageBrowseService>();
    }
}
