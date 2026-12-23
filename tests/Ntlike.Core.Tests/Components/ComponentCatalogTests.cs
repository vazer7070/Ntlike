using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Components;

public class ComponentCatalogTests
{
    public static TheoryData<ComponentKind> Kinds => new() { ComponentKind.Appx, ComponentKind.Capability, ComponentKind.Feature, ComponentKind.Package };

    [Theory]
    [InlineData(AppxCatalog.FileName)]
    [InlineData(CapabilityCatalog.FileName)]
    [InlineData(FeatureCatalog.FileName)]
    [InlineData(PackageCatalog.FileName)]
    public void EmbeddedCatalogFiles_Exist(string fileName) => Assert.True(EmbeddedCatalog.Exists(fileName), fileName);

    [Theory]
    [MemberData(nameof(Kinds))]
    public void DefaultCatalogs_LoadAndPassValidation(ComponentKind kind)
    {
        var entries = ComponentCatalogs.EntriesFor(kind);

        Assert.NotEmpty(entries);
        Assert.Empty(ComponentCatalogValidator.Validate(entries, kind));
        Assert.All(entries, e => Assert.Equal(kind, e.Kind));
    }

    [Fact]
    public void Ids_AreUniqueAcrossCatalogs_AndCarryTheirKindPrefix()
    {
        var all = ComponentCatalogs.All.ToList();

        Assert.Equal(all.Count, all.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(all, e => Assert.StartsWith(ComponentCatalogValidator.IdPrefix(e.Kind), e.Id, StringComparison.Ordinal));
        Assert.Same(ComponentCatalogs.Find("appx-bing-weather"), AppxCatalog.Default.Find("APPX-BING-WEATHER "));
    }

    [Fact]
    public void ProtectedEntries_AreDangerous_AndWildcardFamiliesListSamplesThatBelongToThem()
    {
        var protectedEntries = ComponentCatalogs.All.Where(e => e.Protected).ToList();

        Assert.Contains(protectedEntries, e => e.Id == "appx-store");
        Assert.Contains(protectedEntries, e => e.Id == "appx-framework-vclibs");
        Assert.Contains(protectedEntries, e => e.Id == "package-servicing-stack");
        Assert.All(protectedEntries, e => Assert.Equal(RiskLevel.Dangerous, e.Risk));
        Assert.All(
            protectedEntries.Where(e => e.NamePatterns.Any(Wildcard.HasWildcards)),
            e => Assert.All(e.Samples, s => Assert.True(CatalogMatcher.SampleBelongsTo(e, s), $"{e.Id} : {s}")));
    }

    [Fact]
    public void FrenchTextsArePresent_AndAccentsAreUsed()
    {
        var all = ComponentCatalogs.All.ToList();

        Assert.All(all, e =>
        {
            Assert.False(string.IsNullOrWhiteSpace(e.Name));
            Assert.False(string.IsNullOrWhiteSpace(e.Description));
            Assert.False(string.IsNullOrWhiteSpace(e.Category));
        });
        Assert.Contains(all, e => e.Description!.Contains('é'));
        Assert.Equal("Météo", AppxCatalog.Default.Find("appx-bing-weather")!.Name);
    }

    [Fact]
    public void WingetDependencies_AreFlagged()
    {
        Assert.True(AppxCatalog.Default.Find("appx-app-installer")!.RequiredByWinget);
        Assert.True(AppxCatalog.Default.Find("appx-winget-source")!.RequiredByWinget);
        Assert.False(AppxCatalog.Default.Find("appx-bing-weather")!.RequiredByWinget);
    }

    [Fact]
    public void ForBuild_FiltersByMinAndMaxBuild()
    {
        var windows10 = AppxCatalog.Default.ForBuild(19045).Select(e => e.Id).ToList();
        var windows11 = AppxCatalog.Default.ForBuild(26100).Select(e => e.Id).ToList();

        Assert.Contains("appx-xbox-app", windows10);
        Assert.DoesNotContain("appx-gaming-app", windows10);
        Assert.Contains("appx-gaming-app", windows11);
        Assert.DoesNotContain("appx-paint-3d", windows11);
        Assert.Equal(AppxCatalog.Default.Entries.Count, AppxCatalog.Default.ForBuild(null).Count);
    }

    /// <summary>Contenu d'une image 25H2 d'origine : WMIC y est installé ; PowerShell 2.0 et la fonctionnalité d'Internet Explorer n'existent plus.</summary>
    [Theory]
    [InlineData("capability-wmic", true, true)]
    [InlineData("capability-snipping-tool-legacy", true, true)]
    [InlineData("feature-powershell-v2", true, false)]
    [InlineData("feature-internet-explorer-optional", true, false)]
    public void BuildLimits_FollowTheContentOf25H2(string id, bool in26100, bool in26200)
    {
        var entry = ComponentCatalogs.Find(id)!;

        Assert.Equal((in26100, in26200), (entry.AppliesToBuild(26100), entry.AppliesToBuild(26200)));
    }

    [Fact]
    public void FindByName_PrefersExactNames_ThenFamilies()
    {
        Assert.Equal("appx-pc-manager", AppxCatalog.Default.FindByName("microsoft.microsoftpcmanager")!.Id);
        Assert.Equal("appx-framework-vclibs", AppxCatalog.Default.FindByName("Microsoft.VCLibs.140.00")!.Id);
        Assert.Null(AppxCatalog.Default.FindByName("Contoso.Unknown"));
        Assert.Null(AppxCatalog.Default.FindByName("  "));
    }

    [Fact]
    public void CapabilityPresetPatterns_CoverEveryVersionAndLanguage()
    {
        var entry = CapabilityCatalog.Default.Find("capability-steps-recorder")!;

        Assert.Equal(["App.StepsRecorder~*"], entry.PresetPatterns);
        Assert.Equal("OpenSSH.Server~~~~0.0.1.0", CapabilityCatalog.Default.Find("capability-openssh-server")!.Identity);
    }

    [Fact]
    public void FromJson_RejectsUnsupportedSchemaVersion()
    {
        var error = Assert.Throws<InvalidDataException>(() => AppxCatalog.FromJson("""{ "schemaVersion": 2, "appx": [] }"""));

        Assert.Contains("version de schéma 2", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FromJson_RejectsMissingListAndInvalidJson()
    {
        Assert.Throws<InvalidDataException>(() => FeatureCatalog.FromJson("""{ "schemaVersion": 1 }"""));
        Assert.Throws<InvalidDataException>(() => PackageCatalog.FromJson("{ not json"));
    }

    [Fact]
    public void FromJson_LoadsAValidCustomCatalog()
    {
        var catalog = CapabilityCatalog.FromJson("""
            {
              "schemaVersion": 1,
              "capabilities": [
                { "id": "capability-test", "name": "Test", "description": "Capacité de test.", "category": "Tests", "capabilityName": "Test.Capability" }
              ]
            }
            """);

        Assert.Equal("Test.Capability", Assert.Single(catalog.Entries).PrimaryName);
    }

    [Fact]
    public void Validator_ReportsEveryProblemOfABadEntry()
    {
        var entries = new ComponentCatalogEntry[]
        {
            new AppxCatalogEntry { Id = "appx-ok", Name = "OK", Description = "d", Category = "c", PackageName = "Contoso.App" },
            new AppxCatalogEntry { Id = "appx-ok", Name = "Doublon", Description = "d", Category = "c", PackageName = "Contoso.Other" },
            new AppxCatalogEntry { Id = "Bad_Id", Name = "", Description = "d", Category = "c", PackageName = "Contoso App" },
            new AppxCatalogEntry { Id = "appx-protected", Name = "P", Description = "d", Category = "c", PackageName = "Contoso.Family.*", Protected = true },
            new AppxCatalogEntry { Id = "appx-same-name", Name = "S", Description = "d", Category = "c", PackageName = "contoso.app" },
            new AppxCatalogEntry { Id = "appx-builds", Name = "B", Description = "d", Category = "c", PackageName = "Contoso.Builds", MinBuild = 26100, MaxBuild = 22000 },
        };

        var problems = ComponentCatalogValidator.Validate(entries, ComponentKind.Appx);

        Assert.Contains(problems, p => p.StartsWith("appx-ok : identifiant en double", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Bad_Id : identifiant invalide", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Bad_Id : nom manquant", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Bad_Id : nom « Contoso App » invalide", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("doit avoir le risque", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("doit fournir des exemples", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("déjà utilisé par appx-ok", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("build minimale (26100) supérieure", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => new AppxCatalog(entries.OfType<AppxCatalogEntry>()));
    }

    [Fact]
    public void Validator_ChecksCapabilityAndFeatureSpecificRules()
    {
        var capabilities = new ComponentCatalogEntry[]
        {
            new CapabilityCatalogEntry { Id = "capability-a", Name = "A", Description = "d", Category = "c", CapabilityName = "A.Cap", Identity = "B.Cap~~~~0.0.1.0" },
            new CapabilityCatalogEntry { Id = "capability-b", Name = "B", Description = "d", Category = "c", CapabilityName = "B.Cap~~~~0.0.1.0", CanAdd = false, CanRemove = false },
        };
        var features = new ComponentCatalogEntry[]
        {
            new FeatureCatalogEntry { Id = "feature-a", Name = "A", Description = "d", Category = "c", FeatureName = "Feature*", CanDisable = false },
        };

        var capabilityProblems = ComponentCatalogValidator.Validate(capabilities, ComponentKind.Capability);
        var featureProblems = ComponentCatalogValidator.Validate(features, ComponentKind.Feature);

        Assert.Contains(capabilityProblems, p => p.StartsWith("capability-a : identité « B.Cap~~~~0.0.1.0 » incohérente", StringComparison.Ordinal));
        Assert.Contains(capabilityProblems, p => p.StartsWith("capability-b : nom « B.Cap~~~~0.0.1.0 » invalide", StringComparison.Ordinal));
        Assert.Contains(capabilityProblems, p => p.StartsWith("capability-b : la capacité doit pouvoir", StringComparison.Ordinal));
        Assert.Contains(featureProblems, p => p.StartsWith("feature-a : nom « Feature* » invalide", StringComparison.Ordinal));
        Assert.Contains(featureProblems, p => p.StartsWith("feature-a : la fonctionnalité doit pouvoir", StringComparison.Ordinal));
    }

    [Fact]
    public void Validator_RejectsEntriesOfAnotherKind()
    {
        var problems = ComponentCatalogValidator.Validate(
            [new FeatureCatalogEntry { Id = "appx-feature", Name = "F", Description = "d", Category = "c", FeatureName = "F" }],
            ComponentKind.Appx);

        Assert.Contains(problems, p => p.Contains("entrée de type Feature dans un catalogue Appx", StringComparison.Ordinal));
    }
}
