using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Catalog;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.App.Tests.ViewModels.Registry;

public class ServicesViewModelTests
{
    private static ServiceRowViewModel Row(ServicesViewModel page, string name) =>
        page.AllRows.Single(r => r.ServiceName.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static void Choose(ServiceRowViewModel row, ServiceStartMode? mode) => row.SelectedMode = row.Modes.Single(m => m.Value == mode);

    private static (string Name, ServiceStartMode Mode)[] Changes(TestHost host) =>
        host.Session.Preset.Services.Changes.Select(c => (c.Name, c.StartMode)).ToArray();

    [Fact]
    public void ThePageListsTheCatalogWithDefaultAndSuggestedModes()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();

        Assert.Equal(ServiceCatalog.Default.Entries.Count, page.Rows.Count);
        Assert.All(page.Rows, r => Assert.Equal("Inchangé", r.SelectedMode?.Label));
        var telemetry = Row(page, "DiagTrack");
        Assert.Contains("télémétrie", telemetry.Name);
        Assert.Contains("Connected User Experiences", telemetry.TechnicalName);
        Assert.Equal("Automatique", telemetry.DefaultLabel);
        Assert.Equal("Désactivé", telemetry.SuggestedLabel);
        Assert.Equal("Conserver", Row(page, "wuauserv").SuggestedLabel);
        Assert.Equal("Inconnu", Row(page, "VSS").DefaultLabel);
        Assert.Contains("Aucun service modifié", page.Summary);
        Assert.False(host.Session.IsDirty);
    }

    [Fact]
    public void ChoosingAModeWritesTheChangeAndUnchangedRemovesIt()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        var row = Row(page, "MapsBroker");

        Choose(row, ServiceStartMode.Disabled);
        Assert.Equal([("MapsBroker", ServiceStartMode.Disabled)], Changes(host));
        Assert.True(host.Session.IsDirty);
        Assert.True(row.IsModified);
        Assert.Contains("Start = 4", row.Effect);
        Assert.Contains("1 service modifié", page.Summary);

        Choose(row, ServiceStartMode.AutomaticDelayed);
        Assert.Equal([("MapsBroker", ServiceStartMode.AutomaticDelayed)], Changes(host));
        Assert.Contains("DelayedAutostart = 1", row.Effect);

        Choose(row, null);
        Assert.Empty(Changes(host));
        Assert.False(row.IsModified);
        Assert.Equal("Aucune modification.", row.Effect);
        Assert.Empty(host.Dialogs.Messages);
    }

    [Fact]
    public void ANullSelectionFromARecycledRowIsIgnored()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        var row = Row(page, "MapsBroker");
        Choose(row, ServiceStartMode.Manual);
        host.Session.IsDirty = false;

        row.SelectedMode = null;

        Assert.Equal(ServiceStartMode.Manual, row.SelectedMode?.Value);
        Assert.Equal([("MapsBroker", ServiceStartMode.Manual)], Changes(host));
        Assert.False(host.Session.IsDirty);
    }

    [Fact]
    public void ThePageFollowsAReplacedPreset()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        var preset = new Preset();
        preset.Services.Changes.AddRange(
        [
            new ServiceChange { Name = " diagtrack ", StartMode = ServiceStartMode.Manual },
            new ServiceChange { Name = "MonService", StartMode = ServiceStartMode.Automatic },
            new ServiceChange { Name = "DiagTrack", StartMode = ServiceStartMode.Disabled },
        ]);
        host.Session.LoadPreset(preset, null);

        // Doublon : la dernière modification l'emporte, comme à la planification.
        var row = Row(page, "DiagTrack");
        Assert.Equal(ServiceStartMode.Disabled, row.Mode);
        Assert.Contains("plusieurs fois", row.Warning);
        Assert.Equal(2, page.ModifiedCount);
        var custom = Row(page, "MonService");
        Assert.True(custom.IsCustom);
        Assert.Equal(ServiceRowViewModel.CustomCategory, custom.Category);
        Assert.Contains(ServiceRowViewModel.CustomCategory, page.Categories);
        Assert.False(host.Session.IsDirty);

        // Un nouveau choix ne laisse qu'une seule entrée, à la place de la première.
        Choose(row, ServiceStartMode.Automatic);
        Assert.Equal([("DiagTrack", ServiceStartMode.Automatic), ("MonService", ServiceStartMode.Automatic)], Changes(host));
        Assert.Null(row.Warning);

        host.Session.LoadPreset(new Preset(), null);
        Assert.Equal(0, page.ModifiedCount);
        Assert.DoesNotContain(page.AllRows, r => r.IsCustom);
        Assert.DoesNotContain(ServiceRowViewModel.CustomCategory, page.Categories);
    }

    [Fact]
    public void SensitiveServicesNeedAConfirmation()
    {
        using var host = new TestHost();
        host.Session.Settings.ConfirmRiskyRemovals = true;
        var page = host.Get<ServicesViewModel>();
        var row = Row(page, "UsoSvc");
        host.Dialogs.ConfirmAnswer = false;
        var notified = 0;
        row.PropertyChanged += (_, e) => notified += e.PropertyName == nameof(row.SelectedMode) ? 1 : 0;

        Choose(row, ServiceStartMode.Disabled);
        Assert.Empty(Changes(host));
        Assert.Equal("Inchangé", row.SelectedMode?.Label);
        Assert.True(notified > 0, "La liste déroulante doit revenir à l'ancien mode.");
        Assert.False(host.Session.IsDirty);
        Assert.Contains(host.Dialogs.Messages, m => m.Kind == "confirm" && m.Message.Contains("UsoSvc"));

        host.Dialogs.ConfirmAnswer = true;
        Choose(row, ServiceStartMode.Disabled);
        Assert.Equal([("UsoSvc", ServiceStartMode.Disabled)], Changes(host));
        Assert.Contains("Windows Update", row.Warning);
    }

    [Fact]
    public void SafeChoicesAndDisabledConfirmationsDoNotAsk()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();

        // Démarrage automatique, ou retour au mode par défaut : rien ne peut casser.
        Choose(Row(page, "wuauserv"), ServiceStartMode.Automatic);
        Choose(Row(page, "wuauserv"), ServiceStartMode.Manual);
        Assert.Empty(host.Dialogs.Messages);

        host.Session.Settings.ConfirmRiskyRemovals = false;
        Choose(Row(page, "wuauserv"), ServiceStartMode.Disabled);
        Assert.Empty(host.Dialogs.Messages);
        Assert.Equal([("wuauserv", ServiceStartMode.Disabled)], Changes(host));
    }

    [Fact]
    public void DefaultModesFollowTheTargetEdition()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        Assert.False(page.HasTarget);
        Assert.Equal("Désactivé", Row(page, "RemoteRegistry").DefaultLabel);

        host.Session.SelectedEdition = RegistryTestData.WindowsServer2022();
        Assert.True(page.HasTarget);
        Assert.Contains("Server 2022", page.TargetText);
        Assert.Equal("Automatique", Row(page, "RemoteRegistry").DefaultLabel);

        host.Session.Mounted = RegistryTestData.Mounted(RegistryTestData.Windows11Pro());
        Assert.Equal("Désactivé", Row(page, "RemoteRegistry").DefaultLabel);
    }

    [Fact]
    public void SuggestionsApplyOnlyToSafeUntouchedServices()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        Choose(Row(page, "DiagTrack"), ServiceStartMode.Manual);
        Assert.True(page.ApplySuggestionsCommand.CanExecute(null));

        page.ApplySuggestionsCommand.Execute(null);

        var expected = ServiceCatalog.Default.Entries
            .Where(e => e.SuggestedStartMode is not null && e.Risk == RiskLevel.Safe && !e.Tags.Contains("opt-in"))
            .ToList();
        Assert.Equal(ServiceStartMode.Manual, Row(page, "DiagTrack").Mode);
        Assert.Equal(expected.Count, page.ModifiedCount);
        Assert.All(expected.Where(e => e.ServiceName != "DiagTrack"), e => Assert.Equal(e.SuggestedStartMode, Row(page, e.ServiceName).Mode));
        Assert.Null(Row(page, "WinDefend").Mode);
        Assert.Null(Row(page, "WerSvc").Mode);
        Assert.False(page.ApplySuggestionsCommand.CanExecute(null));
        Assert.Contains((expected.Count - 1).ToString(), page.StatusMessage);
        Assert.Empty(host.Dialogs.Messages);
    }

    [Fact]
    public void ResetRemovesEveryChangeAfterConfirmation()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        Assert.False(page.ResetAllCommand.CanExecute(null));
        Choose(Row(page, "DiagTrack"), ServiceStartMode.Disabled);
        Choose(Row(page, "MapsBroker"), ServiceStartMode.Disabled);
        Assert.True(page.ResetAllCommand.CanExecute(null));

        host.Dialogs.ConfirmAnswer = false;
        page.ResetAllCommand.Execute(null);
        Assert.Equal(2, page.ModifiedCount);

        host.Dialogs.ConfirmAnswer = true;
        page.ResetAllCommand.Execute(null);
        Assert.Empty(Changes(host));
        Assert.Equal(0, page.ModifiedCount);
        Assert.False(page.ResetAllCommand.CanExecute(null));
    }

    [Fact]
    public void AServiceMissingFromTheCatalogCanBeAddedAndRemoved()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        page.ToggleAddCommand.Execute(null);
        Assert.True(page.IsAdding);
        Assert.False(page.AddServiceCommand.CanExecute(null));

        page.SearchText = "xbox";
        page.NewServiceName = "  ContosoAgent ";
        page.NewServiceMode = page.NewServiceModes.Single(m => m.Value == ServiceStartMode.Manual);
        Assert.Null(page.NewServiceError);
        page.AddServiceCommand.Execute(null);

        Assert.Equal([("ContosoAgent", ServiceStartMode.Manual)], Changes(host));
        Assert.False(page.IsAdding);
        Assert.Equal("ContosoAgent", page.SelectedRow?.ServiceName);
        Assert.Contains(page.SelectedRow!, page.Rows);
        Assert.DoesNotContain(page.SelectedRow!.Modes, m => m.Value is null);

        page.RemoveServiceCommand.Execute(page.SelectedRow);
        Assert.Empty(Changes(host));
        Assert.DoesNotContain(page.AllRows, r => r.IsCustom);
        Assert.Same(page.Rows[^1], page.SelectedRow);

        // Un service du catalogue ne se retire pas de la liste.
        page.RemoveServiceCommand.Execute(Row(page, "DiagTrack"));
        Assert.Equal(ServiceCatalog.Default.Entries.Count, page.AllRows.Count);
    }

    [Theory]
    [InlineData(@"HKLM\SYSTEM\Themes", "Nom invalide")]
    [InlineData("diagtrack", "figure dans le catalogue")]
    public void InvalidOrKnownNamesAreExplained(string name, string message)
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        page.NewServiceName = name;
        Assert.Contains(message, page.NewServiceError);
        Assert.False(page.AddServiceCommand.CanExecute(null));
    }

    [Fact]
    public void InvalidEntriesOfAPresetAreShownAndRemovable()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        var preset = new Preset();
        preset.Services.Changes.AddRange([new ServiceChange { Name = string.Empty }, new ServiceChange { Name = @"a\b" }]);
        host.Session.LoadPreset(preset, null);

        var unnamed = page.AllRows.Single(r => r.IsCustom && r.Name == "(sans nom)");
        Assert.Contains("vide", unnamed.Warning);
        Assert.Contains("invalide", unnamed.Effect);
        var invalid = Row(page, @"a\b");
        Assert.Contains("invalide", invalid.Warning);

        page.RemoveServiceCommand.Execute(unnamed);
        page.RemoveServiceCommand.Execute(invalid);
        Assert.Empty(preset.Services.Changes);
    }

    [Fact]
    public void DriversOfferBootAndSystemModes()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        Assert.Contains(Row(page, "WdBoot").Modes, m => m.Value == ServiceStartMode.Boot);
        Assert.DoesNotContain(Row(page, "DiagTrack").Modes, m => m.Value == ServiceStartMode.Boot);

        var preset = new Preset();
        preset.Services.Changes.Add(new ServiceChange { Name = "DiagTrack", StartMode = ServiceStartMode.Boot });
        host.Session.LoadPreset(preset, null);
        var row = Row(page, "DiagTrack");
        Assert.Equal(ServiceStartMode.Boot, row.SelectedMode?.Value);
        Assert.Contains("réservé aux pilotes", row.Warning);
    }

    [Fact]
    public void WarningsThatDependOnOtherPagesAreRefreshedWhenThePageIsShown()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        host.Session.Settings.ConfirmRiskyRemovals = false;
        Choose(Row(page, "SessionEnv"), ServiceStartMode.Disabled);
        Assert.DoesNotContain("Le Bureau à distance ne fonctionnera pas", Row(page, "SessionEnv").Warning);

        host.Session.Preset.Registry.Tweaks.Add("remote.enable-rdp");
        page.OnActivatedAsync();
        Assert.Contains("Le Bureau à distance ne fonctionnera pas", Row(page, "SessionEnv").Warning);
    }

    [Fact]
    public void FiltersCombineTextCategoryAndModifiedOnly()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();

        page.SearchText = "teletelemetrie";
        Assert.Empty(page.Rows);
        page.SearchText = "TELEMETRIE diagtrack";
        Assert.Equal("DiagTrack", Assert.Single(page.Rows).ServiceName);

        page.ClearFiltersCommand.Execute(null);
        page.SelectedCategory = "Jeux (Xbox)";
        Assert.All(page.Rows, r => Assert.Equal("Jeux (Xbox)", r.Category));
        Assert.Contains("affiché", page.Summary);

        page.ShowModifiedOnly = true;
        Assert.Empty(page.Rows);
        page.ClearFiltersCommand.Execute(null);
        Assert.Equal(page.AllRows.Count, page.Rows.Count);
    }
}
