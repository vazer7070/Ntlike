using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;

namespace Ntlike.App.Tests.ViewModels.Source;

public sealed class HomeViewModelTests : IDisposable
{
    private const string Iso = @"D:\ISO\Win11.iso";
    private const string PresetFile = @"D:\Presets\Postes.ntlike.json";

    private readonly SourceTestBench _bench = new();
    private readonly List<string> _requests = [];
    private readonly HomeViewModel _home;

    public HomeViewModelTests()
    {
        _bench.Host.Messenger.Register<OpenSourceRequest>(this, (_, m) => _requests.Add("image " + m.Path));
        _bench.Host.Messenger.Register<OpenPresetRequest>(this, (_, m) => _requests.Add("preset " + m.Path));
        _bench.Host.Messenger.Register<NavigateToPageNamedRequest>(this, (_, m) => _requests.Add("page " + m.PageTypeName));
        _home = _bench.Host.Get<HomeViewModel>();
    }

    public void Dispose() => _bench.Dispose();

    [Fact]
    public void AnImageIsOpenedDroppedOrDownloaded()
    {
        _home.OpenSourceFileCommand.Execute(null);
        _home.OpenSourceFolderCommand.Execute(null);
        Assert.Empty(_requests);

        _bench.Dialogs.FilesToOpen.Enqueue(Iso);
        _home.OpenSourceFileCommand.Execute(null);
        _bench.Dialogs.FoldersToOpen.Enqueue(@"D:\Support");
        _home.OpenSourceFolderCommand.Execute(null);
        _home.Drop([@"D:\install2.swm", @"D:\install.swm"]);
        _home.Drop([Iso, PresetFile]);
        _home.Drop([]);
        _home.DownloadCommand.Execute(null);

        Assert.Equal(["image " + Iso, @"image D:\Support", @"image D:\install.swm", "preset " + PresetFile, "page DownloadViewModel"], _requests);
    }

    [Fact]
    public void RecentFilesAreOpenedOrForgotten() => UiThread.Run(async () =>
    {
        var settings = _bench.Session.Settings;
        settings.AddRecentSource(Iso);
        settings.AddRecentPreset(PresetFile);
        await _home.OnActivatedAsync();

        var source = Assert.Single(_home.RecentSources);
        var preset = Assert.Single(_home.RecentPresets);
        Assert.Equal(("Win11.iso", @"D:\ISO"), (source.Name, source.Folder));
        Assert.Equal(("Postes", @"D:\Presets"), (preset.Name, preset.Folder));

        _home.OpenRecentCommand.Execute(source);
        _home.OpenRecentCommand.Execute(preset);
        _home.OpenRecentCommand.Execute(null);
        Assert.Equal(["image " + Iso, "preset " + PresetFile], _requests);

        _home.RemoveRecentCommand.Execute(preset);
        Assert.Empty(_home.RecentPresets);
        Assert.Empty(_bench.Host.Get<IAppSettingsStore>().Load().RecentPresets);
        Assert.Same(source, Assert.Single(_home.RecentSources));
    });

    [Fact]
    public void PresetsAreCreatedFromHere()
    {
        _bench.Session.Preset.Name = "Ancien";
        _home.NewPresetCommand.Execute(null);
        Assert.NotEqual("Ancien", _bench.Session.Preset.Name);

        _home.NewPresetFromTemplateCommand.Execute(null);
        Assert.NotEmpty(_bench.PresetDialogs.OfferedTemplates);
    }

    [Fact]
    public void ADroppedSetIsReducedToTheFileToOpen()
    {
        Assert.Null(SourceClassifier.PickDropped([]));
        Assert.Equal(PresetFile, SourceClassifier.PickDropped(["a.iso", PresetFile]));
        Assert.Equal("a.iso", SourceClassifier.PickDropped(["b.iso", "a.iso"]));
    }
}
