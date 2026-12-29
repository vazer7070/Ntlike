using Ntlike.Core.Imaging;
using Ntlike.Core.Languages;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Tests.Languages;

public sealed class LanguageCatalogTests
{
    [Fact]
    public void Catalogue_IsConsistent()
    {
        Assert.Equal(LanguageCatalog.All.Count, LanguageCatalog.All.Select(l => l.Tag).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(LanguageCatalog.All, l =>
        {
            Assert.False(string.IsNullOrWhiteSpace(l.Name), l.Tag);
            Assert.True(l.Kind != LanguageKind.Interface || l.Bases.Count > 0, l.Tag);
            Assert.All(l.Bases, b => Assert.Equal(LanguageKind.Pack, LanguageCatalog.Find(b)!.Kind));
        });
        Assert.All(LanguageCatalog.Media, m =>
        {
            Assert.Equal("https", new Uri(m.Address).Scheme);
            Assert.StartsWith("https://learn.microsoft.com/", m.Page, StringComparison.Ordinal);
            Assert.True(m.MinBuild <= m.MaxBuild && m.Content.Count > 0, m.Id);
        });
        Assert.All(FeatureOnDemandCatalog.All, f => Assert.StartsWith(f.Name + "~", f.Identity, StringComparison.Ordinal));
        Assert.All(FeatureOnDemandCatalog.All.Where(f => f.Package is not null), f => Assert.EndsWith("-Package", f.Package, StringComparison.Ordinal));
        Assert.All(FeatureOnDemandCatalog.All, f => Assert.All(f.Requires, r => Assert.NotNull(FeatureOnDemandCatalog.Find(r))));
    }

    /// <summary>Ordre de Microsoft : polices, base, puis ce qui en dépend ; la reconnaissance vocale après la synthèse.</summary>
    [Fact]
    public void Capabilities_FollowTheirDependencies()
    {
        Assert.Equal(
            ["Language.Fonts.Jpan~~~und-JPAN~0.0.1.0", "Language.Basic~~~ja-JP~0.0.1.0", "Language.TextToSpeech~~~ja-JP~0.0.1.0", "Language.Speech~~~ja-JP~0.0.1.0"],
            LanguageCatalog.Find("ja-jp")!.Capabilities([LanguageFeature.Speech, LanguageFeature.Fonts]).Select(c => c.Identity));
        Assert.Empty(LanguageCatalog.Find("fr-FR")!.Capabilities([]));
        Assert.Equal(["Language.Basic~~~fr-FR~0.0.1.0", "Language.TextToSpeech~~~fr-FR~0.0.1.0"], FeatureOnDemandCatalog.Requirements("Language.Speech~~~fr-FR~0.0.1.0"));
        Assert.Equal(
            ["Rsat.ServerManager.Tools~~~~0.0.1.0", "Rsat.ActiveDirectory.DS-LDS.Tools~~~~0.0.1.0"],
            FeatureOnDemandCatalog.Requirements("Rsat.BitLocker.Recovery.Tools~~~~0.0.1.0"));
    }

    [Theory]
    [InlineData(26200, false, true)]
    [InlineData(26300, false, true)]
    [InlineData(22631, false, true)]
    [InlineData(19045, false, true)]
    [InlineData(26100, true, true)]
    [InlineData(20348, true, true)]
    [InlineData(17763, true, true)]
    [InlineData(22000, false, false)]
    [InlineData(25398, true, false)]
    public void Media_IsKnownOnlyWhereMicrosoftPublishesIt(int build, bool isServer, bool expected) =>
        Assert.Equal(expected, LanguageCatalog.MediaFor(build, isServer, ImageArchitecture.Amd64).Any(m => m.Content.Contains(LanguageMediaContent.Languages)));

    [Fact]
    public void Image_LanguagesAndFeatures_AreReadFromItsPackages()
    {
        var languages = ImageLanguage.FromIdentities(
        [
            "Microsoft-Windows-Client-LanguagePack-Package~31bf3856ad364e35~amd64~fr-FR~10.0.26100.6584",
            "Microsoft-Windows-Licenses-EnterpriseEval-Package~31bf3856ad364e35~amd64~de-DE~10.0.26100.6584",
            "Microsoft-Windows-LanguageFeatures-Speech-fr-fr-Package~31bf3856ad364e35~amd64~~10.0.26100.1",
            "Microsoft-Windows-LanguageFeatures-Basic-fr-fr-Package~31bf3856ad364e35~amd64~~10.0.26100.1",
            "Microsoft-Windows-LanguageFeatures-Basic-en-us-Package~31bf3856ad364e35~amd64~~10.0.26100.1",
            "Microsoft-Windows-WinPE-LanguagePack-Package~31bf3856ad364e35~amd64~es-ES~10.0.26100.1",
        ]);

        Assert.Equal(
            ["Espagnol (Espagne) (es-ES)", "Français (France) (fr-FR) : saisie et orthographe, reconnaissance vocale", "Anglais (États-Unis) (en-US), sans interface : saisie et orthographe"],
            languages.Select(l => l.Display));
    }
}
