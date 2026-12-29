using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.App.ViewModels;

namespace Ntlike.App.Services.History;

/// <summary>Annulation et recherche dans le preset ouvert.</summary>
[AppServiceModule]
public static class HistoryServices
{
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<UndoService>();
        services.TryAddSingleton<SearchViewModel>();
        services.TryAddSingleton<AssistantLinkService>();
    }
}
