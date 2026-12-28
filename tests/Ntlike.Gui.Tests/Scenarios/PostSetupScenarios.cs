using System.IO;
using System.Text;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Pages « Logiciels », « Post-installation » et « Commandes » remplies, avec de vrais fichiers.</summary>
internal sealed class PostSetupScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(SoftwareViewModel), typeof(PostSetupViewModel), typeof(CommandsViewModel)];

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
        new("postinstallation-options", static (host, dism) =>
        {
            host.Session.LoadPreset(CreateDetailedPreset(), @"C:\Presets\postes-atelier.ntlike.json");
            SampleImage.Mount(host, dism);
        }),
    ];

    /// <summary>Un premier élément dont toutes les options sont remplies, dans chaque liste.</summary>
    private static Preset CreateDetailedPreset()
    {
        var conditions = new DeploymentConditions
        {
            Architectures = [ImageArchitecture.Amd64],
            ComputerKinds = [ComputerKind.Laptop, ComputerKind.Desktop],
            Manufacturers = ["Dell*", "HP*"],
            Models = ["Latitude 5*", "EliteBook 8*"],
            ComputerNames = ["COMPTA-*"],
            MinimumBuild = 22000,
        };
        var preset = new Preset { Name = "Postes d'atelier" };
        preset.PostSetup.Launch = PostSetupLaunch.BeforeOobe;
        preset.PostSetup.Report.Enabled = true;
        preset.PostSetup.Report.Folder = @"\\serveur\rapports";
        preset.PostSetup.Report.IgnoredDevices.Add("*Bluetooth*");
        preset.Deployment.Fog.Enabled = true;
        preset.PostSetup.Software.AddRange(
        [
            new()
            {
                Name = "Client VPN",
                Kind = SoftwareKind.Msi,
                Source = "https://telechargement.contoso.fr/vpn/client-vpn.msi",
                Arguments = "SERVEUR=vpn.contoso.fr CLE={secret}",
                Sha256 = new string('A', 64),
                Embed = true,
                SecretArguments = SecretValue.FromProtected("dpapi-user", "AAAA"),
                WorkingDirectory = "%ProgramFiles%\\Contoso",
                RestartAfter = RestartBehavior.Always,
                Conditions = conditions,
                Detection = new() { Kind = DetectionKind.Registry, RegistryKey = @"HKLM\SOFTWARE\Contoso\VPN", ValueName = "Version", MinimumVersion = "3.2", RegistryView = RegistryBitness.Bits32 },
            },
            new() { Name = "Réglages de l'atelier", Kind = SoftwareKind.Registry, Source = @"{preset}\Logiciels\atelier.reg" },
            new() { Name = "Pare-feu", Kind = SoftwareKind.Exe, Source = @"D:\Logiciels\parefeu.exe", Arguments = "/S", Detection = new() { Kind = DetectionKind.Script, Script = "Test-Path \"$env:ProgramFiles\\Pare-feu\"" } },
        ]);
        preset.PostSetup.Scripts.Add(new()
        {
            Name = "Stratégies",
            Kind = ScriptKind.Registry,
            Content = "Windows Registry Editor Version 5.00\r\n\r\n[HKEY_LOCAL_MACHINE\\SOFTWARE\\Policies\\Contoso]\r\n\"Site\"=\"Atelier\"\r\n",
            Conditions = conditions,
            SecretArguments = SecretValue.PromptAtBuild("Clé"),
        });
        preset.Commands.Add(new() { Name = "Exporter les fonctionnalités", Kind = BuildCommandKind.Cmd, Content = "dism /Image:%NTLIKE_MOUNT% /Get-Features > %NTLIKE_OUTPUT%\\features.txt", SuccessExitCodes = [0, 1] });
        return preset;
    }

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
