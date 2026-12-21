using System.Text.Json;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.App.Tests.ViewModels;

public sealed class MainViewModelTests : IDisposable
{
    private readonly TestHost _host = new();
    private readonly string _directory = Directory.CreateTempSubdirectory("ntlike-tests-").FullName;

    public void Dispose()
    {
        _host.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void AllPagesResolveWithTitlesAndGlyphs()
    {
        var main = _host.Main;

        Assert.NotEmpty(main.Pages);
        Assert.All(main.Pages, page =>
        {
            Assert.False(string.IsNullOrWhiteSpace(page.Title));
            Assert.False(string.IsNullOrWhiteSpace(page.Glyph));
        });
        Assert.Equal(ServiceRegistration.DiscoverPageTypes().Count, main.Pages.Count);
        Assert.IsType<HomeViewModel>(main.SelectedPage);
    }

    [Fact]
    public void PageTitlesAreUnique()
    {
        var duplicates = _host.Main.Pages.GroupBy(p => p.Title).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.Empty(duplicates);
    }

    [Fact]
    public void GroupsFollowEnumOrder()
    {
        var groups = _host.Main.Groups.Select(g => g.Group).ToList();
        Assert.Equal(groups.OrderBy(g => g), groups);
    }

    [Fact]
    public void NavigateMessageSelectsPage()
    {
        var main = _host.Main;
        var target = main.Pages.Last();

        _host.Messenger.Send(new NavigateToPageRequest(target.GetType()));

        Assert.Same(target, main.SelectedPage);
    }

    [Fact]
    public void NamedNavigateMessageSelectsPageAndIgnoresUnknownNames()
    {
        var main = _host.Main;
        var target = main.Pages.Last();
        main.SelectedPage = main.Pages.First();

        _host.Messenger.Send(new NavigateToPageNamedRequest(target.GetType().Name));
        Assert.Same(target, main.SelectedPage);

        _host.Messenger.Send(new NavigateToPageNamedRequest("PageInexistanteViewModel"));
        Assert.Same(target, main.SelectedPage);
    }

    [Fact]
    public void ServiceModulesAreDiscoveredAndValid()
    {
        // Toute classe [AppServiceModule] doit exposer Register(IServiceCollection) : la découverte échoue sinon.
        var modules = ServiceRegistration.DiscoverServiceModules();
        Assert.All(modules, m => Assert.True(m.IsStatic && m.ReturnType == typeof(void)));
    }

    [Fact]
    public void OpenPresetMessageLoadsFile()
    {
        var main = _host.Main;
        var path = Path.Combine(_directory, "demo.ntlike.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new Preset { Name = "Démo" }, NtlikeJson.Options));

        _host.Messenger.Send(new OpenPresetRequest(path));

        Assert.Equal("Démo", _host.Session.Preset.Name);
        Assert.Equal(path, _host.Session.PresetPath);
        Assert.False(_host.Session.IsDirty);
        Assert.Contains("Démo", main.WindowTitle, StringComparison.Ordinal);
        Assert.Equal(path, _host.Session.Settings.RecentPresets[0]);
    }

    [Fact]
    public void OpenPresetWithInvalidJsonShowsError()
    {
        var main = _host.Main;
        var path = Path.Combine(_directory, "broken.json");
        File.WriteAllText(path, "{ not json");

        main.OpenPresetFile(path);

        Assert.Contains(_host.Dialogs.Messages, m => m.Kind == "error");
        Assert.Null(_host.Session.PresetPath);
    }

    [Fact]
    public void SavePresetAsWritesFileAndClearsDirtyFlag()
    {
        var main = _host.Main;
        var path = Path.Combine(_directory, "saved.ntlike.json");
        _host.Session.Preset.Name = "Enregistré";
        _host.Session.MarkDirty();
        _host.Dialogs.FilesToSave.Enqueue(path);

        main.SavePresetAsCommand.Execute(null);

        Assert.True(File.Exists(path));
        Assert.False(_host.Session.IsDirty);
        var reloaded = JsonSerializer.Deserialize<Preset>(File.ReadAllText(path), NtlikeJson.Options);
        Assert.Equal("Enregistré", reloaded?.Name);
        Assert.NotNull(reloaded?.ModifiedAt);
    }

    [Fact]
    public void NewPresetAsksBeforeDiscardingChanges()
    {
        var main = _host.Main;
        _host.Session.Preset.Name = "Modifié";
        _host.Session.MarkDirty();
        _host.Dialogs.ConfirmAnswer = false;

        main.NewPresetCommand.Execute(null);

        Assert.Equal("Modifié", _host.Session.Preset.Name);
        Assert.Contains(_host.Dialogs.Messages, m => m.Kind == "confirm");
    }

    [Fact]
    public void CopyLogUsesClipboard()
    {
        var main = _host.Main;
        main.Log.Info("bonjour");

        main.CopyLogCommand.Execute(null);

        Assert.Contains("bonjour", _host.Clipboard.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void HomeQuickStepsNavigateOnlyToExistingPages()
    {
        var home = _host.Get<HomeViewModel>();
        Assert.Equal(6, home.QuickSteps.Count);
        Assert.All(home.QuickSteps.Where(s => s.IsAvailable), step =>
            Assert.True(typeof(PageViewModel).IsAssignableFrom(step.PageType)));
    }

    [Fact]
    public void ClearRecentPersistsSettings()
    {
        var store = _host.Get<IAppSettingsStore>();
        _host.Session.Settings.AddRecentPreset(@"C:\presets\a.ntlike.json");
        var home = _host.Get<HomeViewModel>();

        home.ClearRecentCommand.Execute(null);

        Assert.Empty(store.Load().RecentPresets);
        Assert.Empty(home.RecentPresets);
    }
}
