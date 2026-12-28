using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Components;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Matériel importé, recherche d'un pilote, packs du disque, pilotes conservés et parc FOG comparé.</summary>
internal sealed class DriverHardwareScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(DriversViewModel), typeof(FogViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        // Deux modèles, un pilote refusé, un périphérique cherché dans le catalogue ; trois packs sur le disque.
        new("materiel", static (host, dism) =>
        {
            var root = CreateFiles();
            host.Session.Settings.WorkspaceRoot = Path.Combine(root, "Espace");
            host.Session.LoadPreset(CreatePreset(), Path.Combine(root, "postes.ntlike.json"));
            SampleImage.Mount(host, dism);
            ((FakeImageInventory)host.Get<IImageInventory>()).DriverDatabase = DriverSamples.Windows;
            host.UpdateCatalog.AddUpdate(41, @"Goodix - Biometric - 3.6.111.130 USB\VID_27C6&PID_633C", "Drivers (Other Hardware)", "2026-03-18", 9_800_000, "a.cab");
            host.UpdateCatalog.AddUpdate(42, @"Goodix - Biometric - 3.4.52.70 USB\VID_27C6&PID_633C", "Drivers (Other Hardware)", "2025-06-02", 9_400_000, "b.cab");
            var page = host.Get<DriversViewModel>();
            page.Inbox.List.SearchText = ".inf";
            FogScenarios.Wait(page.Contents.AnalyzeCommand.ExecuteAsync(null));
            FogScenarios.Wait(page.Hardware.Catalog.SearchAsync(DriverSamples.Latitude.Devices[2], ImageTargets.Install));
        }),

        // Tout le parc, les modèles sans dossier et ceux que le matériel importé juge.
        new("parc", static (host, dism) =>
        {
            var root = CreateFiles();
            FogScenarios.Connect(host, dism);
            ((FakeImageInventory)host.Get<IImageInventory>()).DriverDatabase = DriverSamples.Windows;
            host.Session.Preset.Drivers.Hardware.Add(Path.Combine(root, "parc.materiel.json"));
            FogScenarios.Wait(host.Get<FogViewModel>().Drivers.CompareFleetCommand.ExecuteAsync(null));
        }),
    ];

    private static Preset CreatePreset()
    {
        var preset = new Preset { Name = "Postes de bureau" };
        preset.Drivers.Hardware.Add(@"{preset}\parc.materiel.json");
        preset.Drivers.Hardware.Add(@"\\serveur\deploiement\Materiel");
        preset.Drivers.Sources.Add(new DriverSource { Path = @"{preset}\Pilotes", Label = "Stockage Intel", Targets = ImageTargets.All, OnlyForHardware = true });
        preset.Drivers.Packs.Add(new DriverPackReference { Manufacturer = "Dell", Model = "Latitude 5450", OnlyForHardware = true });
        preset.Drivers.RemoveInboxDrivers.AddRange(["prn*.inf", "usbstor.inf"]);
        preset.Components.Protect.Add("printing");
        preset.Unattend.Enabled = true;
        preset.Unattend.DiskLayout = DiskLayoutKind.UefiGpt;
        preset.Unattend.TargetDisk.Choice = TargetDiskChoice.Smallest;
        return preset;
    }

    private static string CreateFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "NTLike-materiel");
        Write(Path.Combine(root, "parc.materiel.json"), DriverSamples.Json(DriverSamples.Latitude, DriverSamples.OptiPlex));
        Write(Path.Combine(root, "Pilotes", "Audio", "hdxdell.inf"), DriverSamples.Inf(@"HDAUDIO\FUNC_01&VEN_10EC&DEV_0236", "MEDIA", "6.0.9661.1") + new string(';', 1_400_000));
        Write(Path.Combine(root, "Pilotes", "Wifi", "netwtw14.inf"), DriverSamples.Inf(@"PCI\VEN_8086&DEV_51F0", "Net", "23.60.1.2") + new string(';', 2_400_000));
        Write(Path.Combine(root, "Pilotes", "iaStorVD.inf"), DriverSamples.Inf(DriverSamples.StorageId, "SCSIAdapter"));
        var packs = DriverPackStore.DefaultRoot(Path.Combine(root, "Espace"));
        foreach (var (model, year) in new[] { ("Latitude 5450", 2025), ("Latitude 5450", 2026), ("OptiPlex 7010", 2026) })
        {
            var name = $"Dell/{model}/Windows 11 {year}";
            Write(Path.Combine(packs, name, "e1d.inf"), DriverSamples.Inf(DriverSamples.NetworkId, "Net") + new string(';', 400_000));
            Write(Path.Combine(packs, name + ".json"), NtlikeJson.Serialize(new
            {
                pack = new DriverPack { Manufacturer = "Dell", Model = model, Os = DriverPackOs.Parse("11"), Date = new DateOnly(year, 4, 14), Address = $"https://exemple.fr/{model}-{year}.exe" },
                folder = name,
            }));
        }

        return root;
    }

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
