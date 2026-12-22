using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services.Registry;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.App.Tests.ViewModels.Registry;

public class TweaksViewModelTests
{
    private const string Telemetry = "privacy.disable-telemetry";
    private const string HideSearch = "shell.hide-taskbar-search";
    private const string SearchIcon = "shell.taskbar-search-icon";
    private const string ConsumerFeatures = "consumer.disable-consumer-features";

    private static ChecklistItem Item(TweaksViewModel page, string id) =>
        page.Checklist.Find(id) ?? throw new InvalidOperationException("Réglage absent de la liste : " + id);

    [Fact]
    public void ThePageListsTheWholeCatalogWithoutTouchingThePreset()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();

        Assert.Equal(TweakCatalog.Default.Entries.Count, page.Checklist.TotalCount);
        Assert.Equal(0, page.Checklist.CheckedCount);
        Assert.True(page.Checklist.HasCategories);
        Assert.All(page.Checklist.AllItems, i => Assert.False(string.IsNullOrWhiteSpace(i.Description)));
        Assert.False(host.Session.IsDirty);
        Assert.Empty(host.Session.Preset.Registry.Tweaks);
    }

    [Fact]
    public void CheckingAndUncheckingWritesThePreset()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();

        Item(page, Telemetry).IsChecked = true;
        Assert.Equal([Telemetry], host.Session.Preset.Registry.Tweaks);
        Assert.True(host.Session.IsDirty);

        host.Session.IsDirty = false;
        Item(page, Telemetry).IsChecked = false;
        Assert.Empty(host.Session.Preset.Registry.Tweaks);
        Assert.True(host.Session.IsDirty);
    }

    [Fact]
    public void ThePageFollowsAReplacedPreset()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        Item(page, Telemetry).IsChecked = true;

        var preset = new Preset();
        preset.Registry.Tweaks.AddRange([" Shell.Show-File-Extensions ", "ai.disable-copilot"]);
        host.Session.LoadPreset(preset, null);

        Assert.False(Item(page, Telemetry).IsChecked);
        Assert.True(Item(page, "shell.show-file-extensions").IsChecked);
        Assert.True(Item(page, "ai.disable-copilot").IsChecked);
        Assert.Equal(2, page.Checklist.CheckedCount);
        Assert.False(host.Session.IsDirty);

        // Décocher retire l'identifiant quelle que soit sa graphie.
        Item(page, "shell.show-file-extensions").IsChecked = false;
        Assert.Equal(["ai.disable-copilot"], preset.Registry.Tweaks);
    }

    [Fact]
    public void UnknownIdentifiersAreShownAndCanBeRemoved()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        var preset = new Preset();
        preset.Registry.Tweaks.AddRange(["privacy.typo", Telemetry]);
        host.Session.LoadPreset(preset, null);

        var unknown = Item(page, "privacy.typo");
        Assert.True(unknown.IsChecked);
        Assert.True(unknown.IsAvailable);
        Assert.Equal(TweaksViewModel.UnknownCategory, unknown.Category);
        Assert.Contains("Inconnu", unknown.StatusNote);

        page.Checklist.SelectedItem = unknown;
        Assert.NotNull(page.Details);
        Assert.NotEmpty(page.Details.Warnings);
        Assert.Empty(page.Details.Sections);

        unknown.IsChecked = false;
        Assert.Equal([Telemetry], preset.Registry.Tweaks);
    }

    [Fact]
    public void TweaksThatDoNotApplyToTheEditionAreGreyedWithTheReason()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        Assert.False(page.HasTarget);
        Assert.True(Item(page, ConsumerFeatures).IsAvailable);
        Assert.Contains("Entreprise", Item(page, ConsumerFeatures).StatusNote);

        host.Session.SelectedEdition = RegistryTestData.Windows11Pro();

        Assert.True(page.HasTarget);
        Assert.Contains("build 26100", page.TargetText);
        Assert.False(Item(page, ConsumerFeatures).IsAvailable);
        Assert.Contains("Entreprise, Éducation", Item(page, ConsumerFeatures).StatusNote);
        Assert.False(Item(page, "shell.disable-chat-icon").IsAvailable);
        Assert.Contains("22000 à 22631", Item(page, "shell.disable-chat-icon").StatusNote);
        Assert.True(Item(page, Telemetry).IsAvailable);
        Assert.Null(Item(page, Telemetry).StatusNote);

        // L'image montée l'emporte sur l'édition choisie.
        host.Session.Mounted = RegistryTestData.Mounted(RegistryTestData.Windows11Enterprise(22631));
        Assert.True(Item(page, ConsumerFeatures).IsAvailable);
        Assert.True(Item(page, "shell.disable-chat-icon").IsAvailable);
        Assert.Contains("build 22631", page.TargetText);
    }

    [Fact]
    public void ACheckedTweakThatDoesNotApplyCanStillBeRemoved()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        Item(page, ConsumerFeatures).IsChecked = true;
        host.Session.SelectedEdition = RegistryTestData.Windows11Pro();

        var item = Item(page, ConsumerFeatures);
        page.Checklist.SelectedItem = item;
        Assert.False(item.IsAvailable);
        Assert.NotNull(page.Details?.NotApplicableReason);
        Assert.Contains(ConsumerFeatures, host.Session.Preset.Registry.Tweaks);

        item.IsChecked = false;
        Assert.Empty(host.Session.Preset.Registry.Tweaks);
    }

    [Fact]
    public void RecommendedAddsOnlyWhatAppliesAndKeepsOtherChoices()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        host.Session.SelectedEdition = RegistryTestData.Windows11Pro(19045);
        Item(page, "shell.show-hidden-files").IsChecked = true;

        page.RecommendedCommand.Execute(null);

        var tweaks = host.Session.Preset.Registry.Tweaks;
        Assert.Contains("shell.show-hidden-files", tweaks);
        Assert.Contains(Telemetry, tweaks);
        Assert.DoesNotContain("ai.disable-recall", tweaks); // Windows 11 24H2 et suivants.
        var expected = TweakCatalog.Default.Recommended.Count(e => e.AppliesToBuild(19045));
        Assert.Equal(expected + 1, tweaks.Count);
        Assert.Contains("ne s'appliquent pas", page.StatusMessage);
        Assert.False(page.RecommendedCommand.CanExecute(null));

        Item(page, Telemetry).IsChecked = false;
        Assert.True(page.RecommendedCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(HideSearch, SearchIcon)]
    [InlineData(SearchIcon, HideSearch)]
    public void ConflictingTweaksAreExplainedAndTheOtherCanBeUnchecked(string first, string second)
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        Item(page, first).IsChecked = true;

        Item(page, second).IsChecked = true;

        var question = Assert.Single(host.Dialogs.Messages);
        Assert.Equal("confirm", question.Kind);
        Assert.Contains(Item(page, first).Name, question.Message);
        Assert.Equal([second], host.Session.Preset.Registry.Tweaks);
        Assert.False(Item(page, first).IsChecked);
        Assert.True(Item(page, second).IsChecked);
    }

    [Fact]
    public void RefusingToReplaceAConflictingTweakKeepsTheFirstChoice()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        Item(page, HideSearch).IsChecked = true;
        host.Session.IsDirty = false;
        host.Dialogs.ConfirmAnswer = false;

        Item(page, SearchIcon).IsChecked = true;

        Assert.Equal([HideSearch], host.Session.Preset.Registry.Tweaks);
        Assert.True(Item(page, HideSearch).IsChecked);
        Assert.False(Item(page, SearchIcon).IsChecked);
        Assert.False(host.Session.IsDirty);
    }

    [Fact]
    public void APresetWithConflictingTweaksShowsTheConflict()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        var preset = new Preset();
        preset.Registry.Tweaks.AddRange([HideSearch, SearchIcon]);
        host.Session.LoadPreset(preset, null);

        Assert.Contains("Incompatible", Item(page, HideSearch).StatusNote);
        Assert.Contains("Incompatible", Item(page, SearchIcon).StatusNote);

        Item(page, HideSearch).IsChecked = false;
        Assert.Null(Item(page, SearchIcon).StatusNote);
    }

    [Fact]
    public void RiskyTweaksNeedAConfirmationUnlessDisabled()
    {
        using var host = new TestHost();
        host.Session.Settings.ConfirmRiskyRemovals = true;
        var page = host.Get<TweaksViewModel>();
        var uac = Item(page, "security.disable-uac");
        host.Dialogs.ConfirmAnswer = false;

        uac.IsChecked = true;
        Assert.False(uac.IsChecked);
        Assert.Empty(host.Session.Preset.Registry.Tweaks);
        Assert.Single(host.Dialogs.Messages, m => m.Kind == "confirm" && m.Message.Contains(uac.Name));

        host.Session.Settings.ConfirmRiskyRemovals = false;
        uac.IsChecked = true;
        Assert.Equal(["security.disable-uac"], host.Session.Preset.Registry.Tweaks);
        Assert.Single(host.Dialogs.Messages);
    }

    [Fact]
    public void DetailsListExactlyWhatIsWritten()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        host.Session.SelectedEdition = RegistryTestData.Windows11Enterprise();

        page.Checklist.SelectedItem = Item(page, Telemetry);

        var details = page.Details!;
        Assert.Contains("télémétrie", details.Name);
        Assert.Equal(RiskLevel.Safe, details.Risk);
        Assert.Equal(2, details.Sections.Count);

        // La variante de l'édition visée est présentée en premier.
        Assert.Contains("édition visée", details.Sections[0].Title);
        var line = Assert.Single(Assert.Single(details.Sections[0].Groups).Lines);
        Assert.Equal(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection", line.Key);
        Assert.Equal("AllowTelemetry", line.ValueName);
        Assert.Equal("REG_DWORD = 0", line.Effect);
        Assert.Equal("Ruche SOFTWARE", line.Destination);
        Assert.Equal("REG_DWORD = 1", details.Sections[1].Groups[0].Lines[0].Effect);

        host.Session.SelectedEdition = RegistryTestData.Windows11Pro();
        Assert.Contains("édition visée", page.Details!.Sections[0].Title);
        Assert.Equal("REG_DWORD = 1", page.Details.Sections[0].Groups[0].Lines[0].Effect);
    }

    [Fact]
    public void DetailsWithoutEditionPresentEveryVariantNeutrally()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        page.Checklist.SelectedItem = Item(page, Telemetry);

        Assert.Equal(2, page.Details!.Sections.Count);
        Assert.All(page.Details.Sections, s => Assert.DoesNotContain("visée", s.Title));
        Assert.Contains("n'est pas connue", page.Details.Sections[0].Note);
    }

    [Fact]
    public void DetailsExplainFirstLogonOnlineAndProtectedParts()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();

        page.Checklist.SelectedItem = Item(page, "shell.classic-context-menu");
        Assert.True(page.Details!.HasDeferredPart);
        Assert.Contains(page.Details.Sections[0].Groups, g => g.IsDeferred && g.Destination.Contains("ouverture de session"));

        page.Checklist.SelectedItem = Item(page, "remote.enable-rdp");
        Assert.False(string.IsNullOrWhiteSpace(page.Details!.OnlineScript));
        Assert.Contains("Professionnel", page.Details.Limits);

        page.Checklist.SelectedItem = Item(page, "shell.hide-widgets-button");
        Assert.Contains(page.Details!.Warnings, w => w.Contains("UCPD"));

        page.Checklist.SelectedItem = Item(page, HideSearch);
        Assert.Contains(page.Details!.Warnings, w => w.Contains("Incompatible"));
    }

    [Fact]
    public void TargetWarningsComeFromThePresetValidator()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        host.Session.SelectedEdition = RegistryTestData.Windows11Pro(26200);

        Assert.Contains("n'est plus fiable", Item(page, "oobe.bypass-nro").StatusNote);

        // La mise en garde du catalogue et celle du validateur disent la même chose pour l'UAC : une seule est affichée.
        page.Checklist.SelectedItem = Item(page, "security.disable-uac");
        Assert.Single(page.Details!.Warnings, w => !w.StartsWith("Incompatible avec", StringComparison.Ordinal));
    }

    [Fact]
    public void TheButtonLeadsToTheSourcePage()
    {
        using var host = new TestHost();
        string? target = null;
        host.Messenger.Register<NavigateToPageNamedRequest>(this, (_, m) => target = m.PageTypeName);
        host.Get<TweaksViewModel>().GoToSourceCommand.Execute(null);
        Assert.Equal("SourceViewModel", target);
    }

    [Fact]
    public void SearchFindsATweakByRegistryValueName()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        page.Checklist.SearchText = "allowtelemetry";
        Assert.Contains(page.Checklist.Items, i => i.Id == Telemetry);
        Assert.True(page.Checklist.Items.Count < 10);
    }
}

public class CatalogTextTests
{
    [Theory]
    [InlineData("Réf. R01. La valeur 0 n'est respectée que sur Entreprise.", "La valeur 0 n'est respectée que sur Entreprise.")]
    [InlineData("Réf. R53, R54 et R55. Windows 10 et 11.", "Windows 10 et 11.")]
    [InlineData("Réf. R50 (Windows 11) et R52 (Windows 10). Préféré au masquage du bouton.", "Préféré au masquage du bouton.")]
    [InlineData("Réf. R56 (0 = masqué, 1 = icône, 2 = zone, valeur par défaut).", "0 = masqué, 1 = icône, 2 = zone, valeur par défaut.")]
    [InlineData("Réf. Tableau 5. Sans risque une fois l'application Cartes supprimée (A12).", "Sans risque une fois l'application Cartes supprimée.")]
    [InlineData("Réf. R25.", null)]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    [InlineData("Sans renvoi.", "Sans renvoi.")]
    public void InternalReferencesAreRemoved(string? notes, string? expected) => Assert.Equal(expected, CatalogText.WithoutReferences(notes));

    [Fact]
    public void NoCatalogNoteKeepsAReference()
    {
        var notes = TweakCatalog.Default.Entries.Select(e => e.Notes).Concat(ServiceCatalog.Default.Entries.Select(e => e.Notes));
        Assert.All(notes, n => Assert.DoesNotContain("Réf.", CatalogText.WithoutReferences(n) ?? string.Empty));
    }
}
