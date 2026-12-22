using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>États des pages « Images de démarrage », « Sortie » et « Appliquer » que les scénarios communs ne montrent pas.</summary>
internal sealed class FinishScenarios : IGuiScenarioSource
{
    public IEnumerable<GuiScenario> Scenarios =>
    [
        // Options de sortie et de démarrage remplies, avec des combinaisons à corriger.
        new("finition", static (host, dism) =>
        {
            var preset = PresetTemplates.Create("windows11-pro-allege");
            preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes\Stockage", Targets = ImageTargets.All });
            preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes\Reseau", Targets = ImageTargets.Boot });
            preset.Drivers.RemoveDrivers.Add("ancien*.inf");
            preset.Drivers.RemoveDriverTargets = ImageTargets.Install | ImageTargets.WinRE;
            preset.Updates.Packages.Add(new UpdatePackage { Path = @"D:\MisesAJour\kb5050009-safeos.cab", Targets = ImageTargets.WinRE });
            preset.BootImage.Enabled = true;
            preset.BootImage.ProcessWinPE = false;
            preset.BootImage.BypassHardwareRequirements = true;
            preset.Output.Renames.Add(new EditionRename { Index = 6, Name = "Windows 11 Poste standard", Description = "Configuration du service informatique" });
            preset.Output.Renames.Add(new EditionRename { Index = 9, Name = "Windows 11 Poste nomade" });
            preset.Output.RemoveOtherEditions = true;
            preset.Output.Compression = CompressionKind.Recovery;
            preset.Output.SplitImage = true;
            preset.Output.CreateIso = true;
            preset.Output.IsoPath = @"{output}\Poste-standard-2026.iso";
            preset.Output.IsoLabel = "Poste standard 2026";
            preset.Output.IsoBootMode = IsoBootMode.UefiOnly;
            preset.Output.IsoBootCertificate = IsoBootCertificate.UefiCa2023;
            preset.Output.IsoNoPrompt = true;
            host.Session.LoadPreset(preset, @"C:\Presets\poste-standard.ntlike.json");
            SampleImage.Mount(host, dism);
        }),
    ];
}
