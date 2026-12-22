using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ntlike.App.Services.Source;

/// <summary>Services du domaine « Source » : ISO, éditions, montage pour consultation, espace de travail et fichiers de preset.</summary>
/// <remarks>
/// L'hôte peut fournir ses propres <see cref="IToolStatusProvider"/> et <see cref="IPresetDialogs"/> (l'interface WPF le fait) ;
/// les implémentations enregistrées ici suffisent aux tests et aux contextes sans fenêtre.
/// </remarks>
[AppServiceModule]
public static class SourceServices
{
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IsoMountService>();
        services.AddSingleton<SourceInspector>();
        services.AddSingleton<ImageBrowseService>();
        services.AddSingleton<WorkspaceChecker>();

        // Une opération par page.
        services.AddTransient<PageOperation>();
        services.AddSingleton<PresetDocumentService>();
        services.TryAddSingleton<IDriveProbe, SystemDriveProbe>();
        services.TryAddSingleton<IToolStatusProvider, LocatorToolStatusProvider>();
        services.TryAddSingleton<IPresetFileStore, PresetFileStore>();
        services.TryAddSingleton<IPresetDialogs, BasicPresetDialogs>();
    }
}
