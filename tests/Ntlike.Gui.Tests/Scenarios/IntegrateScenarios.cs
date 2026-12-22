using System.IO;
using System.Text;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>
/// Pages « Intégrer » remplies : mises à jour, pilotes, fonctionnalités et ajouts, avec de vrais fichiers (minuscules) dans
/// le dossier temporaire, car l'analyse des pages lit le disque.
/// </summary>
internal sealed class IntegrateScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(DriversViewModel), typeof(UpdatesViewModel), typeof(FeaturesViewModel), typeof(AdditionsViewModel)];

    public IEnumerable<GuiScenario> Scenarios =>
    [
        new("integration", static (host, dism) =>
        {
            var root = CreateFiles();
            var preset = CreatePreset();
            host.Session.LoadPreset(preset, Path.Combine(root, "postes-atelier.ntlike.json"));
            SampleImage.Mount(host, dism);
            host.Main.Pages.OfType<DriversViewModel>().Single().Contents.AnalyzeCommand.Execute(null);
        }),
        new("integration-manuel", static (host, dism) =>
        {
            var root = CreateFiles();
            var preset = CreatePreset();
            preset.Updates.AutoOrder = false;
            preset.Updates.Packages[3].Order = 10;
            preset.Updates.Packages[0].Order = 20;
            preset.Updates.StartComponentCleanup = false;
            preset.Updates.ResetBase = true;
            preset.Drivers.RemoveInboxDrivers.Add("!prnms003.inf");
            preset.Features.EnableFeatures.Add("SMB1Protocol");
            host.Session.LoadPreset(preset, Path.Combine(root, "postes-atelier.ntlike.json"));
            SampleImage.Mount(host, dism);
            var drivers = host.Main.Pages.OfType<DriversViewModel>().Single();
            drivers.Inbox.List.SearchText = ".inf";
            drivers.ThirdParty.List.IsGrouped = true;
            host.Main.Pages.OfType<FeaturesViewModel>().Single().List.IsGrouped = true;
            host.Main.Pages.OfType<AdditionsViewModel>().Single().Capabilities.Language = string.Empty;
        }),
    ];

    private static Preset CreatePreset()
    {
        var preset = new Preset { Name = "Postes d'atelier" };
        preset.Updates.Packages.AddRange(
        [
            new() { Path = @"{preset}\MisesAJour\windows11.0-kb5043080-x64_953449672073f8fb99badb4cc6d5d7849b9c83e8.msu" },
            new() { Path = @"{preset}\MisesAJour\windows11.0-kb5048667-x64_d4ad0ca69de9a02bc356757581e0e0d6960c9f93.msu", Targets = ImageTargets.Install | ImageTargets.WinRE },
            new() { Path = @"{preset}\MisesAJour\windows11.0-kb5049622-x64-ndp481.msu" },
            new() { Path = @"{preset}\Dynamiques", Targets = ImageTargets.WinRE },
            new() { Path = @"D:\Anciens\windows11.0-kb5031354-arm64.msu", Enabled = false },
        ]);
        preset.Updates.StartComponentCleanup = true;
        preset.Features.EnableFeatures.AddRange(["NetFx3", "Microsoft-Hyper-V-All"]);
        preset.Features.AddCapabilities.AddRange(["OpenSSH.Server~~~~0.0.1.0", "Rsat.ActiveDirectory.DS-LDS.Tools~~~~0.0.1.0"]);
        preset.Features.CapabilitySource = @"{preset}\FonctionnalitesALaDemande";
        preset.Features.AddAppx.AddRange(
        [
            new()
            {
                PackagePath = @"{preset}\Applications\Contoso.PosteDeTravail_2.5.0.0_x64.msixbundle",
                DependencyPackagePaths = { @"{preset}\Applications\Microsoft.VCLibs.x64.14.00.Desktop.appx", @"{preset}\Applications\Microsoft.UI.Xaml.2.8.appx" },
                LicensePath = @"{preset}\Applications\Contoso.PosteDeTravail_License1.xml",
            },
            new() { PackagePath = @"{preset}\Applications\Contoso.Inventaire.zip", Regions = "all" },
        ]);
        preset.Components.DisableFeatures.AddRange(["SMB1Protocol", "Printing-XPS*"]);
        preset.Drivers.Sources.AddRange(
        [
            new() { Path = @"{preset}\Pilotes\Dell", Label = "Dell OptiPlex 7020", Targets = ImageTargets.Install | ImageTargets.BootWinPE },
            new() { Path = @"{preset}\Pilotes\Imprimantes" },
            new() { Path = @"E:\Pilotes\Absents", Enabled = false },
        ]);
        preset.Drivers.RemoveDrivers.AddRange(["hpdskflt.inf", "prnms*.inf"]);
        preset.Drivers.RemoveInboxDrivers.AddRange(["prn*.inf", "usbstor.inf"]);
        return preset;
    }

    /// <summary>Crée (ou recrée) les fichiers désignés par le preset et renvoie leur dossier.</summary>
    private static string CreateFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "NTLike-integration");
        foreach (var file in new[]
                 {
                     @"MisesAJour\windows11.0-kb5043080-x64_953449672073f8fb99badb4cc6d5d7849b9c83e8.msu",
                     @"MisesAJour\windows11.0-kb5048667-x64_d4ad0ca69de9a02bc356757581e0e0d6960c9f93.msu",
                     @"MisesAJour\windows11.0-kb5049622-x64-ndp481.msu",
                     @"Dynamiques\SafeOS\windows11.0-kb5048779-x64.cab",
                     @"Dynamiques\SetupDU\windows11.0-kb5048780-x64.cab",
                     @"Applications\Contoso.PosteDeTravail_2.5.0.0_x64.msixbundle",
                     @"Applications\Microsoft.VCLibs.x64.14.00.Desktop.appx",
                     @"Applications\Microsoft.UI.Xaml.2.8.appx",
                     @"Applications\Contoso.PosteDeTravail_License1.xml",
                 })
        {
            Write(root, file, [0]);
        }

        Write(root, @"Pilotes\Dell\Reseau\e1d.inf", Inf("Net", "Intel", "12/03/2024,12.19.2.62", "NTamd64.10.0...22000"));
        Write(root, @"Pilotes\Dell\Reseau\e1darm.inf", Inf("Net", "Intel", "12/03/2024,12.19.2.62", "NTarm64.10.0...22000"));
        Write(root, @"Pilotes\Dell\Stockage\iaStorVD.inf", Inf("SCSIAdapter", "Intel Corporation", "07/15/2024,19.5.7.1058", "NTamd64"));
        Write(root, @"Pilotes\Dell\Audio\hdxdell.inf", Inf("MEDIA", "Realtek Semiconductor Corp.", "04/09/2024,6.0.9661.1", "NTamd64.10.0"));
        Write(root, @"Pilotes\Imprimantes\contosoprn.inf", Inf("Printer", "Contoso", "02/01/2023,3.1.0.0", "NTamd64.6.0"));
        return root;
    }

    private static byte[] Inf(string setupClass, string provider, string version, string decoration)
    {
        var text = $"""
            [Version]
            Signature="$Windows NT$"
            Class={setupClass}
            Provider=%Provider%
            DriverVer={version}
            CatalogFile=pilote.cat

            [Manufacturer]
            %Provider%=Modeles,{decoration}

            [Modeles.{decoration}]
            %Appareil%=Installation,PCI\VEN_8086&DEV_15FB

            [Strings]
            Provider="{provider}"
            Appareil="Appareil de démonstration"
            """;
        return [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)];
    }

    private static void Write(string root, string relativePath, byte[] content)
    {
        var path = Path.Combine([root, .. relativePath.Split('\\')]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }
}
