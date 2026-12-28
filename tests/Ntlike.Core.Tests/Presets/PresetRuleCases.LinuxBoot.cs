using Ntlike.Core.Linux.Boot;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Security;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles de <c>linux.boot</c>.</summary>
internal sealed class LinuxBootRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LBOO-101 fond"] = Case("NTL-LBOO-101", Error, "background", b => b.Background = @"C:\Images\fond.webp"),
        ["LBOO-101 logo"] = Case("NTL-LBOO-101", Error, "logo", b => b.Logo = "logo.svg"),
        ["LBOO-102 thème du menu"] = Case("NTL-LBOO-102", Error, "menuTheme", b => b.MenuTheme = "theme.rar"),
        ["LBOO-102 thème de l'écran"] = Case("NTL-LBOO-102", Error, "splashTheme", b => b.SplashTheme = "theme.7z"),
        ["LBOO-103 vide"] = Case("NTL-LBOO-103", Warning, "password", b => b.Password = SecretValue.FromPlain(string.Empty)),
        ["LBOO-104 clavier"] = LinuxRuleCase.Of("NTL-LBOO-104", Info, "boot.password", l => { l.Boot.Password = SecretValue.FromPlain("x"); l.Identity.KeyboardLayout = "fr"; }),
        ["LBOO-105 deux fonds"] = Case("NTL-LBOO-105", Info, "background", b => (b.Background, b.MenuTheme) = ("fond.png", "theme.zip")),
        ["LBOO-106 menu caché"] = Case("NTL-LBOO-106", Info, "background", b => b.Background = "fond.png", new() { Kind = LinuxImageKind.Casper, Family = LinuxFamily.Debian, Distribution = "ubuntu" }),
        ["LBOO-107 écran retiré"] = LinuxRuleCase.Of("NTL-LBOO-107", Warning, "boot.logo", l => { l.Boot.Logo = "logo.png"; l.Settings.Apply.Add("boot.no-splash"); }),
    };

    private static RuleCase Case(string code, Core.Validation.IssueSeverity severity, string path, Action<LinuxBootOptions> change, LinuxImageInfo? image = null) =>
        LinuxRuleCase.Of(code, severity, "boot." + path, l => change(l.Boot), image);
}
