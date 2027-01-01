using System.Reflection;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.App.Services;
using Ntlike.App.ViewModels;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;

namespace Ntlike.App;

public static class ServiceRegistration
{
    /// <summary>
    /// Enregistre les services applicatifs et toutes les pages (<see cref="PageViewModel"/> concrètes de cet assembly).
    /// L'hôte (WPF ou tests) doit enregistrer <see cref="IDialogService"/>, <see cref="IUiDispatcher"/>, <see cref="IClipboardService"/>,
    /// <see cref="IToolLocator"/>, <c>IRegistryEditor</c> et les <c>ISecretProtector</c> disponibles, et de préférence
    /// <see cref="IHostEnvironment"/> (élévation réelle ; par défaut : non élevé). La messagerie entre ViewModels passe par
    /// <see cref="IMessenger"/> (par défaut <see cref="WeakReferenceMessenger.Default"/>, remplaçable dans les tests).
    /// </summary>
    public static IServiceCollection AddNtlikeApp(this IServiceCollection services)
    {
        services.TryAddSingleton<IMessenger>(WeakReferenceMessenger.Default);
        services.AddSingleton<IAppSettingsStore, JsonAppSettingsStore>();
        services.AddSingleton(sp => sp.GetRequiredService<IAppSettingsStore>().Load());
        services.AddSingleton<Favorites>();
        services.AddSingleton<ActivityLog>();
        services.AddSingleton<BusyService>();
        services.AddSingleton<IProcessRunner, ProcessRunner>();
        services.AddSingleton<IFileSystem, PhysicalFileSystem>();
        services.AddSingleton<IDismService>(sp => new DismService(
            sp.GetRequiredService<IProcessRunner>(),
            sp.GetService<IToolLocator>()?.DismPath ?? "dism.exe",
            new DismServiceOptions
            {
                MountHolders = sp.GetService<IMountHolders>(),
                Registry = sp.GetService<IRegistryEditor>(),
                RegPath = (sp.GetService<IToolLocator>() ?? DefaultToolLocator.Instance).RegPath,
            }));
        services.TryAddSingleton<ILiveHives, ThisComputerHives>();
        services.TryAddSingleton<IImageInventory, OfflineImageInventory>();
        services.TryAddSingleton<IInstalledHost, InstalledHost>();
        services.TryAddSingleton<InstalledDraft>();
        services.AddSingleton<ProjectSession>();
        services.TryAddSingleton<IHostEnvironment>(_ => new HostEnvironment());
        services.TryAddSingleton<IShellService>(_ => new ShellService());
        services.AddSingleton<AppLifetime>();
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
            sp.GetRequiredService<IPlanInputs>(),
            sp));
        services.AddSingleton<MainViewModel>();

        foreach (var module in DiscoverServiceModules())
        {
            module.Invoke(null, [services]);
        }

        foreach (var pageType in DiscoverPageTypes())
        {
            services.AddSingleton(pageType);
            services.AddSingleton(typeof(PageViewModel), sp => sp.GetRequiredService(pageType));
        }

        return services;
    }

    /// <summary>Types de pages concrets déclarés dans Ntlike.App.</summary>
    /// <summary>
    /// Méthodes <c>public static void Register(IServiceCollection)</c> des classes marquées <see cref="AppServiceModuleAttribute"/>,
    /// dans l'ordre de leur nom complet.
    /// </summary>
    public static IReadOnlyList<MethodInfo> DiscoverServiceModules() =>
        typeof(ServiceRegistration).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<AppServiceModuleAttribute>() is not null)
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .Select(t => t.GetMethod("Register", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceCollection)])
                ?? throw new InvalidOperationException(
                    $"{t.FullName} est marqué [AppServiceModule] mais n'a pas de méthode public static void Register(IServiceCollection)."))
            .ToList();

    public static IReadOnlyList<Type> DiscoverPageTypes() =>
        typeof(PageViewModel).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(PageViewModel).IsAssignableFrom(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();
}

/// <summary>
/// Marque une classe statique qui enregistre les services d'un domaine de l'interface (FOG, source, catalogues...) :
/// elle expose <c>public static void Register(IServiceCollection services)</c>, appelée par
/// <see cref="ServiceRegistration.AddNtlikeApp"/> avant l'enregistrement des pages. Évite de modifier
/// <c>ServiceRegistration</c> pour chaque domaine.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AppServiceModuleAttribute : Attribute;
