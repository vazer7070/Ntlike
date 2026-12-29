using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Langues de l'image.</summary>
internal sealed class LanguageRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>(StringComparer.Ordinal)
    {
        ["LANG-101 langue"] = Case("NTL-LANG-101", IssueSeverity.Error, "add[0]", o => o.Add.Add("français")),
        ["LANG-101 vide"] = Case("NTL-LANG-101", IssueSeverity.Error, "add[0]", o => o.Add.Add(" ")),
        ["LANG-101 motif"] = Case("NTL-LANG-101", IssueSeverity.Error, "remove[0]", o => o.Remove.Add("fr_*")),
        ["LANG-101 défaut"] = Case("NTL-LANG-101", IssueSeverity.Error, "default", o => o.Default = string.Empty),
        ["LANG-102 inconnue"] = Case("NTL-LANG-102", IssueSeverity.Warning, "add[0]", o => o.Add.Add("xx-YY")),
        ["LANG-102 défaut"] = Case("NTL-LANG-102", IssueSeverity.Warning, "default", o => o.Default = "xx-YY"),
        ["LANG-103 répétée"] = Case("NTL-LANG-103", IssueSeverity.Info, "add[1]", o => o.Add.AddRange(["de-DE", "DE-de"])),
        ["LANG-104 ajout et retrait"] = Case("NTL-LANG-104", IssueSeverity.Warning, "add[0]", o =>
        {
            o.Add.Add("de-DE");
            o.Remove.Add("de-de");
        }),
        ["LANG-105 réglages"] = new("NTL-LANG-105", IssueSeverity.Warning, p =>
        {
            p.Languages.Default = "de-DE";
            p.Settings.UILanguage = "fr-FR";
        }, "settings.uiLanguage"),
        ["LANG-105 fichier de réponses"] = new("NTL-LANG-105", IssueSeverity.Warning, p =>
        {
            p.Languages.Default = "de-DE";
            p.Unattend.Enabled = true;
            p.Unattend.UILanguage = "fr-FR";
        }, "unattend.uiLanguage"),
        ["LANG-106 retirée"] = new("NTL-LANG-106", IssueSeverity.Warning, p =>
        {
            p.Languages.Remove.Add("fr-*");
            p.Unattend.Enabled = true;
            p.Unattend.UILanguage = "fr-FR";
        }, "unattend.uiLanguage"),
        ["LANG-107 WinRE"] = Case("NTL-LANG-107", IssueSeverity.Warning, "recovery", o =>
        {
            o.Add.Add("de-DE");
            o.Recovery = true;
        }),
        ["LANG-107 programme d'installation"] = Case("NTL-LANG-107", IssueSeverity.Warning, "setup", o =>
        {
            o.Add.Add("de-DE");
            o.Setup = true;
        }),
        ["LANG-108 source"] = Case("NTL-LANG-108", IssueSeverity.Error, "sources[0]", o => o.Sources.Add(string.Empty)),
        ["LANG-109 région"] = Case("NTL-LANG-109", IssueSeverity.Warning, "default", o => o.Default = "fr-BE"),
        ["LANG-110 repli"] = Case("NTL-LANG-110", IssueSeverity.Warning, "fallback", o => o.Default = o.Fallback = "de-DE"),
        ["LANG-112 réglages"] = new("NTL-LANG-112", IssueSeverity.Warning, p =>
        {
            p.Languages.Add.Add("de-DE");
            p.Languages.Layout = LanguageLayout.ImagePerLanguage;
            p.Settings.UILanguage = "fr-FR";
        }, "settings.uiLanguage"),
        ["LANG-112 fichier de réponses"] = new("NTL-LANG-112", IssueSeverity.Warning, p =>
        {
            p.Languages.Add.Add("de-DE");
            p.Languages.Layout = LanguageLayout.ImagePerLanguage;
            p.Unattend.Enabled = true;
            p.Unattend.UILanguage = "fr-FR";
        }, "unattend.uiLanguage"),
        ["LANG-111 sans langue"] = Case("NTL-LANG-111", IssueSeverity.Warning, "layout", o => o.Layout = LanguageLayout.ImagePerLanguage),
    };

    private static RuleCase Case(string code, IssueSeverity severity, string path, Action<LanguageOptions> change) => new(code, severity, p => change(p.Languages), "languages." + path);
}
