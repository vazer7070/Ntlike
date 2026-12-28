using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ntlike.App.Services.Finish;

/// <summary>Services des pages « Images de démarrage », « Sortie » et « Appliquer ».</summary>
[AppServiceModule]
public static class FinishServices
{
    public static void Register(IServiceCollection services)
    {
        services.TryAddSingleton<IFreeSpaceProbe, FreeSpaceProbe>();
        services.TryAddSingleton<OutputAnalyzer>();
        services.TryAddSingleton<PlanRunService>();
        services.TryAddSingleton<ExecutionPreconditions>();
        services.TryAddSingleton<StoppedBuildOpener>();
    }
}
