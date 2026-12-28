using Ntlike.Core.Linux.Desktop;
using Ntlike.Core.Linux.Images;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles de <c>linux.desktop</c>.</summary>
internal sealed class LinuxDesktopRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LDSK-101 environnement"] = Case("NTL-LDSK-101", Error, "environment", d => d.Environment = "gnome;x"),
        ["LDSK-101 retrait"] = Case("NTL-LDSK-101", Error, "removeEnvironments[0]", d => d.RemoveEnvironments.Add("a b")),
        ["LDSK-102 installé et retiré"] = Case("NTL-LDSK-102", Warning, "removeEnvironments[0]", d => (d.Environment, d.RemoveEnvironments) = ("kde", ["kde"])),
        ["LDSK-103 session"] = Case("NTL-LDSK-103", Error, "session", d => d.Session = "a/b"),
        ["LDSK-104 compte"] = Case("NTL-LDSK-104", Error, "autoLogin", d => d.AutoLogin = "Jean Dupont"),
        ["LDSK-105 compte retiré"] = LinuxRuleCase.Of("NTL-LDSK-105", Warning, "desktop.autoLogin", l => (l.Desktop.AutoLogin, l.Identity.RemoveAccounts) = ("alice", ["alice"])),
        ["LDSK-106 image"] = Case("NTL-LDSK-106", Warning, "wallpaper", d => d.Wallpaper = @"C:\fond.txt"),
        ["LDSK-107 thème"] = Case("NTL-LDSK-107", Error, "iconTheme", d => d.IconTheme = "a/b"),
        ["LDSK-108 épinglée"] = Case("NTL-LDSK-108", Error, "favorites[1]", d => d.Favorites = ["firefox", "a b"]),
        ["LDSK-108 par défaut"] = Case("NTL-LDSK-108", Error, "defaultApplications[0].application", d => d.DefaultApplications.Add(new() { Type = "a/b" })),
        ["LDSK-109 type"] = Case("NTL-LDSK-109", Error, "defaultApplications[0].type", d => d.DefaultApplications.Add(new() { Type = "pdf", Application = "a" })),
        ["LDSK-110 nom"] = Case("NTL-LDSK-110", Error, "shortcuts[0].name", d => d.Shortcuts.Add(new() { Target = "top" })),
        ["LDSK-110 cible"] = Case("NTL-LDSK-110", Error, "shortcuts[0].target", d => d.Shortcuts.Add(new() { Name = "Top" })),
        ["LDSK-111 nulle part"] = Case("NTL-LDSK-111", Warning, "shortcuts[0]", d => d.Shortcuts.Add(new() { Name = "Top", Target = "top", InMenu = false, OnDesktop = false })),
        ["LDSK-112 police"] = Case("NTL-LDSK-112", Error, "fonts[0]", d => d.Fonts.Add(" ")),
        ["LDSK-113 clé"] = Case("NTL-LDSK-113", Error, "dconf[0].key", d => d.Dconf.Add(new() { Key = "org.gnome.x", Value = "1" })),
        ["LDSK-114 valeur"] = Case("NTL-LDSK-114", Error, "dconf[0].value", d => d.Dconf.Add(new() { Key = "/a/b", Value = "Bonjour" })),
        ["LDSK-115 deux fois"] = Case("NTL-LDSK-115", Warning, "dconf[1].key", d => d.Dconf.AddRange([new() { Key = "/a/b", Value = "1" }, new() { Key = "/a/b", Value = "2" }])),
        ["LDSK-116 serveur"] = Case("NTL-LDSK-116", Warning, "environment", d => d.Dark = true, new() { Kind = LinuxImageKind.Casper, Family = LinuxFamily.Debian, Edition = "server" }),
        ["LDSK-117 image des comptes"] = Case("NTL-LDSK-117", Warning, "userPicture", d => d.UserPicture = @"C:\logo.txt"),
        ["LDSK-118 programme de session"] = Case("NTL-LDSK-118", Error, "removeAutostart[1]", d => d.RemoveAutostart = ["update-notifier.desktop", "/etc/xdg/autostart/x.desktop"]),
    };

    private static RuleCase Case(string code, Core.Validation.IssueSeverity severity, string property, Action<LinuxDesktopOptions> change, LinuxImageInfo? image = null) =>
        LinuxRuleCase.Of(code, severity, "desktop." + property, l => change(l.Desktop), image);
}
