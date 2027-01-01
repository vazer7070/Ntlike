using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands.Deploy;
using Ntlike.Cli.Commands.Download;
using Ntlike.Cli.Commands.Host;
using Ntlike.Cli.Commands.Image;
using Ntlike.Cli.Commands.Linux;
using Ntlike.Cli.Mcp;
using Ntlike.Cli.Planning;
using Ntlike.Core.Assistants;
using Ntlike.Core.Dism;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Inventory;
using Ntlike.Core.Languages.Files;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Hosts.Wsl;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Media.Usb;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Updates;
using Ntlike.Platform.Windows;
using Ntlike.Platform.Windows.Mounts;
using Ntlike.Platform.Windows.Registry;
using Ntlike.Platform.Windows.Wsl;
using Spectre.Console;
using Spectre.Console.Cli;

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
        services.AddSingleton<IMountHolders, WindowsMountHolders>();
        services.AddSingleton<IDismService>(sp => new DismService(sp.GetRequiredService<IProcessRunner>(), sp.GetRequiredService<IToolLocator>().DismPath, new DismServiceOptions { MountHolders = sp.GetService<IMountHolders>() }));
        services.AddSingleton<IUsbDiskReader, UsbDiskReader>();
        services.AddSingleton<ILiveHives, ThisComputerHives>();
        services.AddSingleton<IImageInventory, OfflineImageInventory>();
        services.AddSingleton<InstalledHost>();
        services.AddSingleton<InstalledDraft>();
        services.AddSingleton<HostPlans>();
        services.AddSingleton<IStandardInput, StandardInput>();
        services.AddSingleton(_ => new ErrorConsole(ConsoleFactory.CreateError()));
        services.AddSingleton<IDismServiceFactory, DismServiceFactory>();
        services.AddSingleton<SourceInspector>();
        services.AddSingleton(_ => DownloadHttp.CreateClient());
        services.AddSingleton<IUpdateCatalog>(sp => new UpdateCatalogClient(sp.GetRequiredService<HttpClient>()));
        services.AddSingleton(sp => new FileDownloader(sp.GetRequiredService<HttpClient>()));
        services.AddSingleton<IOnlineUpdateResolver, OnlineUpdateResolver>();
        services.AddSingleton(_ => new PackageCache(PackageCache.DefaultFolder));
        services.AddSingleton(sp => new UpdateStorage(sp.GetRequiredService<PackageCache>()));
        services.AddSingleton<ImageUpdateReader>();
        services.AddSingleton<IDriverPackCatalog>(sp => new DriverPackCatalogClient(
            sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<IProcessRunner>(), DriverPackCatalogClient.DefaultCacheFolder, sp.GetRequiredService<IToolLocator>()));
        services.AddSingleton(sp => new DriverPackStore(sp.GetRequiredService<FileDownloader>(), sp.GetRequiredService<IProcessRunner>(), sp.GetRequiredService<IToolLocator>()));
        services.AddSingleton<IDriverPackResolver, DriverPackResolver>();
        services.AddSingleton(sp => new LanguageFileStore(sp.GetRequiredService<FileDownloader>(), sp.GetRequiredService<IProcessRunner>(), sp.GetRequiredService<IToolLocator>()));
        services.AddSingleton<ILanguageFileResolver, LanguageFileResolver>();
        services.AddSingleton(_ => new LanguageSourceMemory(LanguageSourceMemory.DefaultFile));
        services.AddSingleton<Core.Drivers.Hardware.IHardwareCollector, Core.Drivers.Hardware.HardwareCollector>();
        services.AddSingleton<IComputerIdentityReader, ComputerIdentityReader>();
        services.AddSingleton(_ => new LinuxHostSettingsFile());
        services.AddSingleton(_ => new AssistantAccessFile());
        services.AddSingleton(new CommandServices(Create));
        services.AddSingleton(new PresetLinkName(PresetLink.DefaultName));
        services.AddSingleton<LinuxHostChoice>();
        services.AddSingleton<ICommandInterceptor, LinuxHostInterceptor>();
        services.AddSingleton<IWslMachine, WindowsWslMachine>();
        services.AddSingleton(sp => new LinuxHostSelector(
            sp.GetRequiredService<IWslMachine>(),
            LinuxHostTrust.CreateSecrets(
                sp.GetRequiredService<ErrorConsole>().ForPrompts(sp.GetRequiredService<IAnsiConsole>()),
                sp.GetServices<ISecretProtector>(),
                sp.GetRequiredService<IHostEnvironment>().GetEnvironmentVariable),
            () => sp.GetRequiredService<LinuxHostChoice>().Settings));
        services.AddSingleton<ILinuxHost>(sp => sp.GetRequiredService<LinuxHostSelector>());
        services.AddSingleton<ILinuxHostManager, LinuxHostManager>();
        services.AddSingleton<ILinuxHostKeys, LinuxHostKeys>();
        services.AddSingleton<LinuxHostTrust>();
        services.AddSingleton<LinuxCommandContext>();
        services.AddSingleton<LinuxSessions>();
        services.AddSingleton<ILinuxRootReader, LinuxRootReader>();
        services.AddSingleton<LinuxInventory>();
        services.AddSingleton(_ => new LinuxPackageIndexStore(LinuxPackageIndexStore.DefaultFolder));
        services.AddSingleton<LinuxPackageIndexReader>();
        services.AddSingleton(sp => new Core.Import.PresetHistory(protectors: sp.GetServices<ISecretProtector>()));
        services.AddSingleton<PresetWriter>();
        services.AddSingleton<Core.Import.ComputerRegistryRead>(_ => LiveRegistryReader.ReadAsync);
        services.AddSingleton<PlanPreparer>();
        services.AddSingleton<PlanRunner>();
        services.AddSingleton<Commands.Conversion.ConversionRunner>();
        services.AddSingleton(_ => new Core.Conversion.BuildQueue());
        services.AddSingleton<Commands.Report.ReportSource>();
        services.AddSingleton<IInstalledHost>(sp => sp.GetRequiredService<InstalledHost>());
        services.AddSingleton<Core.Trials.ITrialDiskReader, Core.Trials.TrialDiskReader>();
        services.AddSingleton<Core.Trials.HyperVTrialHost>();
        services.AddSingleton<Core.Trials.QemuTrialHost>();
        services.AddSingleton<Core.Trials.ITrialHost>(sp => sp.GetRequiredService<IHostEnvironment>().IsWindows ? sp.GetRequiredService<Core.Trials.HyperVTrialHost>() : sp.GetRequiredService<Core.Trials.QemuTrialHost>());
        services.AddSingleton<Core.Trials.TrialStore>();
        services.AddSingleton<Core.Trials.TrialRunner>();
        services.AddSingleton<Commands.Trials.TrialServices>();
        services.AddSingleton<DeploymentArtifacts>();
        services.AddSingleton(_ => new DownloadConnection());
        services.AddSingleton<DownloadService>();
        services.AddSingleton<Commands.Compose.Composers>();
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
