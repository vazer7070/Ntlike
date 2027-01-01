using System.Text.Json;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels;

public sealed class MainViewModelTests : IDisposable
{
    private readonly TestHost _host = new();
    private readonly string _directory = Directory.CreateTempSubdirectory("ntlike-tests-").FullName;

    public void Dispose()
    {
        _host.Dispose();
        TestFolder.Delete(_directory);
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

    [Theory]
    [InlineData(PresetSystem.Windows)]
    [InlineData(PresetSystem.Linux)]
    public void PageTitlesAndGlyphsAreUnique(PresetSystem system)
    {
        var pages = _host.Main.Pages.Where(p => p.IsFor(system)).ToList();
        Assert.Empty(pages.GroupBy(p => p.Title).Where(g => g.Count() > 1).Select(g => g.Key));
        Assert.Empty(pages.GroupBy(p => p.Glyph).Where(g => g.Count() > 1).Select(g => string.Join(", ", g.Select(p => p.Title))));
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

    /// <summary>Une construction serait interrompue ; la lecture d'une page, elle, s'abandonne sans rien demander.</summary>
    [Theory]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    public void LeavingAsksOnlyForAnOperation(bool isReading, bool answer, bool expected)
    {
        _host.Dialogs.ConfirmAnswer = answer;
        using (_host.Main.Busy.Begin("Travail…", isReading))
        {
            Assert.Equal(expected, _host.Main.ConfirmClose());
        }

        Assert.Equal(isReading ? 0 : 1, _host.Dialogs.Messages.Count);
        Assert.False(_host.Main.Busy.IsWorking);
        Assert.False(_host.Main.Busy.IsBusy);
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
}
