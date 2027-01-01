using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles des ajouts, des commandes, du support, des fragments, des fichiers et des ruches protégées.</summary>
internal sealed class AddingRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["ADD-101 extension"] = Add("NTL-ADD-101", Error, "certificates[0].path", a => a.Certificates.Add(new() { Path = @"D:\a.txt" })),
        ["ADD-102 sans clé privée"] = Add("NTL-ADD-102", Warning, "certificates[0].store", a => a.Certificates.Add(new() { Path = @"{preset}\a.cer", Store = CertificateStoreKind.Personal })),
        ["ADD-110 sans nom"] = Add("NTL-ADD-110", Error, "wifiProfiles[0].ssid", a => a.WifiProfiles.Add(new() { Key = SecretValue.FromPlain("12345678") })),
        ["ADD-110 nom trop long"] = Add("NTL-ADD-110", Error, "wifiProfiles[0].ssid", a => a.WifiProfiles.Add(new() { Ssid = new string('é', 17), Key = SecretValue.FromPlain("12345678") })),
        ["ADD-111 sans clé"] = Add("NTL-ADD-111", Error, "wifiProfiles[0].key", a => a.WifiProfiles.Add(new() { Ssid = "A" })),
        ["ADD-112 clé inutile"] = Add("NTL-ADD-112", Warning, "wifiProfiles[0].key", a => a.WifiProfiles.Add(new() { Ssid = "A", Security = WifiSecurity.Open, Key = SecretValue.FromPlain("12345678") })),
        ["ADD-120 adresse"] = Add("NTL-ADD-120", Error, "hosts[0].address", a => a.Hosts.Add(new() { Address = "10.0", Names = { "a" } })),
        ["ADD-121 sans nom"] = Add("NTL-ADD-121", Error, "hosts[0].names", a => a.Hosts.Add(new() { Address = "10.0.0.1" })),
        ["ADD-121 nom avec espace"] = Add("NTL-ADD-121", Error, "hosts[0].names", a => a.Hosts.Add(new() { Address = "10.0.0.1", Names = { "a b" } })),
        ["ADD-130 sans nom"] = Add("NTL-ADD-130", Error, "firewallRules[0].name", a => a.FirewallRules.Add(new())),
        ["ADD-130 barre verticale"] = Add("NTL-ADD-130", Error, "firewallRules[0].program", a => a.FirewallRules.Add(new() { Name = "A", Program = @"C:\a|b.exe" })),
        ["ADD-131 port"] = Add("NTL-ADD-131", Error, "firewallRules[0].localPorts", a => a.FirewallRules.Add(new() { Name = "A", LocalPorts = "80,99999" })),
        ["ADD-132 protocole"] = Add("NTL-ADD-132", Error, "firewallRules[0].remotePorts", a => a.FirewallRules.Add(new() { Name = "A", Protocol = FirewallProtocol.Any, RemotePorts = "80" })),
        ["ADD-133 adresse"] = Add("NTL-ADD-133", Error, "firewallRules[0].remoteAddresses", a => a.FirewallRules.Add(new() { Name = "A", RemoteAddresses = "10.0.0.0/40" })),
        ["ADD-134 profil"] = Add("NTL-ADD-134", Error, "firewallRules[0].profiles", a => a.FirewallRules.Add(new() { Name = "A", Profiles = FirewallProfiles.None })),
        ["ADD-140 nom"] = Add("NTL-ADD-140", Error, "environmentVariables[0].name", a => a.EnvironmentVariables.Add(new() { Name = "A=B" })),
        ["ADD-141 ajout vide"] = Add("NTL-ADD-141", Error, "environmentVariables[0].value", a => a.EnvironmentVariables.Add(new() { Name = "Path", Mode = EnvironmentVariableMode.Append })),
        ["ADD-142 Path remplacé"] = Add("NTL-ADD-142", Warning, "environmentVariables[0].mode", a => a.EnvironmentVariables.Add(new() { Name = "PATH", Value = @"C:\Outils" })),
        ["ADD-150 nom"] = Add("NTL-ADD-150", Error, "services[0].name", a => a.Services.Add(new() { Name = @"A\B", CommandLine = "a.exe" })),
        ["ADD-150 dépendance"] = Add("NTL-ADD-150", Error, "services[0].dependsOn[0]", a => a.Services.Add(new() { Name = "A", CommandLine = "a.exe", DependsOn = { "" } })),
        ["ADD-151 commande"] = Add("NTL-ADD-151", Error, "services[0].commandLine", a => a.Services.Add(new() { Name = "A" })),
        ["ADD-152 guillemets"] = Add("NTL-ADD-152", Warning, "services[0].commandLine", a => a.Services.Add(new() { Name = "A", CommandLine = @"C:\Program Files\A\a.exe --x" })),
        ["ADD-153 démarrage"] = Add("NTL-ADD-153", Warning, "services[0].startMode", a => a.Services.Add(new() { Name = "A", CommandLine = "a.exe", StartMode = ServiceStartMode.Boot })),
        ["ADD-160 nom"] = Add("NTL-ADD-160", Error, "tasks[0].name", a => a.Tasks.Add(new() { Name = "A:B", Program = "a.exe" })),
        ["ADD-161 programme"] = Add("NTL-ADD-161", Error, "tasks[0].program", a => a.Tasks.Add(new() { Name = "A" })),
        ["ADD-162 heure"] = Add("NTL-ADD-162", Error, "tasks[0].time", a => a.Tasks.Add(new() { Name = "A", Program = "a.exe", Trigger = TaskTriggerKind.Daily, Time = "25:00" })),
        ["ADD-170 nom"] = Add("NTL-ADD-170", Error, "shortcuts[0].name", a => a.Shortcuts.Add(new() { Name = @"..\A", Target = "a.exe" })),
        ["ADD-171 cible"] = Add("NTL-ADD-171", Error, "shortcuts[0].target", a => a.Shortcuts.Add(new() { Name = "A" })),
        ["ADD-172 adresse web"] = Add("NTL-ADD-172", Warning, "shortcuts[0].arguments", a => a.Shortcuts.Add(new() { Name = "A", Target = "https://contoso.com", Arguments = "x" })),
        ["ADD-180 vide"] = Add("NTL-ADD-180", Error, "fonts[0]", a => a.Fonts.Add(" ")),
        ["ADD-190 nom"] = Add("NTL-ADD-190", Error, "printers[0].name", a => a.Printers.Add(new() { Name = "A,B", Host = "h", DriverName = "d" })),
        ["ADD-191 adresse"] = Add("NTL-ADD-191", Error, "printers[0].host", a => a.Printers.Add(new() { Name = "A", DriverName = "d" })),
        ["ADD-191 pilote"] = Add("NTL-ADD-191", Error, "printers[0].driverName", a => a.Printers.Add(new() { Name = "A", Host = "h" })),
        ["ADD-200 vide"] = Add("NTL-ADD-200", Error, "policies[0].path", a => a.Policies.Add(new())),
        ["ADD-210 durée"] = Add("NTL-ADD-210", Error, "power.sleepTimeoutAc", a => a.Power.SleepTimeoutAc = -1),
        ["ADD-220 image"] = new("NTL-ADD-220", Error, p => p.Settings.Appearance.Wallpaper = @"D:\fond.webp", "settings.appearance.wallpaper"),
        ["ADD-230 adresse MAC"] = Add("NTL-ADD-230", Error, "networkAdapters[0].match", a => a.NetworkAdapters.Add(new() { Match = "00:11:22:33:44" })),
        ["ADD-231 sans préfixe"] = Add("NTL-ADD-231", Error, "networkAdapters[0].addresses", a => a.NetworkAdapters.Add(new() { Match = "001122334455", Addresses = { "10.0.0.1" } })),
        ["ADD-232 passerelle"] = Add("NTL-ADD-232", Error, "networkAdapters[0].gateways", a => a.NetworkAdapters.Add(new() { Gateways = { "routeur" } })),
        ["ADD-232 serveur DNS"] = Add("NTL-ADD-232", Error, "networkAdapters[0].dnsServers", a => a.NetworkAdapters.Add(new() { DnsServers = { "10.0.0" } })),
        ["ADD-233 suffixe"] = Add("NTL-ADD-233", Error, "networkAdapters[0].dnsSuffix", a => a.NetworkAdapters.Add(new() { DnsSuffix = "contoso com" })),
        ["ADD-233 nouveau nom"] = Add("NTL-ADD-233", Error, "networkAdapters[0].newName", a => a.NetworkAdapters.Add(new() { NewName = "a/b" })),
        ["ADD-233 poste vide"] = Add("NTL-ADD-233", Error, "networkAdapters[0].computers", a => a.NetworkAdapters.Add(new() { Computers = { " " } })),
        ["ADD-234 métrique"] = Add("NTL-ADD-234", Error, "networkAdapters[0].metric", a => a.NetworkAdapters.Add(new() { Metric = 0 })),
        ["ADD-234 VLAN"] = Add("NTL-ADD-234", Error, "networkAdapters[0].vlan", a => a.NetworkAdapters.Add(new() { Vlan = 4095 })),
        ["ADD-234 MTU"] = Add("NTL-ADD-234", Error, "networkAdapters[0].mtu", a => a.NetworkAdapters.Add(new() { Mtu = 100 })),
        ["ADD-235 même adresse"] = Add("NTL-ADD-235", Warning, "networkAdapters[0].addresses", a => a.NetworkAdapters.Add(new() { Addresses = { "10.0.0.1/8" } })),
        ["ADD-236 passerelle hors réseau"] = Add("NTL-ADD-236", Warning, "networkAdapters[0].gateways", a => a.NetworkAdapters.Add(new() { Match = "00-11-22-33-44-55", Dhcp = false, Addresses = { "10.0.0.1/24" }, Gateways = { "10.0.1.254" } })),
        ["ADD-237 même carte"] = Add("NTL-ADD-237", Warning, "networkAdapters[1].match", a => a.NetworkAdapters.AddRange([new() { Match = "00-aa-22-33-44-55" }, new() { Match = "00:AA:22:33:44:55" }])),
        ["ADD-238 jonction avant l'adresse"] = new("NTL-ADD-238", Warning, p =>
        {
            p.Unattend.Enabled = true;
            p.Domain = new() { Mode = DomainJoinMode.Unattend, Domain = "corp.contoso.local", Username = "jonction", Password = SecretValue.FromPlain("x") };
            p.Additions.NetworkAdapters.Add(new() { Match = "Eth*", DnsServers = { "10.0.0.1" } });
        }, "additions.networkAdapters[0].match"),
        ["ADD-239 fragment"] = new("NTL-ADD-239", Warning, p =>
        {
            p.Unattend.Enabled = true;
            p.Unattend.Fragments.Add(new() { Name = "Carte", Xml = "<component name=\"Microsoft-Windows-TCPIP\"><Interfaces><Interface><Identifier>Ethernet</Identifier></Interface></Interfaces></component>" });
            p.Additions.NetworkAdapters.Add(new() { Match = "ethernet", Metric = 5 });
        }, "additions.networkAdapters[0].match"),
        ["ADD-240 serveur"] = Add("NTL-ADD-240", Error, "proxy.server", a => a.Proxy.Server = "utilisateur:mot@proxy:3128"),
        ["ADD-241 script"] = Add("NTL-ADD-241", Error, "proxy.autoConfigUrl", a => a.Proxy.AutoConfigUrl = "proxy.pac"),
        ["ADD-242 exception"] = Add("NTL-ADD-242", Error, "proxy.exceptions", a => a.Proxy = new() { Server = "proxy:3128", Exceptions = { "a;b" } }),
        ["ADD-243 exceptions seules"] = Add("NTL-ADD-243", Warning, "proxy.exceptions", a => a.Proxy.Exceptions.Add("*.contoso.com")),
        ["ADD-245 lettre"] = Add("NTL-ADD-245", Error, "networkDrives[0].letter", a => a.NetworkDrives.Add(new() { Letter = "SS", Path = @"\\srv\a" })),
        ["ADD-246 chemin"] = Add("NTL-ADD-246", Error, "networkDrives[0].path", a => a.NetworkDrives.Add(new() { Letter = "S", Path = @"\\srv" })),
        ["ADD-247 sans mot de passe"] = Add("NTL-ADD-247", Warning, "networkDrives[0].password", a => a.NetworkDrives.Add(new() { Letter = "S", Path = @"\\srv\a", Account = "a" })),
        ["ADD-247 sans compte"] = Add("NTL-ADD-247", Warning, "networkDrives[0].account", a => a.NetworkDrives.Add(new() { Letter = "S", Path = @"\\srv\a", Password = SecretValue.FromPlain("x") })),
        ["ADD-248 mot de passe lisible"] = Add("NTL-ADD-248", Warning, "networkDrives[0].password", a => a.NetworkDrives.Add(new() { Letter = "S", Path = @"\\srv\a", Account = "a", Password = SecretValue.FromPlain("x") })),
        ["ADD-249 même lettre"] = Add("NTL-ADD-249", Warning, "networkDrives[1].letter", a => a.NetworkDrives.AddRange([new() { Letter = "S", Path = @"\\srv\a" }, new() { Letter = "s:", Path = @"\\srv\b" }])),
        ["ADD-250 disque du poste"] = Add("NTL-ADD-250", Warning, "networkDrives[0].letter", a => a.NetworkDrives.Add(new() { Letter = "D", Path = @"\\srv\a" })),
        ["ADD-251 une fois avec un compte"] = Add("NTL-ADD-251", Warning, "networkDrives[0].mode", a => a.NetworkDrives.Add(new() { Letter = "S", Path = @"\\srv\a", Account = "a", Mode = NetworkDriveMode.Once })),
        ["ADD-252 deux comptes"] = Add("NTL-ADD-252", Warning, "networkDrives[1].account", a => a.NetworkDrives.AddRange([new() { Letter = "S", Path = @"\\srv\a" }, new() { Letter = "T", Path = @"\\SRV\b", Account = "a" }])),
        ["ADD-253 IPv6 désactivé"] = Add("NTL-ADD-253", Warning, "networkAdapters[0].dnsServers", a => a.NetworkAdapters.Add(new() { DisableIpv6 = true, DnsServers = { "10.0.0.1", "fd00::1" } })),
        ["ADD-254 adresse déjà donnée"] = Add("NTL-ADD-254", Warning, "networkAdapters[1].addresses", a => a.NetworkAdapters.AddRange([new() { Match = "00-aa-22-33-44-55", Addresses = { "10.0.0.1/8" } }, new() { Match = "00-aa-22-33-44-56", Addresses = { "10.0.0.1/8" } }])),

        ["CMD-101 vide"] = Command("NTL-CMD-101", Error, string.Empty, new()),
        ["CMD-102 fichier ignoré"] = Command("NTL-CMD-102", Warning, ".path", new() { Path = @"D:\a.ps1", Content = "Get-Date" }),
        ["CMD-103 sans image"] = Command("NTL-CMD-103", Error, ".stage", new() { Content = "dir {mount}", Stage = BuildStage.AfterBuild }),
        ["CMD-104 image non traitée"] = new("NTL-CMD-104", Warning, p =>
        {
            p.BootImage.ServiceWinRE = false;
            p.Commands.Add(new() { Content = "Get-Date", Stage = BuildStage.WinREMounted });
        }, "commands[0].stage"),
        ["CMD-105 délai"] = Command("NTL-CMD-105", Error, ".timeoutMinutes", new() { Content = "Get-Date", TimeoutMinutes = -1 }),
        ["CMD-106 aucun code"] = Command("NTL-CMD-106", Warning, ".successExitCodes", new() { Content = "Get-Date", SuccessExitCodes = [] }),

        ["DISM-160 édition"] = new("NTL-DISM-160", Error, p => p.Settings.Edition = "Windows 11 Pro", "settings.edition"),
        ["DISM-161 clé"] = new("NTL-DISM-161", Error, p => p.Settings.ProductKey = "ABCDE", "settings.productKey"),
        ["FILE-106 fichier nécessaire"] = File("NTL-FILE-106", Warning, ".destination", new() { Source = @"{preset}\a", Destination = @"Windows\System32\ntoskrnl.exe" }),
        ["FILE-107 aucune image"] = File("NTL-FILE-107", Error, ".targets", new() { Source = @"{preset}\a", Destination = @"Outils\a", Targets = ImageTargets.None }),
        ["FILE-108 image non traitée"] = new("NTL-FILE-108", Warning, p =>
        {
            p.BootImage.ServiceWinRE = false;
            p.Settings.Files.Add(new() { Source = @"{preset}\a", Destination = @"Outils\a", Targets = ImageTargets.WinRE });
        }, "settings.files[0].targets"),

        ["MEDIA-120 sans source"] = new("NTL-MEDIA-120", Error, p => p.Media.Files.Add(new() { Destination = "a" }), "media.files[0].source"),
        ["MEDIA-121 destination"] = new("NTL-MEDIA-121", Error, p => p.Media.Files.Add(new() { Source = @"{preset}\a", Destination = @"..\a" }), "media.files[0].destination"),
        ["MEDIA-122 fichier nécessaire"] = new("NTL-MEDIA-122", Warning, p => p.Media.Files.Add(new() { Source = @"{preset}\boot.wim", Destination = @"sources\boot.wim" }), "media.files[0].destination"),
        ["MEDIA-123 racine"] = new("NTL-MEDIA-123", Error, p => p.Media.RemovePaths.Add(@"C:\sources"), "media.removePaths[0]"),
        ["MEDIA-124 fichier nécessaire"] = new("NTL-MEDIA-124", Warning, p => p.Media.RemovePaths.Add(@"sources\boot.wim"), "media.removePaths[0]"),
        ["MEDIA-125 clé"] = new("NTL-MEDIA-125", Error, p => p.Media.SetupProductKey = "ABCDE", "media.setupProductKey"),

        ["REG-112 ruche protégée"] = new("NTL-REG-112", Warning, p => p.Registry.Operations.Add(RegistryOperation.SetDword(@"HKLM\SECURITY\Policy\A", "B", 1)), "registry.operations[0].key"),
        ["REG-113 clé essentielle"] = new("NTL-REG-113", Warning, p => p.Registry.Operations.Add(RegistryOperation.DeleteKey(@"HKLM\SOFTWARE\Microsoft\Windows")), "registry.operations[0].key"),
        ["REG-114 racine"] = new("NTL-REG-114", Error, p => p.Registry.Operations.Add(RegistryOperation.DeleteKey(@"HKLM\SOFTWARE")), "registry.operations[0].key"),

        ["UNATT-152 XML invalide"] = Fragment("NTL-UNATT-152", Error, ".xml", writeToMedia: true, new() { Xml = "<component" }),
        ["UNATT-182 mode S"] = Fragment("NTL-UNATT-182", Warning, ".xml", writeToMedia: true, new()
        {
            Pass = UnattendPass.Specialize,
            Xml = """<component name="Microsoft-Windows-CodeIntegrity"><SkuPolicyRequired>1</SkuPolicyRequired></component>""",
        }),
        ["UNATT-153 passe non lue"] = Fragment("NTL-UNATT-153", Warning, ".pass", writeToMedia: false, new()
        {
            Pass = UnattendPass.WindowsPE,
            Xml = """<component name="Microsoft-Windows-Setup" xmlns="urn:schemas-microsoft-com:unattend"><EnableNetwork>true</EnableNetwork></component>""",
        }),
    };

    private static RuleCase Add(string code, Core.Validation.IssueSeverity severity, string path, Action<AdditionOptions> arrange) =>
        new(code, severity, p => arrange(p.Additions), "additions." + path);

    private static RuleCase Command(string code, Core.Validation.IssueSeverity severity, string property, BuildCommandItem command) =>
        new(code, severity, p => p.Commands.Add(command), "commands[0]" + property);

    private static RuleCase File(string code, Core.Validation.IssueSeverity severity, string property, FileCopy copy) =>
        new(code, severity, p => p.Settings.Files.Add(copy), "settings.files[0]" + property);

    private static RuleCase Fragment(string code, Core.Validation.IssueSeverity severity, string property, bool writeToMedia, UnattendFragment fragment) =>
        new(code, severity, p =>
        {
            p.Unattend.Enabled = true;
            p.Unattend.WriteToMedia = writeToMedia;
            p.Unattend.EmbedInImage = true;
            p.Unattend.Fragments.Add(fragment);
        }, "unattend.fragments[0]" + property);
}
