using Ntlike.App.Services.Downloads;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Integrate;

public sealed class DriverPacksViewModelTests : IDisposable
{
    private readonly string _workspace = Directory.CreateTempSubdirectory("ntlike-packs-").FullName;
    private readonly IntegrateHost _host = new();

    public DriverPacksViewModelTests()
    {
        _host.Session.Settings.WorkspaceRoot = _workspace;
        _host.Host.UpdateCatalog.Contents[FakeDriverPackCatalog.Archive] = FakeDriverPackCatalog.Zip();
    }

    private FakeDriverPackCatalog Catalog => _host.Host.DriverPacks;

    private DownloadQueue Queue => _host.Host.Get<DownloadQueue>();

    private List<DriverPackReference> Packs => _host.Session.Preset.Drivers.Packs;

    public void Dispose()
    {
        _host.Dispose();
        TestFolder.Delete(_workspace);
    }

    private async Task<DriverPacksViewModel> OpenAsync(int? build = 26100)
    {
        if (build is { } number)
        {
            _host.WithEdition(build: number);
        }

        var page = _host.Page<DriversViewModel>();
        page.InspectionDelay = TimeSpan.Zero;
        await page.OnActivatedAsync();
        page.Packs.IsSelected = true;
        await page.Packs.Search.Reading;
        await page.Packs.StoreReading;
        return page.Packs;
    }

    private static DriverPackSystem System(DriverPacksViewModel tab, string label) => tab.Search.Systems.Single(s => s.Label == label);

    [Fact]
    public void List_ShowsOnePackPerModel_ForTheImage() => UiThread.Run(async () =>
    {
        var tab = await OpenAsync();
        Assert.Equal("Windows 11 24H2 (image)", tab.Search.System!.Label);
        Assert.Equal(
            [("Latitude 5450", "Windows 11", ""), ("OptiPlex 7020", "Windows 11", ""), ("HP EliteBook 840 14 inch G11 Notebook PC", "Windows 11 24H2", ""), ("ThinkPad T14 Gen 5 Type 21ML 21MM", "Windows 11 23H2", "Autre version")],
            tab.Search.Rows.Select(r => (r.Model, r.SystemText!, r.StateText)));
        var first = tab.Search.Rows[0];
        Assert.Equal(("Dell", "A05", "15/09/2026", "2,7 Go"), (first.Manufacturer, first.Version, first.DateText, first.SizeText));
        Assert.StartsWith("4 modèles, catalogues du ", tab.Search.Summary);

        tab.Search.System = System(tab, "Tous les systèmes");
        Assert.Equal(7, tab.Search.Rows.Count);
        tab.Search.System = System(tab, "Windows PE 11");
        Assert.Equal("Tous les modèles", Assert.Single(tab.Search.Rows).Model);
        Assert.False(_host.Session.IsDirty);
    });

    [Fact]
    public void ImageOpenedLater_ChoosesItsSystem_ButKeepsAnotherChoice() => UiThread.Run(async () =>
    {
        var tab = await OpenAsync(build: null);
        Assert.Equal("Tous les systèmes", tab.Search.System!.Label);
        _host.WithEdition();
        Assert.Equal("Windows 11 24H2 (image)", tab.Search.System!.Label);
        tab.Search.System = System(tab, "Tous les systèmes");
        _host.WithEdition(build: 22631);
        Assert.Equal("Tous les systèmes", tab.Search.System!.Label);
    });

    [Fact]
    public void Catalogs_AreReadOnlyWhenTheTabOpens_OrOnDemand() => UiThread.Run(async () =>
    {
        var page = _host.Page<DriversViewModel>();
        await page.OnActivatedAsync();
        Assert.Empty(Catalog.Reads);

        var tab = await OpenAsync();
        tab.IsSelected = false;
        tab.IsSelected = true;
        await tab.Search.Reading;
        Assert.Equal([DriverPackRead.Normal], Catalog.Reads);
        await tab.Search.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(DriverPackRead.Refresh, Catalog.Reads[^1]);
    });

    [Fact]
    public void Failure_NamesTheManufacturer_AndKeepsTheOthers() => UiThread.Run(async () =>
    {
        Catalog.Failure = "hpia.hpcloud.hp.com ne répond pas.";
        var tab = await OpenAsync();
        Assert.Equal("Catalogue non lu : HP.", tab.Search.Error);
        Assert.Contains("ne répond pas", tab.Search.ErrorDetails);
        Assert.Equal(["Dell", "Dell", "Lenovo"], tab.Search.Rows.Select(r => r.Manufacturer));
    });

    [Fact]
    public void Search_ByTextIdentifierAndComputer() => UiThread.Run(async () =>
    {
        var tab = await OpenAsync();
        tab.Search.SearchText = "8c27";
        Assert.StartsWith("HP EliteBook", Assert.Single(tab.Search.Rows).Model);
        Assert.Same(tab.Search.Rows[0], tab.Search.SelectedRow);

        tab.Search.SearchText = "introuvable";
        Assert.Empty(tab.Search.Rows);
        Assert.Equal("Aucun pack", tab.Search.EmptyText);

        await tab.Search.ShowThisComputerCommand.ExecuteAsync(null);
        Assert.Equal("ThinkPad T14 Gen 5", tab.Search.SearchText);
        Assert.StartsWith("ThinkPad T14", Assert.Single(tab.Search.Rows).Model);

        // Le pack Windows PE du constructeur accompagne ses modèles.
        tab.Search.SearchText = "latitude";
        tab.Search.System = System(tab, "Tous les systèmes");
        Assert.Equal(["Latitude 5450", "Tous les modèles"], tab.Search.Rows.Select(r => r.Model));

        Catalog.Computer = null;
        await tab.Search.ShowThisComputerCommand.ExecuteAsync(null);
        Assert.Equal("Modèle de cet ordinateur introuvable.", tab.Search.Error);
    });

    [Fact]
    public void AddChecked_WritesThePresetAndDownloads() => UiThread.Run(async () =>
    {
        Catalog.Packs[0] = Catalog.Packs[0] with { Size = _host.Host.UpdateCatalog.Contents[FakeDriverPackCatalog.Archive].LongLength };
        var start = new TaskCompletionSource();
        _host.Host.UpdateCatalog.BeforeTransfer = token => start.Task.WaitAsync(token);
        var tab = await OpenAsync();
        Assert.False(tab.AddCheckedCommand.CanExecute(null));
        tab.Search.Rows[0].IsChecked = true;
        Assert.True(tab.AddCheckedCommand.CanExecute(null));
        tab.AddCheckedCommand.Execute(null);

        // Une version exacte suit l'image : le preset n'en impose pas.
        var pack = Assert.Single(Packs);
        Assert.Equal(("Dell", "Latitude 5450", null, ImageTargets.Install), (pack.Manufacturer, pack.Model, pack.OsVersion, pack.Targets));
        Assert.Equal(["0CB1", "0CB2"], pack.Identifiers);
        Assert.True(_host.Session.IsDirty);
        Assert.Equal("Dell Latitude 5450, Windows 11", Assert.Single(tab.Downloads).Title);

        start.SetResult();
        await Queue.WhenIdleAsync();
        await tab.StoreReading;
        Assert.Empty(tab.Downloads);
        Assert.True(tab.Search.Rows[0].IsStored);
        Assert.Equal("Dans le preset", tab.Search.Rows[0].StateText);
        Assert.NotNull(DriverPackStore.Find(DriverPackStore.DefaultRoot(_workspace), Catalog.Packs[0]));

        // Une seconde fois : ni ligne, ni téléchargement de plus.
        tab.Search.Rows[0].IsChecked = true;
        tab.AddCheckedCommand.Execute(null);
        Assert.Single(Packs);
        Assert.Empty(tab.Downloads);
        tab.RemoveCommand.Execute(null);
        Assert.Empty(Packs);
        Assert.Equal("Téléchargé", tab.Search.Rows[0].StateText);
    });

    [Fact]
    public void ClosestVersion_AndWinPE_AreWrittenInThePreset() => UiThread.Run(async () =>
    {
        _host.Host.UpdateCatalog.BeforeTransfer = static token => Task.Delay(Timeout.Infinite, token);
        var tab = await OpenAsync();
        tab.Search.Rows.Single(r => r.Manufacturer == "Lenovo").IsChecked = true;
        tab.AddCheckedCommand.Execute(null);
        tab.Search.System = System(tab, "Windows PE 11");
        tab.Search.Rows[0].IsChecked = true;
        tab.AddCheckedCommand.Execute(null);

        Assert.Equal(["11 23H2", "PE 11"], Packs.Select(p => p.OsVersion));
        Assert.Equal(ImageTargets.All & ~ImageTargets.Install, Packs[1].Targets);
        Assert.Equal(["Lenovo ThinkPad T14 Gen 5 Type 21ML 21MM", "Dell"], tab.Items.Select(i => i.Name));
        Assert.Equal(["Windows 11 23H2", "Windows PE 11"], tab.Items.Select(i => i.SystemText));
        Assert.DoesNotContain(tab.Items[1].Issues.Items, i => i.Severity == IssueSeverity.Error);

        foreach (var download in tab.Downloads.ToList())
        {
            tab.CancelDownloadCommand.Execute(download);
        }

        await Queue.WhenIdleAsync();
        Assert.Empty(tab.Downloads);
    });

    [Fact]
    public void FreeEntry_IsCheckedThenAdded() => UiThread.Run(async () =>
    {
        var tab = await OpenAsync(build: null);
        var free = tab.Search.Free;
        Assert.False(free.AddCommand.CanExecute(null));
        (free.Manufacturer, free.Model, free.Address) = ("Fujitsu", "Lifebook U7413", "http://pilotes.test/u7413.zip");
        free.AddCommand.Execute(null);
        Assert.NotNull(free.Error);
        Assert.Empty(Packs);

        free.Address = "https://pilotes.test/" + FakeDriverPackCatalog.Archive;
        Assert.Null(free.Error);
        free.AddCommand.Execute(null);
        Assert.Equal(("Fujitsu", "Lifebook U7413"), (Packs[0].Manufacturer, Packs[0].Model));
        Assert.Empty(free.Address);
        await Queue.WhenIdleAsync();
        await tab.StoreReading;
        Assert.True(Directory.Exists(Path.Combine(_workspace, "Drivers", "Fujitsu", "Lifebook U7413")));
    });

    [Fact]
    public void FreeEntry_AtTheAddressOfAStoredPack_IsNotDownloadedAgain() => UiThread.Run(async () =>
    {
        Catalog.Packs[0] = Catalog.Packs[0] with { Size = _host.Host.UpdateCatalog.Contents[FakeDriverPackCatalog.Archive].LongLength };
        var tab = await OpenAsync();
        tab.Search.Rows[0].IsChecked = true;
        tab.AddCheckedCommand.Execute(null);
        await Queue.WhenIdleAsync();
        await tab.StoreReading;

        tab.Search.Free.Address = Catalog.Packs[0].Address;
        tab.Search.Free.AddCommand.Execute(null);

        Assert.Equal(2, Packs.Count);
        Assert.Empty(tab.Downloads);
    });

    [Fact]
    public void EveryPropertyIsEditable_AndReloaded() => UiThread.Run(async () =>
    {
        var tab = await OpenAsync();
        tab.AddEmptyCommand.Execute(null);
        var item = tab.SelectedItem!;
        Assert.Equal(IssueSeverity.Error, item.AttentionSeverity);
        (item.Manufacturer, item.ModelName, item.Identifiers, item.OsVersion) = ("HP", "EliteBook 840", "8c26; 8c27", "11 23H2");
        (item.Address, item.Sha256, item.Latest, item.Enabled) = ("https://pilotes.test/a.cab", new string('a', 64), true, false);
        item.Targets.BootWinPE = true;

        var pack = Assert.Single(Packs);
        Assert.Equal(("HP", "EliteBook 840", "11 23H2", "https://pilotes.test/a.cab", new string('a', 64), true, false),
            (pack.Manufacturer, pack.Model, pack.OsVersion, pack.Address, pack.Sha256, pack.Latest, pack.Enabled));
        Assert.Equal(["8c26", "8c27"], pack.Identifiers);
        Assert.Equal(ImageTargets.Install | ImageTargets.BootWinPE, pack.Targets);
        Assert.Equal("HP EliteBook 840", item.Name);
        Assert.DoesNotContain(item.Issues.Items, i => i.Severity == IssueSeverity.Error);

        var other = new Preset();
        other.Drivers.Packs.Add(new DriverPackReference { Manufacturer = "Dell", Model = "Latitude 5450" });
        _host.Session.LoadPreset(other, IntegrateHost.PresetPath);
        Assert.Equal("Dell Latitude 5450", Assert.Single(tab.Items).Name);
        Assert.Equal("Dans le preset", tab.Search.Rows[0].StateText);
        Assert.False(_host.Session.IsDirty);
    });

    [Fact]
    public void Picker_StartsOnTheModel_AndReturnsTheChoice() => UiThread.Run(async () =>
    {
        _host.WithEdition();
        var picker = _host.Host.Get<DriverPackPickerViewModel>();
        var closed = 0;
        picker.Chosen += (_, _) => closed++;
        await picker.LoadAsync(new DriverPackQuery { Model = "Latitude 5450" }, null);
        Assert.False(picker.Search.IsMultiple);
        Assert.Equal("Latitude 5450", picker.Search.SelectedRow!.Model);
        picker.Latest = true;
        picker.ChooseCommand.Execute(null);
        Assert.Equal(1, closed);
        Assert.Equal(("Latitude 5450", true), (picker.Result!.Model, picker.Result.Latest));

        // Un choix existant est montré avec son système.
        picker = _host.Host.Get<DriverPackPickerViewModel>();
        await picker.LoadAsync(null, new DriverPackReference { Manufacturer = "HP", Model = "EliteBook 840", OsVersion = "11 23H2" });
        Assert.Equal("Windows 11 23H2", picker.Search.System!.Label);
        Assert.Equal("Windows 11 23H2", picker.Search.SelectedRow!.SystemText);
        picker.Search.SearchText = "introuvable";
        Assert.False(picker.ChooseCommand.CanExecute(null));

        // Une adresse libre est aussi un choix.
        picker = _host.Host.Get<DriverPackPickerViewModel>();
        await picker.LoadAsync(null, new DriverPackReference { Manufacturer = "Fujitsu", Model = "U7413", Address = "https://pilotes.test/u.cab" });
        Assert.True(picker.Search.Free.IsOpen);
        picker.Search.Free.AddCommand.Execute(null);
        Assert.Equal("https://pilotes.test/u.cab", picker.Result!.Address);
    });
}
