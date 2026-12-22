using Microsoft.Extensions.DependencyInjection;

namespace Ntlike.App.Services.Registry;

/// <summary>Services des pages « Réglages », « Services », « Registre » et « Paramètres système ».</summary>
[AppServiceModule]
public static class RegistryServiceModule
{
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<ImageRegistryReader>();
        services.AddSingleton<EditionChoices>();
        services.AddSingleton<PresetPathResolver>();
        services.AddSingleton<RegFileInspector>();
        services.AddSingleton<PresetSectionValidator>();
        services.AddSingleton<SystemSettingsInspector>();
    }
}
