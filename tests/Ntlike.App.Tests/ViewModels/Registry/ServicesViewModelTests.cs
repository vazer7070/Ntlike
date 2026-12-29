using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Registry;
using Ntlike.Core.Catalog;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Registry;

public class ServicesViewModelTests
{
    private static TestHost CreateHost(params ImageServiceInfo[] services)
    {
        var inventory = new FakeImageInventory();
        inventory.Services.AddRange(services);
        return new TestHost(s => s.AddSingleton<IImageInventory>(inventory));
    }

    private static ServiceRow Row(ServicesViewModel page, string name) =>
        page.AllRows.Single(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static void Choose(ServiceRow row, ServiceStartMode? mode) => row.SelectedMode = row.Modes.Single(m => m.Value == mode);

    private static (string Name, ServiceStartMode Mode)[] Changes(TestHost host) =>
        host.Session.Preset.Services.Changes.Select(c => (c.Name, c.StartMode)).ToArray();

    private static List<string> Removals(TestHost host) => host.Session.Preset.Services.Remove;

    private static async Task<ServicesViewModel> ShowMountedAsync(TestHost host)
    {
        host.Session.Mounted = RegistryTestData.Mounted(RegistryTestData.Windows11Pro());
        var page = host.Get<ServicesViewModel>();
        await page.OnActivatedAsync();
        return page;
    }

    // ----- Modes -----

    [Fact]
    public void WithoutImageThePageListsTheCatalog()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        page.Filter = ServiceFilter.All;

        Assert.Equal(ServiceCatalog.Default.Entries.Count, page.Rows.Count);
        Assert.All(page.Rows, r => Assert.False(r.IsChosen));
        var telemetry = Row(page, "DiagTrack");
        Assert.Contains("télémétrie", telemetry.DisplayName);
        Assert.Equal("Automatique", telemetry.CurrentLabel);
        Assert.Equal("Désactivé", telemetry.SuggestedLabel);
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
        Assert.Contains("1 modifiés", page.Summary);

        Choose(row, ServiceStartMode.AutomaticDelayed);
        Assert.Equal([("MapsBroker", ServiceStartMode.AutomaticDelayed)], Changes(host));

        Choose(row, null);
        Assert.Empty(Changes(host));
        Assert.False(row.IsChosen);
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
            new ServiceChange { Name = "ContosoAgent", StartMode = ServiceStartMode.Automatic },
            new ServiceChange { Name = "DiagTrack", StartMode = ServiceStartMode.Disabled },
        ]);
        preset.Services.Remove.Add("ContosoSync");
        preset.Additions.Services.Add(new ServiceAddition { Name = "ContosoNew", CommandLine = @"C:\Contoso\new.exe" });
        host.Session.LoadPreset(preset, null);

        // Doublon : la dernière modification l'emporte, comme à la planification.
        var row = Row(page, "DiagTrack");
        Assert.Equal(ServiceStartMode.Disabled, row.Mode);
        Assert.NotNull(row.Warning);
        Assert.Equal(ServiceStartMode.Automatic, Row(page, "ContosoAgent").Mode);
        Assert.True(Row(page, "ContosoSync").IsRemoved);
        Assert.Equal("ContosoNew", Assert.Single(page.Additions).Name);
        Assert.False(host.Session.IsDirty);

        // Un nouveau choix ne laisse qu'une seule entrée, à la place de la première.
        Choose(row, ServiceStartMode.Automatic);
        Assert.Equal([("DiagTrack", ServiceStartMode.Automatic), ("ContosoAgent", ServiceStartMode.Automatic)], Changes(host));
        Assert.Null(row.Warning);

        host.Session.LoadPreset(new Preset(), null);
        Assert.DoesNotContain(page.AllRows, r => r.IsChosen || r.Name.StartsWith("Contoso", StringComparison.Ordinal));
        Assert.Empty(page.Additions);
    }

    [Fact]
    public void SensitiveServicesAreConfirmedOnlyOnRequest()
    {
        using var host = new TestHost();
        host.Session.Settings.ConfirmRiskyRemovals = true;
        var page = host.Get<ServicesViewModel>();
        var row = Row(page, "wuauserv");
        host.Dialogs.ConfirmAnswer = false;
        var notified = 0;
        row.PropertyChanged += (_, _) => notified++;

        Choose(row, ServiceStartMode.Disabled);
        row.IsRemoved = true;
        Assert.Empty(Changes(host));
        Assert.Empty(Removals(host));
        Assert.True(notified > 1, "Les choix affichés doivent revenir à leur état précédent.");
        Assert.False(host.Session.IsDirty);
        Assert.Equal(2, host.Dialogs.Messages.Count(m => m.Kind == "confirm" && m.Message.Contains("wuauserv", StringComparison.Ordinal)));

        // Un autre mode ne casse rien : pas de question.
        Choose(row, ServiceStartMode.Automatic);
        Assert.Equal(2, host.Dialogs.Messages.Count);

        host.Session.Settings.ConfirmRiskyRemovals = false;
        Choose(row, ServiceStartMode.Disabled);
        row.IsRemoved = true;
        Assert.Equal(2, host.Dialogs.Messages.Count);
        Assert.Equal([("wuauserv", ServiceStartMode.Disabled)], Changes(host));
        Assert.Equal(["wuauserv"], Removals(host));
    }

    [Fact]
    public void DefaultModesFollowTheTargetEdition()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        Assert.Equal("Désactivé", Row(page, "RemoteRegistry").CurrentLabel);

        host.Session.SelectedEdition = RegistryTestData.WindowsServer2022();
        Assert.Equal("Automatique", Row(page, "RemoteRegistry").CurrentLabel);

        host.Session.Mounted = RegistryTestData.Mounted(RegistryTestData.Windows11Pro());
        Assert.Equal("Désactivé", Row(page, "RemoteRegistry").CurrentLabel);
    }

    [Fact]
    public void SuggestionsApplyOnlyToSafeUntouchedServices()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        Choose(Row(page, "DiagTrack"), ServiceStartMode.Manual);
        Assert.True(page.ApplySuggestionsCommand.CanExecute(null));

        page.ApplySuggestionsCommand.Execute(null);

        Assert.Equal(ServiceStartMode.Manual, Row(page, "DiagTrack").Mode);
        Assert.Equal(ServiceStartMode.Disabled, Row(page, "MapsBroker").Mode);
        Assert.All(page.AllRows.Where(r => r.IsChosen && r.Name != "DiagTrack"), r =>
        {
            Assert.Equal(RiskLevel.Safe, r.Risk);
            Assert.Equal(r.Entry!.SuggestedStartMode, r.Mode);
        });
        Assert.Null(Row(page, "WinDefend").Mode);
        Assert.False(page.ApplySuggestionsCommand.CanExecute(null));
        Assert.Empty(host.Dialogs.Messages);
    }

    [Fact]
    public void CommandsActOnTheWholeSelection()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        Assert.False(page.DisableCommand.CanExecute(null));
        Assert.False(page.RemoveCommand.CanExecute(null));
        page.Selection = [Row(page, "DiagTrack"), Row(page, "MapsBroker")];
        Assert.False(page.ResetCommand.CanExecute(null));

        page.DisableCommand.Execute(null);
        page.RemoveCommand.Execute(null);
        Assert.Equal([("DiagTrack", ServiceStartMode.Disabled), ("MapsBroker", ServiceStartMode.Disabled)], Changes(host));
        Assert.Equal(["DiagTrack", "MapsBroker"], Removals(host));

        page.ResetCommand.Execute(null);
        Assert.Empty(Changes(host));
        Assert.Empty(Removals(host));
        Assert.False(page.ResetCommand.CanExecute(null));
    }

    [Fact]
    public void AnUnknownServiceIsAddedByItsName()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        Assert.False(page.AddServiceCommand.CanExecute(null));
        foreach (var refused in new[] { "diagtrack", @"HKLM\SYSTEM\Contoso", "Contoso*" })
        {
            page.SearchText = refused;
            Assert.False(page.AddServiceCommand.CanExecute(null), refused);
        }

        page.SearchText = " ContosoAgent ";
        page.AddServiceCommand.Execute(null);

        Assert.Equal([("ContosoAgent", ServiceStartMode.Disabled)], Changes(host));
        Assert.Empty(page.SearchText);
        Assert.Equal("ContosoAgent", page.SelectedRow?.Name);

        // Il reste dans la liste même sans modification, pour en choisir une autre.
        Choose(page.SelectedRow!, null);
        Assert.Contains(page.AllRows, r => r.Name == "ContosoAgent");
        Assert.Empty(Changes(host));
    }

    [Fact]
    public void InvalidEntriesOfAPresetAreShownAndRemovable()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        var preset = new Preset();
        preset.Services.Changes.AddRange([new ServiceChange { Name = string.Empty }, new ServiceChange { Name = @"a\b" }]);
        host.Session.LoadPreset(preset, null);
        page.Filter = ServiceFilter.Modified;

        Assert.Equal(2, page.Rows.Count);
        Assert.All(page.Rows, r => Assert.NotNull(r.Warning));
        page.Selection = page.Rows.ToList();
        page.ResetCommand.Execute(null);
        Assert.Empty(preset.Services.Changes);
    }

    [Fact]
    public void WarningsThatDependOnOtherPagesAreRefreshedWhenThePageIsShown()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        Choose(Row(page, "SessionEnv"), ServiceStartMode.Disabled);
        var before = Row(page, "SessionEnv").Warning;

        host.Session.Preset.Registry.Tweaks.Add("remote.enable-rdp");
        page.OnActivatedAsync();
        Assert.NotEqual(before, Row(page, "SessionEnv").Warning);
    }

    // ----- Suppressions -----

    [Fact]
    public void RemovalsAreWrittenByNameOrByPattern()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        Row(page, "DiagTrack").IsRemoved = true;
        Assert.Equal(["DiagTrack"], Removals(host));
        Assert.Contains("DiagTrack", page.Patterns.Items);
        Row(page, "DiagTrack").IsRemoved = false;
        Assert.Empty(Removals(host));

        page.Patterns.NewItem = "Xbl*";
        page.Patterns.AddCommand.Execute(null);
        Assert.Equal(["Xbl*"], Removals(host));
        Assert.True(host.Session.IsDirty);
        var row = Row(page, "XblAuthManager");
        Assert.True(row.IsRemoved);
        Assert.Contains("Xbl*", row.RemovalToolTip);
        Assert.True(Row(page, "XblGameSave").IsRemoved);

        // Conserver un service visé par un motif n'enlève pas les autres de la suppression.
        row.IsRemoved = false;
        Assert.Equal(["Xbl*", "!XblAuthManager"], Removals(host));
        Assert.False(row.IsRemoved);
        Assert.True(Row(page, "XblGameSave").IsRemoved);

        row.IsRemoved = true;
        Assert.Equal(["Xbl*"], Removals(host));
    }

    [Fact]
    public void ALargeExceptionIsReducedToTheServicesItStillProtects()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        Removals(host).AddRange(["Xbl*", "!Xbl*"]);
        host.Session.LoadPreset(host.Session.Preset, null);
        Assert.False(Row(page, "XblGameSave").IsRemoved);

        Row(page, "XblGameSave").IsRemoved = true;

        Assert.True(Row(page, "XblGameSave").IsRemoved);
        Assert.False(Row(page, "XblAuthManager").IsRemoved);
    }

    // ----- Ensembles -----

    [Fact]
    public void LesServicesDesEnsemblesSontMontresAvecLeurSort()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        host.Session.Preset.Components.RemoveBundles.AddRange(["telemetry", "gaming"]);
        page.OnActivatedAsync();

        var removed = Row(page, "DiagTrack");
        var disabled = Row(page, "dmwappushservice");
        Assert.True(removed.IsRemoved);
        Assert.Equal("Supprimé : Télémétrie et commentaires", removed.Choice);
        Assert.False(disabled.IsRemoved);
        Assert.Equal("Désactivé : Télémétrie et commentaires", disabled.Choice);

        // Tous les services des ensembles, même hors catalogue, comptés et filtrés.
        page.Filter = ServiceFilter.Modified;
        var expected = BundleCatalog.Default.Find("telemetry")!.RemoveServices.Concat(BundleCatalog.Default.Find("gaming")!.RemoveServices).ToList();
        Assert.Equal(expected.Append("dmwappushservice").Order(StringComparer.OrdinalIgnoreCase), page.Rows.Select(r => r.Name).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal($"{expected.Count + 1} affichés, 1 modifiés, {expected.Count} supprimés", page.Summary);
        Assert.False(host.Session.IsDirty);
    }

    [Fact]
    public void ConserverProtegeDesEnsembles()
    {
        using var host = new TestHost();
        host.Session.Preset.Components.RemoveBundles.Add("telemetry");
        var page = host.Get<ServicesViewModel>();
        page.Selection = [Row(page, "DiagTrack"), Row(page, "dmwappushservice")];

        page.KeepCommand.Execute(null);

        Assert.Equal(["!DiagTrack", "!dmwappushservice"], Removals(host));
        Assert.All(page.Selection, r => Assert.Equal((false, true, "Conservé"), (r.IsRemoved, r.IsKept, r.Choice)));
        var plan = BundleExpansion.Apply(host.Session.Preset);
        Assert.Empty(plan.Services.Changes);

        page.ResetCommand.Execute(null);
        Assert.Empty(Removals(host));
        Assert.True(Row(page, "DiagTrack").IsRemoved);

        // Décocher la case conserve aussi le service.
        Row(page, "DiagTrack").IsRemoved = false;
        Assert.Equal(["!DiagTrack"], Removals(host));
    }

    [Fact]
    public void UnServiceDemarreParLePresetEchappeAuxEnsembles()
    {
        using var host = new TestHost();
        host.Session.Preset.Components.RemoveBundles.Add("telemetry");
        var page = host.Get<ServicesViewModel>();
        var row = Row(page, "DiagTrack");

        Choose(row, ServiceStartMode.Manual);
        Assert.False(row.IsRemoved);
        Assert.Null(row.Choice);
        Choose(Row(page, "dmwappushservice"), ServiceStartMode.Automatic);
        Assert.Null(Row(page, "dmwappushservice").Choice);

        row.IsRemoved = true;
        Assert.Equal(["DiagTrack"], Removals(host));
        row.IsRemoved = false;
        Assert.Empty(Removals(host));

        Choose(row, ServiceStartMode.Disabled);
        Assert.True(row.IsRemoved);
    }

    [Fact]
    public void UnEnsembleNeChoisitQueLesServicesDeLImage() => UiThread.Run(async () =>
    {
        using var host = CreateHost(
            new ImageServiceInfo("DiagTrack") { StartMode = ServiceStartMode.Automatic },
            new ImageServiceInfo("ContosoAgent") { StartMode = ServiceStartMode.Automatic, Dependencies = ["DiagTrack"] });
        host.Session.Preset.Components.RemoveBundles.Add("telemetry");
        var page = await ShowMountedAsync(host);
        page.Filter = ServiceFilter.Modified;

        Assert.Equal("DiagTrack", Assert.Single(page.Rows).Name);
        Assert.Equal("1 affichés, 0 modifiés, 1 supprimés", page.Summary);
        Assert.Contains("ContosoAgent", page.Rows[0].Warning);
    });

    // ----- Services de l'image -----

    [Fact]
    public void TheServicesOfTheImageAreShownWithTheirMode() => UiThread.Run(async () =>
    {
        using var host = CreateHost(
            new ImageServiceInfo("DiagTrack") { DisplayName = "Télémétrie", StartMode = ServiceStartMode.Manual, ImagePath = @"%SystemRoot%\System32\svchost.exe -k utcsvc" },
            new ImageServiceInfo("ContosoAgent") { DisplayName = "Agent Contoso", StartMode = ServiceStartMode.Automatic, Account = "LocalSystem", ImagePath = @"C:\Contoso\agent.exe" },
            new ImageServiceInfo("contosoflt") { StartMode = ServiceStartMode.Boot, IsDriver = true });
        var page = await ShowMountedAsync(host);

        Assert.Equal(["ContosoAgent", "DiagTrack"], page.Rows.Select(r => r.Name).Order(StringComparer.Ordinal));
        Assert.Equal("Manuel", Row(page, "DiagTrack").CurrentLabel);
        Assert.Contains("Mode d'origine : Automatique", Row(page, "DiagTrack").ToolTip);
        var custom = Row(page, "ContosoAgent");
        Assert.Equal("Agent Contoso", custom.DisplayName);
        Assert.Contains("LocalSystem", custom.ToolTip);
        Assert.Contains(@"C:\Contoso\agent.exe", custom.ToolTip);

        Choose(Row(page, "DiagTrack"), ServiceStartMode.Manual);
        Choose(custom, ServiceStartMode.Disabled);
        page.Filter = ServiceFilter.Modified;
        Assert.Equal(2, page.Rows.Count);
        page.Filter = ServiceFilter.Different;
        Assert.Equal("ContosoAgent", Assert.Single(page.Rows).Name);
        host.Session.LoadPreset(new Preset(), null);

        page.Filter = ServiceFilter.Drivers;
        Assert.Equal("contosoflt", Assert.Single(page.Rows).Name);
        Assert.Equal(RiskLevel.Risky, page.Rows[0].Risk);
        page.Filter = ServiceFilter.Missing;
        Assert.Contains(Row(page, "MapsBroker"), page.Rows);
        Assert.DoesNotContain(Row(page, "DiagTrack"), page.Rows);

        // Les services de l'image disparaissent avec elle.
        host.Session.Mounted = null;
        Assert.DoesNotContain(page.AllRows, r => r.Name == "ContosoAgent");
        Assert.False(host.Session.IsDirty);
    });

    [Fact]
    public void ServicesThatWillNoLongerStartAreNamed() => UiThread.Run(async () =>
    {
        using var host = CreateHost(
            new ImageServiceInfo("ContosoBase") { StartMode = ServiceStartMode.Automatic },
            new ImageServiceInfo("ContosoAgent") { StartMode = ServiceStartMode.Automatic, Dependencies = ["ContosoBase"] },
            new ImageServiceInfo("ContosoOld") { StartMode = ServiceStartMode.Disabled, Dependencies = ["contosobase"] });
        var page = await ShowMountedAsync(host);
        var row = Row(page, "ContosoBase");
        Assert.Contains("Requis par : ContosoAgent, ContosoOld", row.ToolTip);
        Assert.Contains("Dépend de : ContosoBase", Row(page, "ContosoAgent").ToolTip);
        Assert.Null(row.Warning);

        row.IsRemoved = true;
        Assert.Contains("ContosoAgent", row.Warning);
        Assert.DoesNotContain("ContosoOld", row.Warning);

        Choose(Row(page, "ContosoAgent"), ServiceStartMode.Disabled);
        Assert.Null(row.Warning);
    });

    [Fact]
    public void SuggestionsIgnoreWhatTheImageDoesNotNeed() => UiThread.Run(async () =>
    {
        using var host = CreateHost(
            new ImageServiceInfo("DiagTrack") { StartMode = ServiceStartMode.Automatic },
            new ImageServiceInfo("MapsBroker") { StartMode = ServiceStartMode.Disabled });
        var page = await ShowMountedAsync(host);

        page.ApplySuggestionsCommand.Execute(null);

        // MapsBroker est déjà désactivé dans l'image ; les autres services du catalogue n'y sont pas.
        Assert.Equal([("DiagTrack", ServiceStartMode.Disabled)], Changes(host));
    });

    [Fact]
    public void UnreadableServicesAreReportedAndTheCatalogStaysUsable() => UiThread.Run(async () =>
    {
        var inventory = new FakeImageInventory { FailNext = new IOException("Ruche verrouillée.") };
        using var host = new TestHost(s => s.AddSingleton<IImageInventory>(inventory));
        var page = await ShowMountedAsync(host);

        Assert.Contains("Ruche verrouillée", page.Error);
        Assert.False(page.IsBusy);
        Assert.Contains(Row(page, "DiagTrack"), page.Rows);
        Assert.Empty(host.Dialogs.Messages);
    });

    // ----- Création -----

    [Fact]
    public void AServiceIsCreatedWithEveryField()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();
        Assert.False(page.RemoveAdditionCommand.CanExecute(null));
        page.AddAdditionCommand.Execute(null);
        var row = page.SelectedAddition!;
        Assert.Equal(IssueSeverity.Error, row.Issue?.Severity);

        row.Name = "ContosoAgent";
        row.DisplayName = "Agent Contoso";
        row.Description = "Inventaire";
        row.CommandLine = @"""C:\Program Files\Contoso\agent.exe"" -service";
        row.StartMode = ServiceStartMode.AutomaticDelayed;
        row.Account = ServiceAccount.NetworkService;
        row.DependsOn = "Tcpip; Dnscache";
        row.IsEnabled = false;

        var written = Assert.Single(host.Session.Preset.Additions.Services);
        Assert.Equal("ContosoAgent", written.Name);
        Assert.Equal(("Agent Contoso", "Inventaire"), (written.DisplayName, written.Description));
        Assert.Equal(@"""C:\Program Files\Contoso\agent.exe"" -service", written.CommandLine);
        Assert.Equal((ServiceStartMode.AutomaticDelayed, ServiceAccount.NetworkService, false), (written.StartMode, written.Account, written.Enabled));
        Assert.Equal(["Tcpip", "Dnscache"], written.DependsOn);
        Assert.NotEqual(IssueSeverity.Error, row.Issue?.Severity);
        Assert.True(host.Session.IsDirty);

        page.DuplicateAdditionCommand.Execute(null);
        Assert.NotSame(written, page.SelectedAddition!.Model);
        page.SelectedAddition.Name = "ContosoSync";
        page.SelectedAddition.DependsOn = string.Empty;
        Assert.Equal(["ContosoAgent", "ContosoSync"], host.Session.Preset.Additions.Services.Select(s => s.Name));
        Assert.Equal(2, written.DependsOn.Count);

        page.RemoveAdditionCommand.Execute(null);
        Assert.Same(row, page.SelectedAddition);
        page.RemoveAdditionCommand.Execute(null);
        Assert.Empty(host.Session.Preset.Additions.Services);
        Assert.Null(page.SelectedAddition);
    }

    // ----- Recherche -----

    [Fact]
    public void FiltersCombineTextAndCategory()
    {
        using var host = new TestHost();
        var page = host.Get<ServicesViewModel>();

        page.SearchText = "teletelemetrie";
        Assert.Empty(page.Rows);
        page.SearchText = "TELEMETRIE diagtrack";
        Assert.Equal("DiagTrack", Assert.Single(page.Rows).Name);

        page.SearchText = string.Empty;
        page.SelectedCategory = Row(page, "XblGameSave").Category;
        Assert.All(page.Rows, r => Assert.Equal(page.SelectedCategory, r.Category));

        page.Filter = ServiceFilter.Modified;
        Assert.Empty(page.Rows);
        page.Filter = ServiceFilter.Suggested;
        Assert.All(page.Rows, r => Assert.NotEmpty(r.SuggestedLabel));
    }
}
