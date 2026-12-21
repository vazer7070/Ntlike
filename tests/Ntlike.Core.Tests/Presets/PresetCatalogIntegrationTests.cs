using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Presets;

/// <summary>
/// Cohérence entre les presets livrés (modèles, exemples, règles du validateur) et les catalogues intégrés des autres
/// modules (réglages, langues, fuseaux horaires), vérifiée sur la solution assemblée.
/// </summary>
public class PresetCatalogIntegrationTests
{
    [Fact]
    public void CanonicalTweaks_MatchTheTweakCatalog()
    {
        Assert.Equal(
            TweakCatalog.CanonicalIds.Order(StringComparer.Ordinal),
            PresetSampleTests.CanonicalTweaks.Order(StringComparer.Ordinal));
        Assert.All(TweakCatalog.CanonicalIds, id => Assert.True(TweakCatalog.Default.Contains(id), $"Réglage canonique absent du catalogue : {id}"));
    }

    [Fact]
    public void Templates_ReferenceOnlyCatalogTweaks()
    {
        var failures = PresetTemplates.List()
            .SelectMany(t => PresetTemplates.Load(t.Id).Preset.Registry.Tweaks
                .Where(tweak => !TweakCatalog.Default.Contains(tweak))
                .Select(tweak => $"{t.Id} : {tweak}"))
            .ToList();

        Assert.True(failures.Count == 0, "Réglages inconnus dans les modèles :\n" + string.Join("\n", failures));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(19045, "Client")]
    [InlineData(26100, "Client")]
    [InlineData(26200, "Client")]
    public void Templates_ValidateWithoutErrorsAgainstTheBuiltInCatalogs(int? build, string? installationType)
    {
        var image = build is null ? null : new WimImageInfo { Index = 1, Name = "Windows", Build = build, InstallationType = installationType };
        var context = PresetValidationContexts.FromCatalogs(image);
        var failures = new List<string>();

        foreach (var template in PresetTemplates.List())
        {
            var preset = PresetTemplates.Load(template.Id).Preset;
            failures.AddRange(PresetValidator.Validate(preset, context)
                .Where(i => i.Severity == IssueSeverity.Error)
                .Select(i => $"{template.Id} : {i}"));
        }

        Assert.True(failures.Count == 0, "Erreurs de validation avec les catalogues intégrés :\n" + string.Join("\n", failures));
    }

    [Fact]
    public void FromCatalogs_FlagsUnknownTweaksTimeZonesAndLocales()
    {
        var context = PresetValidationContexts.FromCatalogs();

        Assert.True(context.IsKnownTweak!("privacy.disable-telemetry"));
        Assert.False(context.IsKnownTweak!("privacy.disable-everything"));
        Assert.True(context.IsKnownTimeZone!("Romance Standard Time"));
        Assert.False(context.IsKnownTimeZone!("Mars Standard Time"));
        Assert.True(context.IsKnownLocale!("fr-FR"));
        Assert.False(context.IsKnownLocale!("xx-XX"));
        Assert.Null(context.TargetBuild);
        Assert.Null(context.TargetIsServer);
    }

    [Fact]
    public void FromCatalogs_ReadsTheTargetEditionFromTheRequest()
    {
        var request = new BuildRequest
        {
            SourcePath = @"D:\sources\install.wim",
            Indexes = [3, 1],
            KnownImages =
            [
                new WimImageInfo { Index = 1, Name = "Windows 11 Famille", Build = 26100, InstallationType = "Client" },
                new WimImageInfo { Index = 3, Name = "Windows Server 2025 Standard", Build = 26100, InstallationType = "Server" },
            ],
        };

        var context = PresetValidationContexts.FromCatalogs(request);

        Assert.Equal(26100, context.TargetBuild);
        Assert.True(context.TargetIsServer);
    }

    [Fact]
    public void FromCatalogs_LeavesTheTargetUnknownWithoutImageInformation()
    {
        var context = PresetValidationContexts.FromCatalogs(new BuildRequest { SourcePath = @"D:\sources\install.wim", Indexes = [2] });

        Assert.Null(context.TargetBuild);
        Assert.Null(context.TargetIsServer);
    }
}
