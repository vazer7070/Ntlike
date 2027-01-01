using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.PostSetup;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Core.Trials;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>États réunis pour les boutons qu'aucun autre scénario ne montre utilisables (voir <c>GestureTests</c>).</summary>
internal sealed class GestureScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages =>
    [
        typeof(SourceViewModel), typeof(WorkspaceViewModel), typeof(UpdatesViewModel), typeof(DriversViewModel), typeof(FeaturesViewModel),
        typeof(SoftwareViewModel), typeof(WdsViewModel), typeof(BootImageViewModel),
    ];

    public IEnumerable<GuiScenario> Scenarios =>
    [
        // Montages à reprendre, packs sur le disque, ordres imposés, dossiers à côté du preset, serveur WDS pas encore initialisé.
        new("boutons", static (host, dism) =>
        {
            var preset = new Preset { Name = "Poste d'atelier" };
            preset.Updates.Packages.Add(new UpdatePackage { Path = @"C:\Presets\MisesAJour\kb5050009.msu", Order = 2 });
            preset.Drivers.Sources.Add(new DriverSource { Path = @"C:\Presets\Pilotes" });
            preset.Features.EnableFeatures.Add("NetFx3");
            preset.Features.FeatureSource = @"D:\Fonctionnalites\sxs";
            preset.BootImage.Enabled = true;
            preset.BootImage.ProcessSetup = false;
            preset.BootImage.BypassHardwareRequirements = true;
            preset.PostSetup.Software.Add(new SoftwareItem { Name = "Client VPN", Kind = SoftwareKind.Msi, Source = @"D:\Logiciels\vpn.msi" });
            host.Session.LoadPreset(preset, @"C:\Presets\atelier.ntlike.json");
            host.Session.Settings.WorkspaceRoot = Path.Combine(Path.GetTempPath(), $"ntlike-boutons-{Environment.ProcessId}");
            AddPacks(DriverPackStore.DefaultRoot(host.Session.Settings.WorkspaceRoot));
            dism.Mounted.AddRange(
            [
                new MountedImageInfo { MountDir = @"D:\Montages\Atelier", ImageFile = SampleImage.InstallImage, Index = 1, ReadWrite = true, Status = "Needs Remount" },
                new MountedImageInfo { MountDir = Path.Combine(host.Session.Settings.WorkspaceRoot, "Mount", "Browse"), ImageFile = SampleImage.InstallImage, Index = 6, ReadWrite = false, Status = "Ok" },
            ]);

            // Un install.wim dans son support : l'ouvrir propose le support complet.
            var source = host.Get<SourceViewModel>();
            source.PathInput = SampleImage.InstallImage;
            source.LoadCommand.Execute(null);

            var software = host.Get<SoftwareViewModel>().List;
            software.Selected = software.Items[0];
            ((SoftwareItemViewModel)software.Items[0]).Installer = new InstallerInfo(SoftwareKind.Msi, "vpn.msi", ProductCode: "{6F6C1E0C-0B6B-4F4B-9B1E-0C5D7A1B2C3D}");

            var server = host.Get<WdsViewModel>().Server;
            server.Show(new WdsServerStatus { Computer = "SRV-WDS", System = "Windows Server 2025 Standard", Installed = true });
            server.AnswerClients = WdsAnswerClients.All;
        }),
        new("boutons-sans-droits", static (host, _) => host.Trials.Status = new TrialHostStatus { State = TrialHostState.NotElevated })
        {
            Pages = [typeof(SourceViewModel), typeof(WorkspaceViewModel), typeof(InstalledViewModel), typeof(TrialViewModel)],
            Services = static services =>
            {
                services.AddSingleton<IHostEnvironment>(new HostEnvironment(() => false));
                services.AddSingleton<IToolStatusProvider, Tools>();
            },
        },
    ];

    /// <summary>Deux révisions d'un même pack, comme NTLike les range.</summary>
    private static void AddPacks(string root)
    {
        foreach (var year in new[] { 2025, 2026 })
        {
            var name = $"Dell/Latitude 5450/Windows 11 {year}";
            var folder = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
            File.WriteAllText(Path.Combine(folder, "net.inf"), "[Version]\r\nClass=Net\r\n");
            File.WriteAllText(folder + ".json", NtlikeJson.Serialize(new
            {
                pack = new DriverPack { Manufacturer = "Dell", Model = "Latitude 5450", Os = DriverPackOs.Parse("11"), Date = new DateOnly(year, 1, 1), Address = $"https://exemple.fr/{year}.exe" },
                folder = name,
            }));
        }
    }

    /// <summary>NTLike ouvert sans les droits d'administrateur ; la relance est refusée par l'utilisateur.</summary>
    private sealed class Tools : IToolStatusProvider
    {
        public ToolStatusReport GetTools(bool refresh = false) =>
            new([new ToolStatusItem("DISM", ToolAvailability.Available, "10.0.26100.1742", @"C:\Windows\System32\dism.exe")], IsAdkInstalled: false, string.Empty);

        public ElevationReport GetElevation() => new(IsElevated: false, CanRestartElevated: true, "Droits d'administrateur nécessaires.");

        public bool RestartElevated() => false;
    }
}
