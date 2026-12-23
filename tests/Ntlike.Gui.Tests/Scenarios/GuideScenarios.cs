using System.IO;
using System.Text;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Unattend;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Un seul preset cohérent et sans erreur, « Postes Contoso », pour les captures de <c>docs/images</c>.</summary>
internal sealed class GuideScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages =>
    [
        typeof(ComponentsViewModel), typeof(TasksViewModel), typeof(FilesViewModel),
        typeof(UpdatesViewModel), typeof(DriversViewModel), typeof(FeaturesViewModel), typeof(AdditionsViewModel), typeof(SoftwareViewModel),
        typeof(TweaksViewModel), typeof(ServicesViewModel), typeof(RegistryViewModel), typeof(SettingsViewModel), typeof(DesktopViewModel),
        typeof(NetworkViewModel), typeof(UnattendViewModel), typeof(DomainViewModel), typeof(PostSetupViewModel), typeof(CommandsViewModel),
        typeof(FogViewModel), typeof(BootImageViewModel), typeof(MediaViewModel), typeof(OutputViewModel),
    ];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("guide", static (host, dism) =>
        {
            host.Session.LoadPreset(CreatePreset(), Path.Combine(CreateFiles(), "postes-contoso.ntlike.json"));
            SampleImage.Mount(host, dism);
            var components = host.Get<ComponentsViewModel>();
            _ = components.OnActivatedAsync();
            components.Filter = ComponentFilter.Removed;

            var files = host.Get<FilesViewModel>();
            _ = files.OnActivatedAsync();
            foreach (var path in new[] { "ProgramData", "Windows", @"Windows\Web", @"Windows\Web\Wallpaper" })
            {
                files.Explorer.Rows.First(r => r.Path == path).IsExpanded = true;
            }

            var media = host.Get<MediaViewModel>();
            _ = media.OnActivatedAsync();
            media.Explorer.Rows.First(r => r.Path == "sources").IsExpanded = true;

            var update = new DownloadItem(new Update(host.UpdateCatalog.Updates[0]));
            host.Get<DownloadQueue>().Items.Add(update);
            update.Report(new DownloadProgress(DownloadStage.Download, 1_913_851_290, 4_512_000_000, 54_525_952, TimeSpan.FromSeconds(49)));
            var pack = new DownloadItem(new DriverPackDownload(host.Get<DriverPackStore>(), "Pilotes", host.DriverPacks.Packs[0], static () => { }));
            host.Get<DownloadQueue>().Items.Add(pack);
            pack.Report(new DownloadProgress(DownloadStage.Download, 1_213_851_290, 2_912_000_000, 54_525_952, TimeSpan.FromSeconds(31)));

            var registry = host.Get<RegistryViewModel>();
            registry.SelectedOperation = registry.Operations[0];
            host.Get<DomainViewModel>().TestOutcome = new TestOutcome(true, "dc1.corp.contoso.com répond (LDAP, 2 ms)");
        }),
        new("guide-fog", static (host, dism) =>
        {
            FogScenarios.Connect(host, dism, "https://fog.contoso.com/fog");
            var hosts = host.Get<FogViewModel>().Hosts;
            FogScenarios.Wait(hosts.RefreshAsync());
            hosts.Hosts[1].IsChecked = true;
            hosts.Hosts[2].IsChecked = true;
        }),
    ];

    private static Preset CreatePreset()
    {
        var preset = new Preset { Name = "Postes Contoso" };
        preset.Components.RemoveAppx.AddRange(["Microsoft.BingNews*", "Microsoft.GamingApp*", "Microsoft.MicrosoftSolitaireCollection*", "Microsoft.XboxGamingOverlay*", "Clipchamp.Clipchamp*"]);
        preset.Components.RemoveBundles.AddRange(["copilot", "consumer-content", "maps", "family"]);
        preset.Components.DisableFeatures.Add("SMB1Protocol");
        preset.Components.RemovePaths.Add(@"Windows\Web\Screen");
        preset.Components.RemoveTasks.Add(@"\Microsoft\Windows\Customer Experience Improvement Program\*");
        preset.Components.DisableTasks.Add(@"\Microsoft\XblGameSave\*");
        preset.Settings.Files.Add(new FileCopy { Source = @"{preset}\Outils", Destination = @"ProgramData\Contoso\" });

        preset.Updates.Online = new OnlineUpdateOptions { Enabled = true };
        preset.Drivers.Packs.Add(new DriverPackReference { Manufacturer = "Dell", Model = "Latitude 5450", Identifiers = ["0CB1", "0CB2"] });
        preset.Drivers.Packs.Add(new DriverPackReference { Manufacturer = "HP", Model = "HP EliteBook 840 14 inch G11 Notebook PC" });
        preset.Features.EnableFeatures.Add("TelnetClient");
        preset.Features.AddCapabilities.AddRange(["OpenSSH.Server~~~~0.0.1.0", "Rsat.ActiveDirectory.DS-LDS.Tools~~~~0.0.1.0"]);
        preset.Features.CapabilitySource = @"{preset}\Capacites";

        preset.Registry.Tweaks.AddRange(["privacy.disable-telemetry", "privacy.disable-advertising-id", "consumer.disable-consumer-features", "shell.show-file-extensions", "edge.disable-first-run"]);
        preset.Services.Changes.AddRange(
        [
            new ServiceChange { Name = "DiagTrack", StartMode = ServiceStartMode.Disabled },
            new ServiceChange { Name = "RetailDemo", StartMode = ServiceStartMode.Disabled },
            new ServiceChange { Name = "XblAuthManager", StartMode = ServiceStartMode.Disabled },
        ]);
        preset.Registry.Operations.AddRange(
        [
            RegistryOperation.SetDword(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoRebootWithLoggedOnUsers", 1),
            RegistryOperation.SetString(@"HKLM\SOFTWARE\Contoso\Inventaire", "Dossier", @"%ProgramData%\Contoso", RegistryValueType.ExpandString),
            RegistryOperation.SetDword(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarAl", 0),
        ]);
        preset.Unattend.Enabled = true;
        preset.Unattend.ComputerNameMode = ComputerNameMode.Pattern;
        preset.Unattend.ComputerName = "PC-{SERIAL:8}";
        preset.Unattend.LocalAccounts.Add(new() { Name = "Support", Password = SecretValue.PromptAtBuild() });
        preset.Unattend.DiskLayout = DiskLayoutKind.UefiGptWithRecovery;
        preset.Domain.Mode = DomainJoinMode.PostSetup;
        preset.Domain.Domain = "corp.contoso.com";
        preset.Domain.OrganizationalUnit = "OU=Postes,DC=corp,DC=contoso,DC=com";
        preset.Domain.Username = "svc-jonction";
        preset.Domain.Password = SecretValue.PromptAtBuild();
        preset.Domain.LocalAdministrators.Add(@"CORP\Support-Postes");
        preset.Settings.Oem = new OemInformation { Manufacturer = "Contoso", SupportUrl = "https://aide.contoso.com" };
        preset.Settings.Appearance.Wallpaper = @"{preset}\fond.bmp";
        preset.Settings.Appearance.LockScreen = @"{preset}\verrouillage.bmp";
        preset.Settings.Appearance.UserPicture = @"{preset}\compte.bmp";

        preset.Additions.Shortcuts.Add(new ShortcutAddition { Name = "Portail Contoso", Target = "https://portail.contoso.com" });
        preset.Additions.FirewallRules.AddRange(
        [
            new FirewallRuleAddition { Name = "Bureau à distance", LocalPorts = "3389", RemoteAddresses = "10.0.0.0/8", Profiles = FirewallProfiles.Domain },
            new FirewallRuleAddition { Name = "Ping (IPv4)", Protocol = FirewallProtocol.IcmpV4 },
            new FirewallRuleAddition { Name = "Agent d'inventaire", LocalPorts = "8443", Program = @"C:\Program Files\Contoso\Inventaire\inventaire.exe" },
        ]);
        preset.Additions.Hosts.Add(new HostsEntry { Address = "10.0.0.5", Names = { "intranet.contoso.com" } });
        preset.Additions.EnvironmentVariables.Add(new EnvironmentVariableAddition { Name = "CONTOSO_SITE", Value = "Lyon" });

        preset.PostSetup.Software.AddRange(
        [
            new()
            {
                Name = "Client VPN",
                Kind = SoftwareKind.Msi,
                Source = @"{preset}\Logiciels\client-vpn.msi",
                Arguments = "SERVEUR=vpn.contoso.com",
                RestartAfter = RestartBehavior.WhenRequested,
                Conditions = new() { ComputerKinds = [ComputerKind.Laptop], Models = ["Latitude 5*", "EliteBook 8*"] },
            },
            new() { Name = "7-Zip", Kind = SoftwareKind.Winget, PackageId = "7zip.7zip", CatalogId = "7-zip", Embed = true },
            new() { Name = "Mozilla Firefox", Kind = SoftwareKind.Winget, PackageId = "Mozilla.Firefox", CatalogId = "firefox", Embed = true },
        ]);
        preset.PostSetup.Scripts.AddRange(
        [
            new() { Name = "Site de l'ordinateur", Content = "$cle = 'HKLM:\\SOFTWARE\\Contoso'\r\nNew-Item -Path $cle -Force | Out-Null\r\nSet-ItemProperty -Path $cle -Name Site -Value 'Lyon'\r\n" },
            new() { Name = "Partages réseau", Kind = ScriptKind.Cmd, Content = "net use S: \\\\serveur\\commun /persistent:yes\r\n", Phase = PostSetupPhase.EveryUserFirstLogon },
        ]);
        preset.Commands.AddRange(
        [
            new() { Name = "Copier les outils", Stage = BuildStage.BeforeUnmount, Content = "Copy-Item 'D:\\Outils' \"$env:NTLIKE_MOUNT\\Outils\" -Recurse\r\n" },
            new() { Name = "Copier l'ISO sur le serveur", Stage = BuildStage.AfterBuild, Content = "Copy-Item \"$env:NTLIKE_OUTPUT\\*.iso\" '\\\\serveur\\iso'\r\n" },
        ]);

        preset.BootImage.Enabled = true;
        preset.Media.Files.Add(new MediaFile { Source = @"{preset}\Outils", Destination = @"Outils\" });
        preset.Media.RemovePaths.Add("autorun.inf");
        preset.Output.Renames.Add(new EditionRename { Index = 6, Name = "Windows 11 Contoso" });
        preset.Output.RemoveOtherEditions = true;
        preset.Output.CreateIso = true;
        preset.Output.IsoPath = @"{output}\Postes-Contoso.iso";
        preset.Output.IsoLabel = "W11_CONTOSO";
        return preset;
    }

    /// <summary>Écrit les fichiers désignés par le preset, minuscules, et renvoie leur dossier.</summary>
    private static string CreateFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "ntlike-gui-guide");
        foreach (var (name, content) in new (string, byte[])[]
        {
            ("fond.bmp", DesktopSamples.Picture(960, 540)),
            ("verrouillage.bmp", DesktopSamples.Picture(960, 540, 20, 60, 90)),
            ("compte.bmp", DesktopSamples.Picture(448, 448, 180, 60, 40)),
            (@"Outils\diagnostic.cmd", "@echo off"u8.ToArray()),
            (@"Capacites\FoDMetadata_Client.cab", [0]),
            (@"Logiciels\client-vpn.msi", Encoding.ASCII.GetBytes("msi")),
        })
        {
            var path = Path.Combine([root, .. name.Split('\\')]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, content);
        }

        return root;
    }

    private sealed class Update(Core.Downloads.Updates.CatalogUpdate update) : OnlineDownload(update)
    {
        public override Task RunAsync(IProgress<DownloadProgress> progress, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
