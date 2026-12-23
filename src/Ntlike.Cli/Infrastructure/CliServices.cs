using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands.Deploy;
using Ntlike.Cli.Commands.Download;
using Ntlike.Cli.Planning;
using Ntlike.Core.Dism;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Media.Usb;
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
        services.AddSingleton(_ => LocalPathFileSystem.ForThisComputer());
        services.AddSingleton<IRegistryEditor, NativeRegistryEditor>();
        services.AddSingleton<IDismService>(sp => new DismService(sp.GetRequiredService<IProcessRunner>(), sp.GetRequiredService<IToolLocator>().DismPath));
        services.AddSingleton<IUsbDiskReader, UsbDiskReader>();
        services.AddSingleton<IImageInventory, OfflineImageInventory>();
        services.AddSingleton<IStandardInput, StandardInput>();
        services.AddSingleton(_ => new ErrorConsole(ConsoleFactory.CreateError()));
        services.AddSingleton<IDismServiceFactory, DismServiceFactory>();
        services.AddSingleton<SourceInspector>();
        services.AddSingleton(_ => DownloadHttp.CreateClient());
        services.AddSingleton<IUpdateCatalog>(sp => new UpdateCatalogClient(sp.GetRequiredService<HttpClient>()));
        services.AddSingleton(sp => new FileDownloader(sp.GetRequiredService<HttpClient>()));
        services.AddSingleton<IOnlineUpdateResolver, OnlineUpdateResolver>();
        services.AddSingleton<IDriverPackCatalog>(sp => new DriverPackCatalogClient(
            sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<IProcessRunner>(), DriverPackCatalogClient.DefaultCacheFolder, sp.GetRequiredService<IToolLocator>()));
        services.AddSingleton(sp => new DriverPackStore(sp.GetRequiredService<FileDownloader>(), sp.GetRequiredService<IProcessRunner>(), sp.GetRequiredService<IToolLocator>()));
        services.AddSingleton<IDriverPackResolver, DriverPackResolver>();
        services.AddSingleton<IComputerIdentityReader, ComputerIdentityReader>();
        services.AddSingleton<ILinuxHost>(_ => OperatingSystem.IsWindows() ? new WslLinuxHost() : new LocalLinuxHost());
        services.AddSingleton<LinuxSessions>();
        services.AddSingleton<PlanPreparer>();
        services.AddSingleton<PlanRunner>();
        services.AddSingleton<DeploymentArtifacts>();
        services.AddSingleton(_ => new DownloadConnection());
        services.AddSingleton<DownloadService>();
        services.AddSingleton<Core.Deployment.Pxe.IPxeProbeNetwork>(_ => new Core.Deployment.Pxe.PxeProbeNetwork());
        services.AddSingleton<IFogClientFactory, FogClientFactory>();
        services.AddSingleton<FogEngineServices>();
        services.AddSingleton<Core.Deployment.Fog.Publishing.FogConnector>(sp => sp.GetRequiredService<FogEngineServices>());
        services.AddSingleton<Core.Deployment.Fog.Capture.IFogCaptureClientFactory>(sp => sp.GetRequiredService<FogEngineServices>());
        services.AddSingleton<IFogShells, FogShells>();
        services.AddSingleton<Core.Deployment.Fog.ModelDrivers.IFogServerShellFactory>(sp => sp.GetRequiredService<IFogShells>());
        services.AddSingleton<FogSsh>();
        services.AddSingleton<FogConnector>();
        return services;
    }
}
