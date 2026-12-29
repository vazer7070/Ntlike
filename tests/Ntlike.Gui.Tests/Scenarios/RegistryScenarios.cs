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
    public IReadOnlyList<Type> Pages => [typeof(TweaksViewModel), typeof(ServicesViewModel), typeof(RegistryViewModel), typeof(SettingsViewModel)];

    public IEnumerable<GuiScenario> Scenarios =>
    [
        new("registre", static (host, dism) =>
        {
            Load(host, dism, AddSettings);
            var tweaks = host.Get<TweaksViewModel>();
            tweaks.SelectedRow = tweaks.Find("remote.enable-rdp");

            var services = host.Get<ServicesViewModel>();
            services.SelectedRow = services.AllRows.Single(r => r.Name == "ContosoAgent");

            var registry = host.Get<RegistryViewModel>();
            registry.SelectedFile = registry.Files[1];
            registry.SelectedOperation = registry.Operations[2];
            registry.Browser.Address = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            registry.Browser.GoCommand.Execute(null);
        }),
        new("registre-erreurs", static (host, dism) =>
        {
            Load(host, dism, AddInvalidSettings);
            var tweaks = host.Get<TweaksViewModel>();
            tweaks.SelectedRow = tweaks.Find("interne.fond-ecran");

            var services = host.Get<ServicesViewModel>();
            services.SelectedRow = services.AllRows.Single(r => r.Name == "TermService");
            services.Filter = ServiceFilter.Modified;
            services.SelectedAddition = services.Additions[1];

            var registry = host.Get<RegistryViewModel>();
            registry.SelectedFile = registry.Files[2];
            registry.SelectedOperation = registry.Operations[4];
            registry.Browser.Address = @"HKLM\SOFTWARE\Absente";
            registry.Browser.GoCommand.Execute(null);
        }),
    ];

    private static void Load(TestHost host, FakeDismService dism, Action<Preset, string> addSettings)
    {
        // De vrais fichiers, car les pages les lisent par PhysicalPlanInputs. Dossier propre au processus, réécrit à chaque passage.
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"ntlike-registre-{Environment.ProcessId}")).FullName;
        var preset = CreatePreset(folder);
        addSettings(preset, folder);
        host.Session.LoadPreset(preset, Path.Combine(folder, "poste-atelier.ntlike.json"));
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

            // Chemin local : sous Windows, chercher un serveur qui n'existe pas prend plusieurs secondes.
            @"C:\Partages\ntlike\regles-absentes.reg",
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
            new RegistryOperation { Key = @"HKLM\HARDWARE\DESCRIPTION", Name = "F", Type = RegistryValueType.DWord, Data = "douze" },
            RegistryOperation.SetString(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", "DefaultPassword", "secret"),
        ]);

        return preset;
    }

    private static void AddSettings(Preset preset, string folder)
    {
        Write(folder, "associations.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <DefaultAssociations>
              <Association Identifier=".pdf" ProgId="ContosoReader" ApplicationName="Contoso Reader" />
              <Association Identifier="https" ProgId="MSEdgeHTM" ApplicationName="Microsoft Edge" />
            </DefaultAssociations>
            """);
        Write(folder, "LayoutModification.json", """{ "pinnedList": [] }""");
        Write(folder, "atelier.pow", "mode");
        File.WriteAllBytes(Path.Combine(folder, "logo.bmp"), BitmapHeader(120, 120));

        preset.Unattend.Enabled = true;
        preset.Unattend.ComputerNameMode = ComputerNameMode.Pattern;
        preset.Unattend.ComputerName = "PC-{SERIAL:8}";
        preset.Unattend.RegisteredOwner = "Atelier";
        preset.Unattend.RegisteredOrganization = "Contoso";
        preset.Additions.Power = new PowerOptions
        {
            Plan = PowerPlanKind.HighPerformance, PlanFile = @"{preset}\atelier.pow", DisplayTimeoutAc = 30, DisplayTimeoutDc = 5, SleepTimeoutAc = 0, SleepTimeoutDc = 90, Hibernate = false,
        };
        preset.Services.Remove.AddRange(["Fax", "XblAuth*", "!BITS"]);
        preset.Additions.Services.AddRange(
        [
            new ServiceAddition
            {
                Name = "ContosoSuivi", DisplayName = "Suivi Contoso", Description = "Inventaire du poste", CommandLine = @"""C:\Program Files\Contoso\suivi.exe"" --service",
                Account = ServiceAccount.LocalService, DependsOn = { "Tcpip", "Dnscache" },
            },
            new ServiceAddition { Name = "ContosoSauvegarde", CommandLine = @"C:\Contoso\sauvegarde.exe", StartMode = ServiceStartMode.Manual, Enabled = false },
        ]);
        preset.Settings = new SystemSettingsOptions
        {
            Edition = "Enterprise",
            ProductKey = "NPPR9-FWDCX-D2C8J-H872K-2YT43",
            AllIntl = "fr-FR",
            UserLocale = "fr-CH",
            InputLocale = "040c:0000040c;0409:0000040c",
            TimeZone = "Romance Standard Time",
            DefaultAppAssociations = @"{preset}\associations.xml",
            StartLayout = @"{preset}\LayoutModification.json",
            Oem = new OemInformation
            {
                Manufacturer = "Contoso",
                Model = "Poste atelier",
                SupportPhone = "01 23 45 67 89",
                SupportHours = "Du lundi au vendredi, de 8 h à 18 h",
                SupportUrl = "https://support.contoso.example",
                LogoPath = @"{preset}\logo.bmp",
            },
        };
    }

    private static void AddInvalidSettings(Preset preset, string folder)
    {
        Write(folder, "associations.txt", "pdf = Contoso Reader");
        Write(folder, "fond-ecran.jpg", "image");
        preset.Unattend.ComputerNameMode = ComputerNameMode.Fixed;
        preset.Unattend.ComputerName = "poste atelier";
        preset.Additions.Power = new PowerOptions { PlanFile = @"{preset}\absent.pow" };
        preset.Additions.Services.AddRange([new ServiceAddition { Name = "Contoso", CommandLine = @"C:\Contoso\agent.exe" }, new ServiceAddition()]);
        preset.Settings = new SystemSettingsOptions
        {
            Edition = "ServerStandard",
            ProductKey = "ABCDE-12345",
            AllIntl = "français",
            UILanguage = "de-DE",
            SystemLocale = "fr-ZZ",
            InputLocale = "azerty",
            TimeZone = "Europe/Paris",
            DefaultAppAssociations = @"{preset}\associations.txt",
            StartLayout = @"D:\Modeles\LayoutModification.xml",
            Oem = new OemInformation { Manufacturer = "Contoso", SupportUrl = "support.contoso.example", LogoPath = @"{preset}\fond-ecran.jpg" },
        };
    }

    private static string WriteReg(string folder, string name, string content) =>
        Write(folder, name, content.ReplaceLineEndings("\r\n") + "\r\n", Encoding.Unicode);

    private static string Write(string folder, string name, string content, Encoding? encoding = null)
    {
        var path = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, encoding ?? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    /// <summary>En-tête d'une image BMP 24 bits, suffisant pour vérifier ses dimensions.</summary>
    private static byte[] BitmapHeader(int width, int height)
    {
        var bytes = new byte[54];
        bytes[0] = (byte)'B';
        bytes[1] = (byte)'M';
        BitConverter.TryWriteBytes(bytes.AsSpan(14), 40);
        BitConverter.TryWriteBytes(bytes.AsSpan(18), width);
        BitConverter.TryWriteBytes(bytes.AsSpan(22), height);
        return bytes;
    }
}
