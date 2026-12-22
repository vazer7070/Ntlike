using System.IO;
using System.Text;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Pages « Logiciels », « Post-installation » et « Commandes » remplies, avec de vrais fichiers.</summary>
internal sealed class PostSetupScenarios : IGuiScenarioSource
{
    public IEnumerable<GuiScenario> Scenarios =>
    [
        new("postinstallation", static (host, dism) =>
        {
            host.Session.LoadPreset(CreatePreset(), Path.Combine(CreateFiles(), "postes-atelier.ntlike.json"));
            SampleImage.Mount(host, dism);
            var commands = host.Main.Pages.OfType<CommandsViewModel>().Single();
            commands.Output.Add("Espace libre : 212,4 Go");
            commands.Output.Add("Copie de 3 fichiers dans C:\\NTLike\\Mount\\Install\\Outils");
            commands.TestResult = "Réussi.";
        }),
        new("postinstallation-secret", static (host, _) =>
        {
            var preset = new Preset();
            preset.PostSetup.Software.Add(new SoftwareItem { Name = "Agent", Kind = SoftwareKind.Winget, PackageId = "Contoso.Agent", Source = "agent.msi", Phase = PostSetupPhase.EveryUserFirstLogon });
            preset.PostSetup.Scripts.Add(new ScriptItem { Name = "Clé de licence", Content = "slmgr /ipk XXXXX", ContainsSecret = true, Kind = ScriptKind.Cmd });
            preset.Commands.Add(new BuildCommandItem { Name = "Pilotes", Stage = BuildStage.WinPEMounted, Kind = BuildCommandKind.Dism, Content = "/Add-Driver /Driver:{workspace}\\Pilotes /Recurse" });
            host.Session.LoadPreset(preset, null);
        }),
    ];

    private static string CreateFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "NTLike-Gui-Postinstallation");
        var software = Directory.CreateDirectory(Path.Combine(root, "Logiciels")).FullName;
        Directory.CreateDirectory(Path.Combine(root, "Scripts"));
        File.WriteAllBytes(Path.Combine(software, "erp-setup.exe"), [.. "MZ"u8, .. new byte[64], .. "Inno Setup Setup Data"u8]);
        File.WriteAllText(Path.Combine(software, "imprimantes.cmd"), "@echo off\r\n", Encoding.ASCII);
        File.WriteAllText(Path.Combine(root, "Scripts", "raccourcis.ps1"), "# Raccourcis\r\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return root;
    }

    private static Preset CreatePreset()
    {
        var preset = new Preset { Name = "Postes d'atelier" };
        preset.PostSetup.Software.AddRange(
        [
            new() { Name = "ERP Contoso", Source = "{preset}\\Logiciels\\erp-setup.exe" },
            new() { Name = "7-Zip", Kind = SoftwareKind.Winget, PackageId = "7zip.7zip", CatalogId = "7-zip" },
            new() { Name = "Notepad++", Kind = SoftwareKind.Chocolatey, PackageId = "notepadplusplus", Enabled = false },
            new() { Name = "Client VPN avec un nom vraiment très long pour la liste", Kind = SoftwareKind.Msi, Source = "{preset}\\Logiciels\\vpn.msi", Arguments = "SERVEUR=vpn.contoso.fr" },
            new() { Name = "Imprimantes", Kind = SoftwareKind.Command, Source = "{preset}\\Logiciels\\imprimantes.cmd", Phase = PostSetupPhase.FirstLogon },
        ]);
        preset.PostSetup.Scripts.AddRange(
        [
            new() { Name = "Fond d'écran", Content = "$cle = 'HKLM:\\SOFTWARE\\Contoso'\r\nNew-Item -Path $cle -Force | Out-Null\r\nSet-ItemProperty -Path $cle -Name Site -Value 'Atelier'\r\n" },
            new() { Name = "Partages réseau", Kind = ScriptKind.Cmd, Content = "net use S: \\\\serveur\\commun /persistent:yes\r\n", Phase = PostSetupPhase.EveryUserFirstLogon },
            new() { Name = "Raccourcis", Path = "{preset}\\Scripts\\raccourcis.ps1", Phase = PostSetupPhase.FirstLogon },
        ]);
        preset.Commands.AddRange(
        [
            new() { Name = "Copier les outils", Stage = BuildStage.BeforeUnmount, Content = "Copy-Item 'D:\\Outils' \"$env:NTLIKE_MOUNT\\Outils\" -Recurse\r\n" },
            new() { Name = "Vérifier l'espace libre", Stage = BuildStage.BeforeBuild, Kind = BuildCommandKind.Cmd, Content = "dir %NTLIKE_WORKSPACE%\r\n" },
            new() { Name = "Pilote de stockage", Stage = BuildStage.WinPEMounted, Kind = BuildCommandKind.Dism, Content = "/Add-Driver /Driver:D:\\Pilotes\\vmd /Recurse" },
            new() { Name = "Publier l'ISO", Stage = BuildStage.AfterBuild, Path = "{preset}\\Scripts\\publier.ps1", Arguments = "-Destination \\\\serveur\\iso", ContinueOnError = true },
        ]);
        return preset;
    }
}
