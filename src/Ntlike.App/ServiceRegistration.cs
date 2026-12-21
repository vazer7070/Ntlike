using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.App.Services;
using Ntlike.App.ViewModels;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;

namespace Ntlike.App;

public static class ServiceRegistration
{
    /// <summary>
    /// Enregistre les services applicatifs et toutes les pages (<see cref="PageViewModel"/> concrètes de cet assembly).
    /// L'hôte (WPF ou tests) doit enregistrer <see cref="IDialogService"/>, <see cref="IUiDispatcher"/>, <see cref="IClipboardService"/>,
    /// <see cref="IToolLocator"/>, <c>IRegistryEditor</c> et les <c>ISecretProtector</c> disponibles. La messagerie entre ViewModels passe par
    /// <see cref="IMessenger"/> (par défaut <see cref="WeakReferenceMessenger.Default"/>, remplaçable dans les tests).
    /// </summary>
    public static IServiceCollection AddNtlikeApp(this IServiceCollection services)
    {
        services.TryAddSingleton<IMessenger>(WeakReferenceMessenger.Default);
        services.AddSingleton<IAppSettingsStore, JsonAppSettingsStore>();
        services.AddSingleton(sp => sp.GetRequiredService<IAppSettingsStore>().Load());
        services.AddSingleton<ActivityLog>();
        services.AddSingleton<BusyService>();
        services.AddSingleton<IProcessRunner, ProcessRunner>();
        services.AddSingleton<IFileSystem, PhysicalFileSystem>();
        services.AddSingleton<IDismService>(sp => new DismService(
            sp.GetRequiredService<IProcessRunner>(),
            sp.GetService<IToolLocator>()?.DismPath ?? "dism.exe"));
        services.AddSingleton<ProjectSession>();
        services.TryAddSingleton<ISecretResolver>(sp => UiSecretResolver.Create(
            sp.GetServices<ISecretProtector>(),
            sp.GetRequiredService<IDialogService>()));
        services.TryAddSingleton<IPlanInputs>(PhysicalPlanInputs.Instance);
        services.AddSingleton(sp => new BuildService(
            sp.GetRequiredService<ProjectSession>(),
            sp.GetRequiredService<AppSettings>(),
            sp.GetService<IToolLocator>() ?? DefaultToolLocator.Instance,
            sp.GetRequiredService<IProcessRunner>(),
            sp.GetRequiredService<IFileSystem>(),
            sp.GetRequiredService<IDismService>(),
            sp.GetRequiredService<ISecretResolver>(),
            sp.GetService<IRegistryEditor>(),
            sp.GetRequiredService<IPlanInputs>()));
        services.AddSingleton<MainViewModel>();

        foreach (var pageType in DiscoverPageTypes())
        {
            services.AddSingleton(pageType);
            services.AddSingleton(typeof(PageViewModel), sp => sp.GetRequiredService(pageType));
        }

        return services;
    }

    /// <summary>Types de pages concrets déclarés dans Ntlike.App.</summary>
    public static IReadOnlyList<Type> DiscoverPageTypes() =>
        typeof(PageViewModel).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(PageViewModel).IsAssignableFrom(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();
}
