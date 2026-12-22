using Ntlike.App.Services.Registry;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Registry;

public class InternationalChoicesTests
{
    [Fact]
    public void CommonLanguagesComeFirst()
    {
        Assert.Equal("fr-FR", InternationalChoices.DisplayLanguages[0].Value);
        Assert.Equal(["fr-FR", "fr-BE", "fr-CH", "fr-CA"], InternationalChoices.Regions.Take(4).Select(c => c.Value));
        Assert.Equal("040c:0000040c", InternationalChoices.Keyboards[0].Value);

        // Une langue sans module linguistique n'est pas proposée comme langue d'interface.
        Assert.DoesNotContain(InternationalChoices.DisplayLanguages, c => c.Value == "fr-BE");
    }

    [Fact]
    public void EveryProposedValueIsValid()
    {
        var context = PresetValidationContexts.FromCatalogs((Core.Imaging.WimImageInfo?)null);
        var presets = InternationalChoices.DisplayLanguages.Select(c => new SystemSettingsOptions { AllIntl = c.Value, UILanguage = c.Value })
            .Concat(InternationalChoices.Regions.Select(c => new SystemSettingsOptions { UserLocale = c.Value, SystemLocale = c.Value }))
            .Concat(InternationalChoices.Keyboards.Select(c => new SystemSettingsOptions { InputLocale = c.Value }))
            .Concat(InternationalChoices.TimeZones.Select(c => new SystemSettingsOptions { TimeZone = c.Value }));

        var issues = presets
            .SelectMany(s => PresetValidator.Validate(new Preset { Settings = s }, context))
            .Where(i => i.Path?.StartsWith("settings.", StringComparison.Ordinal) == true)
            .Select(i => i.Message);

        Assert.Empty(issues);
        Assert.Equal(InternationalChoices.Keyboards.Count, InternationalChoices.Keyboards.Select(c => c.Value).Distinct().Count());
        Assert.All(InternationalChoices.TimeZones, c => Assert.StartsWith("(UTC", c.Label));
    }

    [Theory]
    [InlineData("040c:0000040c", "Français (France), clavier par défaut")]
    [InlineData("040C:0000040C", "Français (France), clavier par défaut")]
    [InlineData("0409:0000040c", "Anglais (États-Unis), clavier Français (France)")]
    [InlineData("040c:0001040c", "Français (France), clavier 0001040c")]
    [InlineData("fr-CH", "Français (Suisse), clavier par défaut")]
    [InlineData("040c:0000040c; 0409:00000409", "Français (France), clavier par défaut ; Anglais (États-Unis), clavier par défaut")]
    [InlineData("040c:0000040c;zz", "Français (France), clavier par défaut ; zz")]
    [InlineData("azerty", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void KeyboardsAreTranslated(string? value, string? expected) =>
        Assert.Equal(expected, InternationalChoices.DescribeInputLocale(value));

    [Theory]
    [InlineData("Paris", "Romance Standard Time")]
    [InlineData(" paris ", "Romance Standard Time")]
    [InlineData("Europe/Paris", "Romance Standard Time")]
    [InlineData("bruxel", "Romance Standard Time")]
    [InlineData("Pa", null)]
    [InlineData("Atlantide", null)]
    [InlineData("Romance Standard Time", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ACityIsFoundInTheNamesOfTheTimeZones(string? text, string? expected) =>
        Assert.Equal(expected, InternationalChoices.SuggestTimeZone(text)?.Value);
}

public class SystemSettingsInspectorTests
{
    private static ValidationIssue Issue(IssueSeverity severity, string code) => new(severity, code, code);

    [Fact]
    public void TheSameRuleIsReportedOnce()
    {
        // Même gravité : le message de la validation du preset est gardé.
        Assert.Equal(
            ["NTL-FILE-105"],
            SystemSettingsInspector.Merge([Issue(IssueSeverity.Warning, "NTL-FILE-105")], [Issue(IssueSeverity.Warning, "NTL-FILE-030")]).Select(i => i.Code));

        // La planification est plus sévère : son message l'emporte.
        Assert.Equal(
            ["NTL-FILE-020"],
            SystemSettingsInspector.Merge([Issue(IssueSeverity.Warning, "NTL-FILE-103")], [Issue(IssueSeverity.Error, "NTL-FILE-020")]).Select(i => i.Code));
    }

    [Fact]
    public void DifferentProblemsAreAllReportedTheMostSeriousFirst()
    {
        var merged = SystemSettingsInspector.Merge(
            [Issue(IssueSeverity.Warning, "NTL-FILE-103")],
            [Issue(IssueSeverity.Error, "NTL-FILE-004"), Issue(IssueSeverity.Warning, "NTL-FILE-021")]);

        Assert.Equal(["NTL-FILE-004", "NTL-FILE-103"], merged.Select(i => i.Code));
    }
}
