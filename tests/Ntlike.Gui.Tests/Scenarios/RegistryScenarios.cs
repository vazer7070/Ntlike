using System.IO;
using System.Text;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Pages « Réglages », « Services », « Registre » et « Paramètres système » remplies, avec des erreurs à signaler.</summary>
internal sealed class RegistryScenarios : IGuiScenarioSource
{
    public IEnumerable<GuiScenario> Scenarios =>
    [
        new("registre", static (host, dism) =>
        {
            Load(host, dism);
            var tweaks = host.Get<TweaksViewModel>();
            tweaks.Checklist.SelectedItem = tweaks.Checklist.Find("remote.enable-rdp");

            var services = host.Get<ServicesViewModel>();
            services.SelectedRow = services.AllRows.Single(r => r.ServiceName == "ContosoAgent");

            var registry = host.Get<RegistryViewModel>();
            registry.SelectedFile = registry.Files[1];
            registry.SelectedOperation = registry.Operations[2];
        }),
        new("registre-erreurs", static (host, dism) =>
        {
            Load(host, dism);
            var tweaks = host.Get<TweaksViewModel>();
            tweaks.Checklist.SelectedItem = tweaks.Checklist.Find("interne.fond-ecran");

            var services = host.Get<ServicesViewModel>();
            services.SelectedRow = services.AllRows.Single(r => r.ServiceName == "TermService");
            services.ToggleAddCommand.Execute(null);
            services.NewServiceName = @"HKLM\Themes";

            var registry = host.Get<RegistryViewModel>();
            registry.SelectedFile = registry.Files[2];
            registry.SelectedOperation = registry.Operations[4];
        }),
    ];

    private static void Load(TestHost host, FakeDismService dism)
    {
        // De vrais fichiers : la page lit les .reg par PhysicalPlanInputs. Dossier fixe, réécrit à chaque passage.
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "ntlike-registre")).FullName;
        host.Session.LoadPreset(CreatePreset(folder), Path.Combine(folder, "poste-atelier.ntlike.json"));
        SampleImage.Mount(host, dism);
    }

    private static Preset CreatePreset(string folder)
    {
        var preset = new Preset { Name = "Poste atelier" };
        preset.Registry.Tweaks.AddRange(["privacy.disable-telemetry", "remote.enable-rdp", "interne.fond-ecran"]);
        preset.Services.Changes.AddRange(
        [
            new ServiceChange { Name = "DiagTrack", StartMode = ServiceStartMode.Disabled },
            new ServiceChange { Name = "TermService", StartMode = ServiceStartMode.Disabled },
            new ServiceChange { Name = "ContosoAgent", StartMode = ServiceStartMode.AutomaticDelayed },
        ]);

        preset.Registry.RegFiles.AddRange(
        [
            WriteReg(folder, "strategies-navigateur.reg", """
                Windows Registry Editor Version 5.00

                [HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Edge]
                "HomepageLocation"="https://intranet.contoso.example"
                "HideFirstRunExperience"=dword:00000001
                "RestoreOnStartup"=dword:00000004

                [HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced]
                "HideFileExt"=dword:00000000

                [HKEY_CURRENT_USER\Software\Classes\.log]
                @="txtfile"
                """),
            WriteReg(folder, "profil-exporte.reg", """
                Windows Registry Editor Version 5.00

                [HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\LanmanServer\Parameters]
                "AutoShareWks"=dword:00000000

                [HKEY_USERS\S-1-5-21-1004336348-1177238915-682003330-1001\Software\Contoso]
                "Site"="Lyon"

                [-HKEY_LOCAL_MACHINE\SOFTWARE\Contoso\Ancien]
                """),
            WriteReg(folder, "a-corriger.reg", """
                Windows Registry Editor Version 5.00

                [HKEY_LOCAL_MACHINE\SOFTWARE\Contoso
                "Site"=dword:zz
                "Serveur=srv01
                """),
            @"\\srv-deploiement\ntlike\regles-absentes.reg",
        ]);

        preset.Registry.Operations.AddRange(
        [
            RegistryOperation.SetDword(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoRebootWithLoggedOnUsers", 1),
            RegistryOperation.SetString(@"HKLM\SOFTWARE\Contoso\Inventaire", "Dossier", @"%ProgramData%\Contoso", RegistryValueType.ExpandString),
            new RegistryOperation
            {
                Key = @"HKLM\SYSTEM\CurrentControlSet\Services\LanmanServer\Parameters",
                Name = "NullSessionShares",
                Type = RegistryValueType.MultiString,
                Data = "atelier\npilotes\nlogiciels",
                Comment = "Partages ouverts aux postes de l'atelier",
                OnlyIfKeyExists = true,
            },
            RegistryOperation.DeleteKey(@"HKCU\Software\Microsoft\Windows\CurrentVersion\RunOnce"),
            new RegistryOperation { Key = @"HKLM\SAM\Domains", Name = "F", Type = RegistryValueType.DWord, Data = "douze" },
        ]);

        return preset;
    }

    private static string WriteReg(string folder, string name, string content)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, content.ReplaceLineEndings("\r\n") + "\r\n", Encoding.Unicode);
        return path;
    }
}
