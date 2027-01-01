using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Pages « Bureau », « Réseau et sécurité » et « Support » remplies, avec de vrais fichiers à examiner.</summary>
internal sealed class DesktopScenarios : IGuiScenarioSource
{
    /// <summary>Certificats publics « Contoso Root CA » (2024-2044) et « Contoso Issuing CA 1 » (expiré) : Wine ne sait pas en créer.</summary>
    private const string RootCertificate = "MIIBVTCB+6ADAgECAgERMAoGCCqGSM49BAMCMBoxGDAWBgNVBAMMD0NvbnRvc28gUm9vdCBDQTAeFw0yNDAxMTUwMDAwMDBaFw00NDAxMTUwMDAwMDBaMBoxGDAWBgNVBAMMD0NvbnRvc28gUm9vdC"
        + "BDQTBZMBMGByqGSM49AgEGCCqGSM49AwEHA0IABHraLfjEIT/z6GAjDEMCXh1Ximn9bDHWOT1FC8s90qptl1TQO55THd6wwdgyvew8DdWnCZFe8y+oo1efHqq8JoujMjAwMA8GA1UdEwEB/wQFMAMB"
        + "Af8wHQYDVR0OBBYEFDHw9j/E871oKIiBBOWMGli1BypXMAoGCCqGSM49BAMCA0kAMEYCIQCli8ScTYcS1E9iAWmvYLYLa9taR4TrVhQjAlNPbAH4AAIhAPAK/Mx9BELzawtmuQBMWee3gQsDnFk7Rc"
        + "hRaRGUjv1F";

    private const string ExpiredCertificate = "MIIBfDCCASGgAwIBAgIBdzAKBggqhkjOPQQDAjAaMRgwFgYDVQQDDA9Db250b3NvIFJvb3QgQ0EwHhcNMTUwMTE1MDAwMDAwWhcNMjAwMTE1MDAwMDAwWjAfMR0wGwYDVQQDDBRDb250b3NvIElzc3"
        + "VpbmcgQ0EgMTBZMBMGByqGSM49AgEGCCqGSM49AwEHA0IABAz5Kx9yilWGGx+7hvV6V4D1Hw623mpAIhlWsrthTIiEwjEqNO3Xht9ZJ5CcmuqKdee0WColMu+ITqSimTzjmkajUzBRMA8GA1UdEwEB"
        + "/wQFMAMBAf8wHQYDVR0OBBYEFKYmP79t+WcyiAFFr2v352RaTmGKMB8GA1UdIwQYMBaAFDHw9j/E871oKIiBBOWMGli1BypXMAoGCCqGSM49BAMCA0kAMEYCIQD5ZfFh4Fy0SNcIn4b90PkhWVRs61"
        + "3vQsA2KcwXSNuv5wIhANBpLvHLowueNDiERbS7qdR/bXy1SPmoL2G1jkmHf+Jh";

    public IReadOnlyList<Type> Pages => [typeof(DesktopViewModel), typeof(NetworkViewModel), typeof(MediaViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("bureau", static (host, dism) =>
        {
            host.Session.LoadPreset(CreatePreset(), WriteFiles());
            SampleImage.Mount(host, dism);
            var media = host.Get<MediaViewModel>();
            _ = media.OnActivatedAsync();
            foreach (var path in new[] { "boot", "sources", @"sources\fr-fr" })
            {
                media.Explorer.Rows.First(r => r.Path == path).IsExpanded = true;
            }
        }),
        new("bureau-selection", static (host, dism) =>
        {
            host.Session.LoadPreset(CreatePreset(), WriteFiles());
            SampleImage.Mount(host, dism);
            host.Session.Preset.Media.EditionConfig = null;
            var desktop = host.Get<DesktopViewModel>();
            var network = host.Get<NetworkViewModel>();
            var media = host.Get<MediaViewModel>();
            _ = media.OnActivatedAsync();
            media.Explorer.Rows.First(r => r.Path == "sources").IsExpanded = true;
            foreach (var (list, index) in new[]
            {
                (desktop.Shortcuts, 3), (desktop.Fonts, 2), (network.Adapters, 2), (network.Drives, 1), (network.Certificates, 1), (network.Wifi, 1), (network.Firewall, 3), (network.Hosts, 2),
                (network.Variables, 2), (network.Printers, 1), (network.Policies, 1), (media.Files, 2),
            })
            {
                list.Selected = list.Rows[index];
            }
        }),
        new("bureau-secrets", static (host, _) =>
        {
            host.Session.LoadPreset(CreatePreset(), WriteFiles());
            var network = host.Get<NetworkViewModel>();
            network.Certificates.Selected = network.Certificates.Rows[2];
            network.Wifi.Selected = network.Wifi.Rows[2];
        }),
        new("bureau-sans-image", static (host, _) =>
        {
            host.Session.LoadPreset(CreatePreset(), @"C:\Presets\absent\bureau.ntlike.json");
            host.Session.SourcePath = @"D:\Images\install.wim";
        }),
    ];

    /// <summary>Écrit les fichiers du preset dans le dossier temporaire et renvoie le chemin du preset.</summary>
    private static string WriteFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ntlike-gui-bureau-{Environment.ProcessId}");
        var policy = DesktopSamples.Policy(
            (@"Software\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoUpdate", 4, 1),
            (@"Software\Policies\Microsoft\Windows\WindowsUpdate", "WUServer", 1, "http://wsus.contoso.com:8530"),
            (@"Software\Policies\Microsoft\Windows\System", "EnableSmartScreen", 4, 0));
        foreach (var (name, content) in new (string, byte[])[]
        {
            ("racine.cer", Convert.FromBase64String(RootCertificate)),
            ("ancien.cer", Convert.FromBase64String(ExpiredCertificate)),
            ("poste.pfx", "illisible"u8.ToArray()),
            ("invites.xml", System.Text.Encoding.UTF8.GetBytes(DesktopSamples.WifiProfile)),
            ("laser.inf", System.Text.Encoding.UTF8.GetBytes(DesktopSamples.PrinterInf)),
            ("Registry.pol", policy),
            ("fond.bmp", DesktopSamples.Picture(960, 540)),
            ("compte.bmp", DesktopSamples.Picture(448, 448, 180, 60, 40)),
            (@"polices\contoso.ttf", DesktopSamples.Font("Contoso Sans")),
            (@"polices\contoso-gras.ttf", DesktopSamples.Font("Contoso Sans Bold")),
            ("titre.ttf", DesktopSamples.Font("Contoso Titre")),
            (@"outils\diagnostic.cmd", "@echo off"u8.ToArray()),
        })
        {
            var path = Path.Combine(root, name.Replace('\\', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, content);
        }

        return Path.Combine(root, "bureau.ntlike.json");
    }

    private static Preset CreatePreset() => new()
    {
        Name = "Bureau",
        Settings =
        {
            Appearance = { Wallpaper = @"{preset}\fond.bmp", LockScreen = @"{preset}\verrouillage.gif", UserPicture = @"{preset}\compte.bmp", Enforce = true },
            Files = { new FileCopy { Source = @"{preset}\portail.ico", Destination = @"ProgramData\NTLike\Icones\portail.ico" } },
        },
        Additions =
        {
            Shortcuts =
            {
                new ShortcutAddition { Name = "Portail Contoso", Target = "https://portail.contoso.com", Icon = @"C:\ProgramData\NTLike\Icones\portail.ico" },
                new ShortcutAddition { Name = "Inventaire", Target = @"C:\Program Files\Contoso\Inventaire\inventaire.exe", Arguments = "/silencieux", WorkingDirectory = @"C:\Program Files\Contoso", Location = ShortcutLocation.Startup },
                new ShortcutAddition { Name = "Aide", Target = @"\\serveur\partage\aide.pdf", Location = ShortcutLocation.StartMenu, Enabled = false },
                new ShortcutAddition(),
            },
            Fonts = { @"{preset}\polices", @"{preset}\titre.ttf", @"{preset}\absente.otf" },
            Certificates =
            {
                new CertificateAddition { Path = @"{preset}\racine.cer" },
                new CertificateAddition { Path = @"{preset}\ancien.cer", Store = CertificateStoreKind.IntermediateAuthority },
                new CertificateAddition { Path = @"{preset}\poste.pfx", Store = CertificateStoreKind.Personal, Password = SecretValue.FromPlain("secret") },
                new CertificateAddition { Path = @"{preset}\absent.cer" },
            },
            WifiProfiles =
            {
                new WifiProfileAddition { Ssid = "Contoso", Security = WifiSecurity.Wpa3Personal, Key = SecretValue.PromptAtBuild(), Hidden = true },
                new WifiProfileAddition { ProfileFile = @"{preset}\invites.xml" },
                new WifiProfileAddition(),
            },
            FirewallRules =
            {
                new FirewallRuleAddition { Name = "Bureau à distance", LocalPorts = "3389", RemoteAddresses = "192.168.0.0/16", Profiles = FirewallProfiles.Domain },
                new FirewallRuleAddition { Name = "Ping (IPv4)", Protocol = FirewallProtocol.IcmpV4 },
                new FirewallRuleAddition { Name = "Bloquer la télémétrie", Direction = FirewallDirection.Outbound, Action = FirewallAction.Block, Protocol = FirewallProtocol.Any, Service = "DiagTrack" },
                new FirewallRuleAddition { Name = "Port invalide", LocalPorts = "99999" },
            },
            NetworkAdapters =
            {
                new NetworkAdapterAddition
                {
                    Match = "00-15-5D-01-02-03", Computers = { "CAISSE-*" }, Dhcp = false, Addresses = { "192.168.1.10/24", "fd00::10/64" }, Gateways = { "192.168.1.1" },
                    DnsServers = { "192.168.1.2", "192.168.1.3" }, DnsSuffix = "contoso.com", NewName = "Caisse", Metric = 10, Vlan = 20, Category = NetworkCategoryKind.Private, DisableIpv6 = true, DisableNetBios = true,
                },
                new NetworkAdapterAddition { Match = "Intel*", WakeOnLan = true },
                new NetworkAdapterAddition { Addresses = { "192.168.1.300/24" }, Gateways = { "passerelle" } },
            },
            Proxy = { Server = "proxy.contoso.com:3128", AutoConfigUrl = "http://proxy.contoso.com/proxy.pac", Exceptions = { "*.contoso.com", "10.*", "<local>" } },
            NetworkDrives =
            {
                new NetworkDriveAddition { Letter = "S", Path = @"\\serveur\partage", Label = "Commun" },
                new NetworkDriveAddition { Letter = "T", Path = @"\\nas\archives", Account = @"nas\lecture", Password = SecretValue.FromPlain("secret"), Mode = NetworkDriveMode.Once },
                new NetworkDriveAddition { Letter = "S", Path = @"serveur\partage" },
            },
            Hosts =
            {
                new HostsEntry { Address = "10.0.0.5", Names = { "intranet", "intranet.contoso.com" } },
                new HostsEntry { Address = "fd00::5", Names = { "sauvegarde.contoso.com" } },
                new HostsEntry { Address = "10.0.0.999", Names = { "erreur" } },
            },
            EnvironmentVariables =
            {
                new EnvironmentVariableAddition { Name = "CONTOSO_SITE", Value = "Lyon" },
                new EnvironmentVariableAddition { Name = "Path", Value = @"%ProgramFiles%\Contoso\bin", Mode = EnvironmentVariableMode.Append },
                new EnvironmentVariableAddition { Name = "ANCIENNE", Mode = EnvironmentVariableMode.Remove },
            },
            Printers =
            {
                new PrinterAddition { Name = "Accueil", Host = "10.0.0.20", DriverInf = @"{preset}\laser.inf", DriverName = "Contoso Laser 4000 PCL6" },
                new PrinterAddition { Name = @"\\serveur\comptabilite" },
                new PrinterAddition { Name = "Atelier", Host = "10.0.0.21" },
            },
            Policies =
            {
                new GroupPolicyAddition { Path = @"{preset}\Registry.pol" },
                new GroupPolicyAddition { Path = @"\\contoso.com\sauvegardes\{6A1D2F5E-3C14-4F0B-9C3B-2B7A6E3C9D11}" },
            },
        },
        Media =
        {
            Files =
            {
                new MediaFile { Source = @"{preset}\outils", Destination = @"sources\$OEM$\$1\Outils" },
                new MediaFile { Source = @"{preset}\outils\diagnostic.cmd", Destination = @"boot\bootfix.bin" },
                new MediaFile { Destination = "autounattend.xml" },
            },
            RemovePaths = { "autorun.inf", @"sources\fr-fr\*.mui", @"boot\etfsboot.com", "*.absent" },
            EditionConfig = new EditionConfigOptions { EditionId = "Professional", Channel = LicenseChannel.Volume, VolumeLicense = true },
            SetupProductKey = "W269N-WFGWX-YVC9B-4J6C9-T83GX",
        },
    };
}
