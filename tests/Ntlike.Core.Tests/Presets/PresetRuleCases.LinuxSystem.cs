using Ntlike.Core.Linux.Services;
using Ntlike.Core.Linux.Settings;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles du nom, de la langue, de l'heure et des comptes.</summary>
internal sealed class LinuxIdentityRuleCases : IRuleCaseSource
{
    private const string Key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl admin";

    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LSYS-101 nom"] = LinuxRuleCase.Of("NTL-LSYS-101", Error, "identity.hostName", l => l.Identity.HostName = "poste_1"),
        ["LSYS-101 nom d'une installation"] = LinuxRuleCase.Of(
            "NTL-LSYS-101", Error, "install.profiles[0].hostName", l => l.Install.Profiles.Add(new() { Name = "Salle", HostName = "Salle 1" })),
        ["LSYS-101 jeton"] = LinuxRuleCase.Of("NTL-LSYS-101", Error, "identity.hostName", l => l.Identity.HostName = "PC-{UUID}"),
        ["LSYS-102 langue"] = LinuxRuleCase.Of("NTL-LSYS-102", Error, "identity.language", l => l.Identity.Language = "français"),
        ["LSYS-102 autre langue"] = LinuxRuleCase.Of("NTL-LSYS-102", Error, "identity.locales[0]", l => l.Identity.Locales.Add("")),
        ["LSYS-103 clavier"] = LinuxRuleCase.Of("NTL-LSYS-103", Error, "identity.keyboardLayout", l => l.Identity.KeyboardLayout = "f r"),
        ["LSYS-104 variante seule"] = LinuxRuleCase.Of("NTL-LSYS-104", Warning, "identity.keyboardVariant", l => l.Identity.KeyboardVariant = "bepo"),
        ["LSYS-105 fuseau"] = LinuxRuleCase.Of("NTL-LSYS-105", Error, "identity.timeZone", l => l.Identity.TimeZone = "../etc/passwd"),
        ["LSYS-106 serveur de temps"] = LinuxRuleCase.Of("NTL-LSYS-106", Error, "identity.timeServers[0]", l => l.Identity.TimeServers.Add("ntp exemple")),
        ["LSYS-107 compte"] = LinuxRuleCase.Of("NTL-LSYS-107", Error, "identity.accounts[0].name", l => l.Identity.Accounts.Add(new() { Name = "a:b", SshKeys = { Key } })),
        ["LSYS-107 compte retiré"] = LinuxRuleCase.Of("NTL-LSYS-107", Error, "identity.removeAccounts[0]", l => l.Identity.RemoveAccounts.Add("-r")),
        ["LSYS-108 majuscules"] = LinuxRuleCase.Of("NTL-LSYS-108", Warning, "identity.accounts[0].name", l => l.Identity.Accounts.Add(new() { Name = "Jean.D", SshKeys = { Key } })),
        ["LSYS-109 double"] = LinuxRuleCase.Of("NTL-LSYS-109", Warning, "identity.accounts[1].name", l => { for (var i = 0; i < 2; i++) { l.Identity.Accounts.Add(new() { Name = "admin", SshKeys = { Key } }); } }),
        ["LSYS-110 numéro"] = LinuxRuleCase.Of("NTL-LSYS-110", Error, "identity.groups[0].gid", l => l.Identity.Groups.Add(new() { Name = "equipe", Gid = -1 })),
        ["LSYS-111 numéro en double"] = LinuxRuleCase.Of("NTL-LSYS-111", Error, "identity.accounts[1].uid", l => { foreach (var name in new[] { "a", "b" }) { l.Identity.Accounts.Add(new() { Name = name, Uid = 2000, SshKeys = { Key } }); } }),
        ["LSYS-112 dossier"] = LinuxRuleCase.Of("NTL-LSYS-112", Error, "identity.accounts[0].home", l => l.Identity.Accounts.Add(new() { Name = "a", Home = "home/a", SshKeys = { Key } })),
        ["LSYS-113 nom affiché"] = LinuxRuleCase.Of("NTL-LSYS-113", Error, "identity.accounts[0].fullName", l => l.Identity.Accounts.Add(new() { Name = "a", FullName = "a:b", SshKeys = { Key } })),
        ["LSYS-114 sans accès"] = LinuxRuleCase.Of("NTL-LSYS-114", Warning, "identity.accounts[0].password", l => l.Identity.Accounts.Add(new() { Name = "a" })),
        ["LSYS-115 rien à changer"] = LinuxRuleCase.Of("NTL-LSYS-115", Warning, "identity.accounts[0].changePassword", l => l.Identity.Accounts.Add(new() { Name = "a", ChangePassword = true })),
        ["LSYS-116 clé privée"] = LinuxRuleCase.Of("NTL-LSYS-116", Error, "identity.rootSshKeys[0]", l => l.Identity.RootSshKeys.Add("-----BEGIN OPENSSH PRIVATE KEY-----")),
        ["LSYS-117 clé inconnue"] = LinuxRuleCase.Of("NTL-LSYS-117", Warning, "identity.rootSshKeys[0]", l => l.Identity.RootSshKeys.Add("ssh-toto AAAA")),
        ["LSYS-118 root retiré"] = LinuxRuleCase.Of("NTL-LSYS-118", Warning, "identity.removeAccounts[0]", l => l.Identity.RemoveAccounts.Add("root")),
        ["LSYS-119 aucun administrateur"] = LinuxRuleCase.Of("NTL-LSYS-119", Warning, "identity.lockRoot", l => { l.Identity.LockRoot = true; l.Identity.Accounts.Add(new() { Name = "a", SshKeys = { Key } }); }),
        ["LSYS-120 root ouvert"] = LinuxRuleCase.Of("NTL-LSYS-120", Warning, "identity.lockRoot", l => l.Identity.LockRoot = false),
        ["LSET-102 valeur manquante"] = LinuxRuleCase.Of("NTL-LSET-102", Error, "settings.apply[0]", l => l.Settings.Apply.Add("network.proxy")),
        ["LSYS-122 nom d'administrateur"] = LinuxRuleCase.Of("NTL-LSYS-122", Warning, "identity.accounts[0].name", l => l.Identity.Accounts.Add(new() { Name = "admin", SshKeys = { Key } })),
        ["LSYS-121 règle sudo"] = LinuxRuleCase.Of("NTL-LSYS-121", Warning, "identity.sudoRules[1]", l => l.Identity.SudoRules.AddRange(["Defaults insults", "support tout"])),
        ["LSYS-123 image"] = LinuxRuleCase.Of("NTL-LSYS-123", Warning, "identity.accounts[0].picture", l => l.Identity.Accounts.Add(new() { Name = "a", Picture = @"C:\a.txt" })),
        ["LSYS-124 compte de service"] = LinuxRuleCase.Of("NTL-LSYS-124", Warning, "identity.accounts[0].picture", l => l.Identity.Accounts.Add(new() { Name = "a", System = true, Picture = @"C:\a.png" })),
        ["LSYS-125 fuseau inconnu"] = LinuxRuleCase.Of("NTL-LSYS-125", Warning, "identity.timeZone", l => l.Identity.TimeZone = "Europe/Pariss"),
    };
}

/// <summary>Règles des réglages.</summary>
internal sealed class LinuxSettingRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LSET-101 inconnu"] = LinuxRuleCase.Of("NTL-LSET-101", Error, "settings.apply[0]", l => l.Settings.Apply.Add("absent.du-catalogue")),
        ["LSET-102 valeur"] = LinuxRuleCase.Of("NTL-LSET-102", Error, "settings.apply[0]", l => l.Settings.Apply.Add("boot.menu-delay=longtemps")),
        ["LSET-103 intervalle"] = LinuxRuleCase.Of("NTL-LSET-103", Warning, "settings.apply[0]", l => l.Settings.Apply.Add("boot.menu-delay=9999")),
        ["LSET-104 valeur de trop"] = LinuxRuleCase.Of("NTL-LSET-104", Warning, "settings.apply[0]", l => l.Settings.Apply.Add("privacy.disable-connectivity-check=1")),
        ["LSET-105 double"] = LinuxRuleCase.Of("NTL-LSET-105", Warning, "settings.apply[1]", l => l.Settings.Apply.AddRange(["boot.menu-delay=3", "boot.menu-delay=5"])),
        ["LSET-106 contraires"] = LinuxRuleCase.Of("NTL-LSET-106", Warning, "settings.apply[1]", l => l.Settings.Apply.AddRange(["boot.menu-delay=3", "boot.show-menu=5"])),
        ["LSET-106 deux moteurs de recherche"] = LinuxRuleCase.Of("NTL-LSET-106", Warning, "settings.apply[1]", l => l.Settings.Apply.AddRange(["browsers.search-engine", "browsers.search-other=https://recherche.exemple/?q={searchTerms}"])),
        ["LSET-107 autre distribution"] = LinuxRuleCase.Of("NTL-LSET-107", Warning, "settings.apply[0]", l => l.Settings.Apply.Add("security.crypto-policy"), LinuxSamples.UbuntuServer()),
        ["LSET-108 sysctl"] = LinuxRuleCase.Of("NTL-LSET-108", Error, "settings.sysctl[0].name", l => l.Settings.Sysctl.Add(new() { Name = "ip forward", Value = "1" })),
        ["LSET-109 fichier"] = LinuxRuleCase.Of("NTL-LSET-109", Error, "settings.values[0].file", l => l.Settings.Values.Add(new() { File = "etc/x.conf", Key = "a", Value = "1" })),
        ["LSET-110 clé"] = LinuxRuleCase.Of("NTL-LSET-110", Error, "settings.values[0].key", l => l.Settings.Values.Add(new() { File = "/etc/x.conf", Value = "1" })),
        ["LSET-111 ligne"] = LinuxRuleCase.Of("NTL-LSET-111", Error, "settings.values[0].value", l => l.Settings.Values.Add(new() { File = "/etc/x.conf", Key = "a", Value = "1\n2" })),
        ["LSET-112 variable"] = LinuxRuleCase.Of("NTL-LSET-112", Error, "settings.environment[0].name", l => l.Settings.Environment.Add(new() { Name = "MA-VARIABLE", Value = "1" })),
        ["LSET-113 limite"] = LinuxRuleCase.Of("NTL-LSET-113", Error, "settings.limits[0]", l => l.Settings.Limits.Add(new() { Item = "nofile", Value = "beaucoup" })),
        ["LSET-114 fichier temporaire"] = LinuxRuleCase.Of("NTL-LSET-114", Error, "settings.temporaryFiles[0]", l => l.Settings.TemporaryFiles.Add("/srv/echange")),
        ["LSET-115 signe"] = LinuxRuleCase.Of("NTL-LSET-115", Warning, "settings.values[0].separator", l => l.Settings.Values.Add(new() { File = "/etc/x.conf", Key = "a", Value = "1", Separator = "->" })),
    };
}

/// <summary>Règles des services et des tâches.</summary>
internal sealed class LinuxServiceRuleCases : IRuleCaseSource
{
    private const string Unit = "[Service]\nExecStart=/bin/true\n";

    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LSVC-101 nom"] = LinuxRuleCase.Of("NTL-LSVC-101", Error, "services.disable[0]", l => l.Services.Disable.Add("cups;reboot")),
        ["LSVC-101 joker"] = LinuxRuleCase.Of("NTL-LSVC-101", Error, "services.add[0].name", l => l.Services.Add.Add(new() { Name = "a*", Content = Unit })),
        ["LSVC-102 contraires"] = LinuxRuleCase.Of("NTL-LSVC-102", Warning, "services.mask[0]", l => { l.Services.Enable.Add("essai"); l.Services.Mask.Add("essai.service"); }),
        ["LSVC-103 essentiel"] = LinuxRuleCase.Of("NTL-LSVC-103", Warning, "services.mask[0]", l => l.Services.Mask.Add("dbus.service")),
        ["LSVC-103 motif"] = LinuxRuleCase.Of("NTL-LSVC-103", Warning, "services.disable[0]", l => l.Services.Disable.Add("*")),
        ["LSVC-104 double"] = LinuxRuleCase.Of("NTL-LSVC-104", Warning, "services.add[1].name", l => l.Services.Add.AddRange([new() { Name = "a", Content = Unit }, new() { Name = "a.service", Content = Unit }])),
        ["LSVC-105 contenu"] = LinuxRuleCase.Of("NTL-LSVC-105", Error, "services.override[0].content", l => l.Services.Override.Add(new() { Name = "cups", Content = "Nice=5" })),
        ["LSVC-106 tâche"] = LinuxRuleCase.Of("NTL-LSVC-106", Error, "services.tasks[0].name", l => l.Services.Tasks.Add(Task("sauvegarde du soir"))),
        ["LSVC-107 moment"] = LinuxRuleCase.Of("NTL-LSVC-107", Error, "services.tasks[0].schedule", l => l.Services.Tasks.Add(Task(schedule: "61 * * * *"))),
        ["LSVC-108 commande"] = LinuxRuleCase.Of("NTL-LSVC-108", Error, "services.tasks[0].command", l => l.Services.Tasks.Add(Task(command: " "))),
        ["LSVC-109 cible"] = LinuxRuleCase.Of("NTL-LSVC-109", Error, "services.defaultTarget", l => l.Services.DefaultTarget = "graphique"),
        ["LSVC-110 prise"] = LinuxRuleCase.Of("NTL-LSVC-110", Warning, "services.disable[0]", l => l.Services.Disable.Add("cups")),
        ["LSVC-111 compte"] = LinuxRuleCase.Of("NTL-LSVC-111", Error, "services.tasks[0].user", l => l.Services.Tasks.Add(Task(user: "a b"))),
    };

    private static LinuxTask Task(string name = "sauvegarde", string schedule = "daily", string command = "/usr/bin/true", string user = "root") =>
        new() { Name = name, Schedule = schedule, Command = command, User = user };
}
