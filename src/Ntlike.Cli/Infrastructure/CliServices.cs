using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands.Deploy;
using Ntlike.Cli.Planning;
using Ntlike.Core.Dism;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Platform.Windows;
using Ntlike.Platform.Windows.Registry;

namespace Ntlike.Cli;

/// <summary>Services injectés dans les commandes (constructeur). Les tests peuvent remplacer n'importe quel enregistrement.</summary>
public static class CliServices
{
    public static IServiceCollection Create()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IHostEnvironment, SystemHostEnvironment>();
        services.AddSingleton<WindowsToolLocator>(_ => new WindowsToolLocator());
        services.AddSingleton<IToolLocator>(sp => sp.GetRequiredService<WindowsToolLocator>());
        services.AddSingleton<ISecretProtector, DpapiSecretProtector>();
        services.AddSingleton<IProcessRunner, ProcessRunner>();
        services.AddSingleton<IFileSystem, PhysicalFileSystem>();
        services.AddSingleton<IRegistryEditor, NativeRegistryEditor>();
        services.AddSingleton<IDismService>(sp => new DismService(sp.GetRequiredService<IProcessRunner>(), sp.GetRequiredService<IToolLocator>().DismPath));
        services.AddSingleton<IImageInventory, OfflineImageInventory>();
        services.AddSingleton<IStandardInput, StandardInput>();
        services.AddSingleton(_ => new ErrorConsole(ConsoleFactory.CreateError()));
        services.AddSingleton<IDismServiceFactory, DismServiceFactory>();
        services.AddSingleton<SourceInspector>();
        services.AddSingleton(_ => DownloadHttp.CreateClient());
        services.AddSingleton<IUpdateCatalog>(sp => new UpdateCatalogClient(sp.GetRequiredService<HttpClient>()));
        services.AddSingleton(sp => new FileDownloader(sp.GetRequiredService<HttpClient>()));
        services.AddSingleton<IOnlineUpdateResolver, OnlineUpdateResolver>();
        services.AddSingleton<PlanPreparer>();
        services.AddSingleton<PlanRunner>();
        services.AddSingleton<DeploymentArtifacts>();
        services.AddSingleton<IFogClientFactory, FogClientFactory>();
        services.AddSingleton<FogConnector>();
        return services;
    }
}
