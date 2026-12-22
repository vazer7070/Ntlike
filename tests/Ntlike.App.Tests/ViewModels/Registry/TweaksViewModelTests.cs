using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Messages;
using Ntlike.App.Services.Registry;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Registry;
using Ntlike.Core.Catalog;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.App.Tests.ViewModels.Registry;

public class TweaksViewModelTests
{
    private const string Telemetry = "privacy.disable-telemetry";
    private const string TelemetryKey = @"HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection";
    private const string HideSearch = "shell.hide-taskbar-search";
    private const string SearchIcon = "shell.taskbar-search-icon";
    private const string ConsumerFeatures = "consumer.disable-consumer-features";
    private const string ShowExtensions = "shell.show-file-extensions";

    private static TestHost CreateHost(FakeImageInventory inventory) => new(s => s.AddSingleton<IImageInventory>(inventory));

    private static TweakRow Row(TweaksViewModel page, string id) =>
        page.Find(id) ?? throw new InvalidOperationException("Réglage absent de la liste : " + id);

    private static List<string> Tweaks(TestHost host) => host.Session.Preset.Registry.Tweaks;

    private static List<RegistryOperation> Operations(TestHost host) => host.Session.Preset.Registry.Operations;

    // ----- Choix -----

    [Fact]
    public void ThePageListsTheWholeCatalogWithoutTouchingThePreset()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();

        Assert.Equal(TweakCatalog.Default.Entries.Count, page.AllRows.Count);
        Assert.Equal(page.AllRows.Count, page.Rows.Count);
        Assert.All(page.AllRows, r => Assert.False(string.IsNullOrWhiteSpace(r.ToolTip)));
        Assert.Equal(TweaksViewModel.AllCategories, page.Categories[0]);
        Assert.True(page.Categories.Count > 5);
        Assert.False(host.Session.IsDirty);
        Assert.Empty(Tweaks(host));
    }

    [Fact]
    public void ApplyingAndRemovingWritesThePreset()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();

        Row(page, Telemetry).IsApplied = true;
        Assert.Equal([Telemetry], Tweaks(host));
        Assert.True(host.Session.IsDirty);
        Assert.Contains("1 à appliquer", page.Summary);

        host.Session.IsDirty = false;
        Row(page, Telemetry).IsApplied = false;
        Assert.Empty(Tweaks(host));
        Assert.True(host.Session.IsDirty);
    }

    [Fact]
    public void ARevertedTweakBecomesOperationsThatRestoreWindows()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        var row = Row(page, ShowExtensions);
        Assert.True(row.CanRevert);
        row.IsApplied = true;

        row.IsReverted = true;

        Assert.Empty(Tweaks(host));
        var expected = row.Entry!.GetRevertOperations();
        Assert.Equal(expected.Select(o => (o.Kind, o.Key, o.Name, o.Data)), Operations(host).Select(o => (o.Kind, o.Key, o.Name, o.Data)));
        Assert.True(row is { IsReverted: true, IsApplied: false, IsChosen: true });
        Assert.Contains("1 à désactiver", page.Summary);

        // Le choix se relit dans un preset enregistré : il est reconnu à l'identifiant, pas à un état de la page.
        host.Session.LoadPreset(host.Session.Preset, null);
        Assert.True(Row(page, ShowExtensions).IsReverted);

        Row(page, ShowExtensions).IsApplied = true;
        Assert.Empty(Operations(host));
        Assert.Equal([ShowExtensions], Tweaks(host));
    }

    [Fact]
    public void CommandsActOnTheWholeSelection()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        Assert.False(page.ApplyCommand.CanExecute(null));
        Assert.False(page.RevertCommand.CanExecute(null));
        page.Selection = [Row(page, Telemetry), Row(page, ShowExtensions)];
        Assert.False(page.ResetCommand.CanExecute(null));

        page.ApplyCommand.Execute(null);
        Assert.Equal([Telemetry, ShowExtensions], Tweaks(host));
        Assert.True(page.ResetCommand.CanExecute(null));

        page.ToggleSelectionCommand.Execute(null);
        Assert.Empty(Tweaks(host));
        page.ToggleSelectionCommand.Execute(null);
        Assert.Equal(2, Tweaks(host).Count);

        page.RevertCommand.Execute(null);
        Assert.Empty(Tweaks(host));
        Assert.All(page.Selection, r => Assert.True(r.IsReverted));

        page.ResetCommand.Execute(null);
        Assert.Empty(Operations(host));
        Assert.False(page.ResetCommand.CanExecute(null));
    }

    [Fact]
    public void ThePageFollowsAReplacedPreset()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        Row(page, Telemetry).IsApplied = true;

        var preset = new Preset();
        preset.Registry.Tweaks.AddRange([" Shell.Show-File-Extensions ", "ai.disable-copilot"]);
        host.Session.LoadPreset(preset, null);

        Assert.False(Row(page, Telemetry).IsApplied);
        Assert.True(Row(page, ShowExtensions).IsApplied);
        Assert.True(Row(page, "ai.disable-copilot").IsApplied);
        Assert.False(host.Session.IsDirty);

        // Le retrait ne dépend pas de la graphie de l'identifiant.
        Row(page, ShowExtensions).IsApplied = false;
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

        var unknown = Row(page, "privacy.typo");
        Assert.True(unknown.IsApplied);
        Assert.False(unknown.CanRevert);
        Assert.Contains(unknown, page.Rows);
        Assert.Contains(unknown.Category, page.Categories);
        Assert.NotNull(unknown.Warning);
        page.SelectedRow = unknown;
        Assert.Empty(page.Details!.Lines);
        Assert.False(page.CopyToRegistryCommand.CanExecute(null));

        unknown.IsApplied = false;
        Assert.Equal([Telemetry], preset.Registry.Tweaks);
    }

    [Fact]
    public void RecommendedAddsOnlyWhatAppliesAndKeepsOtherChoices()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        host.Session.SelectedEdition = RegistryTestData.Windows11Pro(19045);
        Row(page, ShowExtensions).IsReverted = true;

        page.RecommendedCommand.Execute(null);

        Assert.True(Row(page, ShowExtensions).IsReverted);
        Assert.Contains(Telemetry, Tweaks(host));
        Assert.DoesNotContain("ai.disable-recall", Tweaks(host)); // Windows 11 24H2 et suivants.
        Assert.All(Tweaks(host), id => Assert.True(Row(page, id) is { IsApplicable: true, Entry.Recommended: true }, id));
        Assert.False(page.RecommendedCommand.CanExecute(null));

        Row(page, Telemetry).IsApplied = false;
        Assert.True(page.RecommendedCommand.CanExecute(null));
    }

    [Fact]
    public void ConflictingTweaksAreAllowedWithAWarning()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        Row(page, HideSearch).IsApplied = true;
        var before = Row(page, HideSearch).Warning;

        Row(page, SearchIcon).IsApplied = true;

        Assert.Empty(host.Dialogs.Messages);
        Assert.Equal([HideSearch, SearchIcon], Tweaks(host));
        Assert.Contains(Row(page, SearchIcon).Name, Row(page, HideSearch).Warning);
        Assert.Contains(Row(page, HideSearch).Name, Row(page, SearchIcon).Warning);

        Row(page, SearchIcon).IsApplied = false;
        Assert.Equal(before, Row(page, HideSearch).Warning);
    }

    [Fact]
    public void RiskyTweaksAreConfirmedOnlyOnRequest()
    {
        using var host = new TestHost();
        host.Session.Settings.ConfirmRiskyRemovals = true;
        var page = host.Get<TweaksViewModel>();
        var uac = Row(page, "security.disable-uac");
        host.Dialogs.ConfirmAnswer = false;
        var notified = false;
        uac.PropertyChanged += (_, _) => notified = true;

        uac.IsApplied = true;
        Assert.False(uac.IsApplied);
        Assert.True(notified, "La case doit revenir à son état précédent.");
        Assert.Empty(Tweaks(host));
        Assert.Contains(uac.Name, Assert.Single(host.Dialogs.Messages).Message);

        host.Session.Settings.ConfirmRiskyRemovals = false;
        uac.IsApplied = true;
        Assert.Equal(["security.disable-uac"], Tweaks(host));
        Assert.Single(host.Dialogs.Messages);
    }

    // ----- Édition visée -----

    [Fact]
    public void TweaksThatDoNotApplyToTheEditionAreHiddenButStayAvailable()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        Assert.True(Row(page, ConsumerFeatures).IsApplicable);

        host.Session.SelectedEdition = RegistryTestData.Windows11Pro();
        Assert.False(Row(page, ConsumerFeatures).IsApplicable);
        Assert.DoesNotContain(Row(page, ConsumerFeatures), page.Rows);
        Assert.DoesNotContain(Row(page, "shell.disable-chat-icon"), page.Rows);
        Assert.Contains(Row(page, Telemetry), page.Rows);

        page.Filter = TweakFilter.All;
        Assert.Contains(Row(page, ConsumerFeatures), page.Rows);
        Assert.Contains("Entreprise", Row(page, ConsumerFeatures).Warning);
        Assert.Contains("22631", Row(page, "shell.disable-chat-icon").Warning);

        // Le choix reste libre : la même application sert à plusieurs éditions.
        Row(page, ConsumerFeatures).IsApplied = true;
        Assert.Contains(ConsumerFeatures, Tweaks(host));
        page.Filter = TweakFilter.Applicable;
        Assert.Contains(Row(page, ConsumerFeatures), page.Rows);

        // L'image montée l'emporte sur l'édition choisie.
        host.Session.Mounted = RegistryTestData.Mounted(RegistryTestData.Windows11Enterprise(22631));
        Assert.True(Row(page, ConsumerFeatures).IsApplicable);
        Assert.True(Row(page, "shell.disable-chat-icon").IsApplicable);
    }

    [Fact]
    public void DetailsListWhatIsWrittenForTheEdition()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        host.Session.SelectedEdition = RegistryTestData.Windows11Enterprise();
        page.SelectedRow = Row(page, Telemetry);

        var line = Assert.Single(page.Details!.Lines);
        Assert.Equal(TelemetryKey, line.Preview.Key);
        Assert.Equal("AllowTelemetry", line.Preview.ValueName);
        Assert.Equal("0", line.Data);
        Assert.False(line.IsCustom);

        host.Session.SelectedEdition = RegistryTestData.Windows11Pro();
        Assert.Equal("1", Assert.Single(page.Details!.Lines).Data);
    }

    [Fact]
    public void DetailsShowOnlineAndFirstLogonParts()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();

        page.SelectedRow = Row(page, "shell.classic-context-menu");
        Assert.Contains(page.Details!.Lines, l => l.Preview.IsDeferred);
        Assert.Null(page.Details.OnlineScript);

        page.SelectedRow = Row(page, "remote.enable-rdp");
        Assert.False(string.IsNullOrWhiteSpace(page.Details!.OnlineScript));

        page.SelectedRow = Row(page, "shell.hide-widgets-button");
        Assert.Contains(page.Details!.Warnings, w => w.Message.Contains("UCPD", StringComparison.Ordinal));
    }

    [Fact]
    public void TargetWarningsComeFromThePresetValidator()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        host.Session.SelectedEdition = RegistryTestData.Windows11Pro(26200);
        var row = Row(page, "oobe.bypass-nro");
        Assert.Contains("26200", row.Warning);
        page.SelectedRow = row;
        Assert.Contains(page.Details!.Warnings, w => !w.Message.Contains("26200", StringComparison.Ordinal) && w.Detail!.Contains("26200", StringComparison.Ordinal));
    }

    // ----- Valeurs -----

    [Fact]
    public void AValueCanBeCustomized()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();
        host.Session.SelectedEdition = RegistryTestData.Windows11Pro();
        page.SelectedRow = Row(page, Telemetry);
        var line = page.Details!.Lines[0];

        line.Data = "3";

        // Écrite après le réglage, elle l'emporte ; le réglage est appliqué du même coup.
        Assert.Equal([Telemetry], Tweaks(host));
        var operation = Assert.Single(Operations(host));
        Assert.Equal((TelemetryKey, "AllowTelemetry", RegistryValueType.DWord, "3"), (operation.Key, operation.Name, operation.Type, operation.Data));
        Assert.True(line.IsCustom);
        Assert.True(page.SelectedRow!.IsApplied);

        line.Data = "trois";
        Assert.NotNull(line.Error);
        Assert.Equal("3", operation.Data);

        host.Session.LoadPreset(host.Session.Preset, null);
        Assert.Equal("3", page.Details!.Lines[0].Data);

        // La valeur du catalogue retire la personnalisation, le réglage reste.
        page.Details.Lines[0].Data = "1";
        Assert.Empty(Operations(host));
        Assert.Equal([Telemetry], Tweaks(host));

        page.Details.Lines[0].Data = "2";
        page.SelectedRow!.IsApplied = false;
        Assert.Empty(Operations(host));
    }

    [Fact]
    public void ATweakCanBeCopiedToTheRegistryPage()
    {
        using var host = new TestHost();
        string? destination = null;
        host.Messenger.Register<NavigateToPageNamedRequest>(this, (_, m) => destination = m.PageTypeName);
        var page = host.Get<TweaksViewModel>();
        host.Session.SelectedEdition = RegistryTestData.Windows11Pro();
        page.SelectedRow = Row(page, Telemetry);
        page.Details!.Lines[0].Data = "3";

        page.CopyToRegistryCommand.Execute(null);

        Assert.Empty(Tweaks(host));
        var operation = Assert.Single(Operations(host));
        Assert.Equal(("AllowTelemetry", "3"), (operation.Name, operation.Data));
        Assert.False(Row(page, Telemetry).IsChosen);
        Assert.Equal("RegistryViewModel", destination);

        // La copie est indépendante du catalogue.
        operation.Data = "0";
        Assert.Equal("1", page.Details!.Lines[0].Operation.Data);

        // La partie exécutée sur le poste n'a pas d'équivalent en opérations : elle n'est pas perdue.
        page.SelectedRow = Row(page, "remote.enable-rdp");
        page.CopyToRegistryCommand.Execute(null);
        Assert.Equal(["remote.enable-rdp"], Tweaks(host));
        Assert.True(Operations(host).Count > 1);
    }

    // ----- État dans l'image -----

    [Fact]
    public async Task TheStateInTheImageIsShown()
    {
        var inventory = new FakeImageInventory().AddKey(TelemetryKey, new OfflineRegistryValue("AllowTelemetry", RegistryValueType.DWord, "1"));
        using var host = CreateHost(inventory);
        host.Session.Mounted = RegistryTestData.Mounted(RegistryTestData.Windows11Pro());
        var page = host.Get<TweaksViewModel>();
        Assert.Empty(inventory.Calls);

        await page.OnActivatedAsync();

        Assert.True(page.HasImageState);
        Assert.False(page.IsBusy);
        Assert.Equal(TweakImageState.Applied, Row(page, Telemetry).ImageState);
        Assert.Equal(TweakImageState.Absent, Row(page, HideSearch).ImageState);
        Assert.Empty(Row(page, HideSearch).ImageLabel);
        page.SelectedRow = Row(page, Telemetry);
        Assert.Contains("1", page.Details!.Lines[0].ImageData);
        page.Filter = TweakFilter.Applied;
        Assert.Contains(Row(page, Telemetry), page.Rows);
        Assert.DoesNotContain(Row(page, HideSearch), page.Rows);

        // Une autre édition écrit une autre donnée : la même image est alors différente.
        host.Session.Mounted = RegistryTestData.Mounted(RegistryTestData.Windows11Enterprise());
        await page.Reading;
        Assert.Equal(TweakImageState.Different, Row(page, Telemetry).ImageState);
        page.Filter = TweakFilter.Different;
        Assert.Contains(Row(page, Telemetry), page.Rows);

        host.Session.Mounted = null;
        await page.Reading;
        Assert.False(page.HasImageState);
        Assert.Equal(TweakImageState.Unknown, Row(page, Telemetry).ImageState);
        Assert.False(host.Session.IsDirty);
    }

    [Fact]
    public async Task AnUnreadableRegistryIsReportedAndThePageStaysUsable()
    {
        var inventory = new FakeImageInventory { FailNext = new IOException("Ruche verrouillée.") };
        using var host = CreateHost(inventory);
        host.Session.Mounted = RegistryTestData.Mounted(RegistryTestData.Windows11Pro());
        var page = host.Get<TweaksViewModel>();
        await page.OnActivatedAsync();

        Assert.Contains("Ruche verrouillée", page.Error);
        Assert.False(page.IsBusy);
        Assert.Empty(host.Dialogs.Messages);
        Row(page, Telemetry).IsApplied = true;
        Assert.Equal([Telemetry], Tweaks(host));

        await page.OnActivatedAsync();
        Assert.Null(page.Error);
    }

    [Fact]
    public async Task LeavingThePageStopsTheReading()
    {
        var inventory = new FakeImageInventory { Delay = TimeSpan.FromMinutes(5) };
        using var host = CreateHost(inventory);
        host.Session.Mounted = RegistryTestData.Mounted(RegistryTestData.Windows11Pro());
        var page = host.Get<TweaksViewModel>();
        var activation = page.OnActivatedAsync();
        Assert.True(page.IsBusy);

        page.OnDeactivated();
        await activation;
        Assert.False(page.IsBusy);
        Assert.Single(inventory.Calls);
        Assert.Null(page.Error);
    }

    // ----- Recherche -----

    [Fact]
    public void FiltersCombine()
    {
        using var host = new TestHost();
        var page = host.Get<TweaksViewModel>();

        page.SearchText = "allowtelemetry";
        Assert.Contains(Row(page, Telemetry), page.Rows);
        Assert.True(page.Rows.Count < 10);
        page.SearchText = "TELEMETRIE allowtelemetry";
        Assert.Contains(Row(page, Telemetry), page.Rows);

        page.SelectedCategory = Row(page, HideSearch).Category;
        Assert.DoesNotContain(Row(page, Telemetry), page.Rows);
        page.SearchText = string.Empty;
        Assert.All(page.Rows, r => Assert.Equal(page.SelectedCategory, r.Category));

        page.SelectedCategory = TweaksViewModel.AllCategories;
        page.SelectedRisk = page.Risks.Single(r => r.Value == RiskLevel.Risky);
        Assert.NotEmpty(page.Rows);
        Assert.All(page.Rows, r => Assert.Equal(RiskLevel.Risky, r.Risk));

        page.SelectedRisk = page.Risks[0];
        page.Filter = TweakFilter.Chosen;
        Assert.Empty(page.Rows);
        Row(page, Telemetry).IsApplied = true;
        Assert.Equal([Row(page, Telemetry)], page.Rows);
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
