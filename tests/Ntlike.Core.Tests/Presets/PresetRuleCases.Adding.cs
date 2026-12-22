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
