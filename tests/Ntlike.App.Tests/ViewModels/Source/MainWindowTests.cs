using System.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Source;

/// <summary>Ajouts du domaine « Source » à la fenêtre principale : modèles, propriétés, avis, montages oubliés et barre d'état.</summary>
public sealed class MainWindowTests : IDisposable
{
    private const string File1 = @"C:\Presets\poste.ntlike.json";

    private readonly FakePresetFileStore _files = new();
    private readonly SourceTestBench _bench;
    private readonly MainViewModel _main;
    private readonly List<string?> _changes = new();

    public MainWindowTests()
    {
        _bench = new SourceTestBench(services => services.AddSingleton<IPresetFileStore>(_files));
        _main = _bench.Host.Main;
        _main.PropertyChanged += (_, e) => _changes.Add(e.PropertyName);
    }

    public void Dispose() => _bench.Dispose();

    private static Preset BrokenPreset()
    {
        var preset = new Preset { Name = "Avec des erreurs" };
        preset.Unattend.Enabled = true;
        preset.Unattend.TimeZone = "Fuseau inexistant";
        preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "nom/interdit" });
        return preset;
    }

    // ----- Preset -----

    [Fact]
    public void CreatesAPresetFromATemplate()
    {
        _bench.PresetDialogs.Template = new PresetTemplateChoice("windows11-pro-allege", "Accueil");

        _main.NewPresetFromTemplateCommand.Execute(null);

        Assert.Equal("Accueil", _main.PresetName);
        Assert.Contains("NTLike — Accueil", _main.WindowTitle, StringComparison.Ordinal);
        Assert.Contains(nameof(MainViewModel.PresetName), _changes);
        Assert.Contains("Non enregistré", _main.PresetToolTip, StringComparison.Ordinal);
    }

    [Fact]
    public void RenamingThePresetUpdatesTheWindow()
    {
        _bench.PresetDialogs.Properties = new PresetProperties("Postes 2026", null, null);

        _main.EditPresetPropertiesCommand.Execute(null);

        Assert.Equal("Postes 2026", _main.PresetName);
        Assert.Equal("NTLike — Postes 2026 *", _main.WindowTitle);
        Assert.Contains(nameof(MainViewModel.PresetName), _changes);
        Assert.Contains(nameof(MainViewModel.WindowTitle), _changes);
    }

    [Fact]
    public void ARecentPresetIsOpenedThroughTheSameChecks()
    {
        _files.OnLoad = _ => new LoadedPreset(new Preset { Name = "Ancien" }, [], 0, WasMigrated: true);

        _bench.Host.Messenger.Send(new OpenPresetRequest(File1));

        Assert.Equal("Ancien", _main.PresetName);
        Assert.Contains(File1, _main.PresetToolTip, StringComparison.Ordinal);
        Assert.Empty(_bench.Dialogs.Messages);
        Assert.True(_bench.Session.IsDirty);
        Assert.Contains("Preset converti", _bench.LogText, StringComparison.Ordinal);
    }

    [Fact]
    public void OpensThePresetOfTheCommandLine()
    {
        var opened = new List<string>();
        _files.OnLoad = path =>
        {
            opened.Add(path);
            return new LoadedPreset(new Preset { Name = "Ligne de commande" }, [], 1, false);
        };

        _main.OpenStartupFile([]);
        _main.OpenStartupFile(["--option", " "]);
        Assert.Empty(opened);

        _main.OpenStartupFile(["--option", "poste.ntlike.json", "autre.ntlike.json"]);
        Assert.Equal([Path.GetFullPath("poste.ntlike.json")], opened);
        Assert.Equal("Ligne de commande", _main.PresetName);
    }

    [Fact]
    public void AWrongStartupPathIsReported()
    {
        _main.OpenStartupFile(["absent\0.json"]);

        Assert.Equal("error", Assert.Single(_bench.Dialogs.Messages).Kind);
        Assert.Null(_bench.Session.PresetPath);
    }

    // ----- Avis de vérification -----

    [Fact]
    public void ShowsTheProblemsOfAnOpenedPreset()
    {
        _files.OnLoad = _ => new LoadedPreset(BrokenPreset(), [], 1, false);

        _main.OpenPresetFile(File1);

        Assert.StartsWith("Preset : ", _main.NoticeText, StringComparison.Ordinal);
        Assert.Equal(IssueSeverity.Error, _main.NoticeSeverity);
        Assert.StartsWith("• ", _main.NoticeDetails, StringComparison.Ordinal);
        Assert.Contains("nom/interdit", _main.NoticeDetails, StringComparison.Ordinal);

        _main.NewPresetCommand.Execute(null);
        Assert.Null(_main.NoticeText);
    }

    [Fact]
    public void ASingleProblemIsShownInFull()
    {
        var preset = new Preset { Name = "Un seul problème" };
        preset.Unattend.Enabled = true;
        preset.Unattend.TimeZone = "Fuseau inexistant";
        _files.OnLoad = _ => new LoadedPreset(preset, [], 1, false);

        _main.OpenPresetFile(File1);

        Assert.Contains("Fuseau inexistant", _main.NoticeText, StringComparison.Ordinal);
        Assert.Equal(IssueSeverity.Warning, _main.NoticeSeverity);
        Assert.Null(_main.NoticeDetails);
    }

    [Fact]
    public void AClosedNoticeOnlyComesBackWhenTheResultChanges()
    {
        _files.OnLoad = _ => new LoadedPreset(BrokenPreset(), [], 1, false);
        _main.OpenPresetFile(File1);

        _main.CloseNoticeCommand.Execute(null);
        Assert.Null(_main.NoticeText);
        _main.SavePresetCommand.Execute(null);
        Assert.Null(_main.NoticeText);

        _bench.Session.Preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "autre/interdit" });
        _main.SavePresetCommand.Execute(null);
        Assert.NotNull(_main.NoticeText);
    }

    [Fact]
    public void TheNoticeStaysAccurateWhenThePageChanges()
    {
        _files.OnLoad = _ => new LoadedPreset(BrokenPreset(), [], 1, false);
        _main.OpenPresetFile(File1);
        Assert.NotNull(_main.NoticeText);

        _bench.Session.Preset.Unattend = new UnattendOptions();
        _main.SelectedPage = _main.Pages.OfType<WorkspaceViewModel>().Single();

        Assert.Null(_main.NoticeText);
    }

    [Fact]
    public void TheDetailsLinkLeadsToTheApplyPageWhenItExists()
    {
        _files.OnLoad = _ => new LoadedPreset(BrokenPreset(), [], 1, false);
        _main.OpenPresetFile(File1);
        var apply = _main.Pages.FirstOrDefault(p => p.GetType().Name == "ApplyViewModel");
        var before = _main.SelectedPage;

        Assert.Equal(apply is not null, _main.CanShowIssues);
        _main.ShowIssuesCommand.Execute(null);

        Assert.Null(_main.NoticeText);
        Assert.Same(apply ?? before, _main.SelectedPage);
    }

    // ----- Montages laissés de côté -----

    [Fact]
    public void StartupReportsTheMountsOfAnInterruptedSession() => UiThread.Run(async () =>
    {
        _bench.Dism.Mounted.Add(new MountedImageInfo { MountDir = @"C:\NTLike\Mount\Install", ImageFile = SourceTestBench.MediaInstallWim, Index = 1, Status = "Needs Remount" });
        _bench.Dism.Mounted.Add(new MountedImageInfo { MountDir = @"D:\MDT\Montage", ImageFile = @"D:\MDT\x.wim", Index = 1, Status = "Ok" });

        await _main.InitializeAsync();
        Assert.Equal("1 ancien montage", _main.LeftoversText);

        _bench.Files.AddFile(SourceTestBench.BrowseDirectory + @"\Windows\System32\config\SOFTWARE");
        await _bench.Host.Get<ImageBrowseService>().FindLeftoversAsync();
        Assert.Equal("2 anciens montages", _main.LeftoversText);

        _main.ShowWorkspaceCommand.Execute(null);
        var page = Assert.IsType<WorkspaceViewModel>(_main.SelectedPage);
        Assert.Equal(3, page.Leftovers.Count);

        _bench.Dism.Mounted.Clear();
        _bench.Files.Delete(SourceTestBench.BrowseDirectory, recurse: true);
        await page.RefreshLeftoversCommand.ExecuteAsync(null);
        Assert.Null(_main.LeftoversText);
        Assert.Empty(page.Leftovers);
    });

    [Fact]
    public void StartupNeverUsesDismWithoutItsRights() => UiThread.Run(async () =>
    {
        _bench.Machine.IsElevated = false;

        await _main.InitializeAsync();

        Assert.Empty(_bench.Dism.Calls);
        Assert.Null(_main.LeftoversText);
    });

    [Fact]
    public void AFailedSearchAtStartupIsOnlyLogged() => UiThread.Run(async () =>
    {
        _bench.Dism.FailNext = new DismException("DISM ne répond pas.", 1, null, string.Empty);

        await _main.InitializeAsync();

        Assert.Empty(_bench.Dialogs.Messages);
        Assert.Contains("DISM ne répond pas.", _bench.LogText);
        Assert.DoesNotContain(_main.Log.Entries, e => e.Level == LogLevel.Error);
    });

    // ----- Barre d'état -----

    [Fact]
    public void TheStatusBarFollowsTheSourceAndTheEditions() => UiThread.Run(async () =>
    {
        Assert.Equal("Aucune source", _main.SourceText);
        _bench.AddMedia();
        var page = _bench.Host.Get<SourceViewModel>();
        page.PathInput = SourceTestBench.MediaFolder;
        await page.LoadCommand.ExecuteAsync(null);

        Assert.Equal("Win11 — Windows 11 Professionnel", _main.SourceText);
        Assert.Equal($"{SourceTestBench.MediaFolder}\nWindows 11 Professionnel", _main.SourceToolTip);

        _changes.Clear();
        page.CheckAllCommand.Execute(null);
        Assert.Equal("Win11 — 3 éditions", _main.SourceText);
        Assert.Contains("Windows 11 Famille, Windows 11 Entreprise, Windows 11 Professionnel", _main.SourceToolTip, StringComparison.Ordinal);
        Assert.Contains(nameof(MainViewModel.SourceText), _changes);

        await page.CloseSourceCommand.ExecuteAsync(null);
        Assert.Equal("Aucune source", _main.SourceText);
    });

    [Fact]
    public void TheStatusBarNamesTheOpenInstalledWindows() => UiThread.Run(() =>
    {
        var windows = new InstalledWindows { Root = @"C:\", Online = true, Computer = "PC-12", EditionId = "Professional", Release = "25H2", Build = 26200, Revision = 6584 };
        _changes.Clear();
        _bench.Host.Session.Mounted = new MountedImageState(@"C:\", 1, @"C:\", ReadOnly: true, windows.ToImageInfo()) { Installed = windows };

        Assert.Equal("PC-12 — Windows 11 Professionnel", _main.SourceText);
        Assert.Equal("Windows 11 Professionnel 25H2 (26200.6584)\nC:\\", _main.SourceToolTip);
        Assert.Contains(nameof(MainViewModel.SourceText), _changes);

        _bench.Host.Session.Mounted = null;
        Assert.Equal("Aucune source", _main.SourceText);
        return Task.CompletedTask;
    });

    [Fact]
    public void AnImageOpenedElsewhereIsLoadedByTheSourcePage() => UiThread.Run(async () =>
    {
        _bench.AddMedia();

        _bench.Host.Messenger.Send(new OpenSourceRequest(SourceTestBench.MediaFolder));

        var page = Assert.IsType<SourceViewModel>(_main.SelectedPage);
        await page.OpenPathCommand.ExecutionTask!;
        Assert.Equal(SourceTestBench.MediaFolder, _bench.Session.SourcePath);
    });

    [Fact]
    public void BackgroundActivitiesAreRestoredAtStartup() => UiThread.Run(async () =>
    {
        var activity = new Activity();
        using var bench = new SourceTestBench(services => services.AddSingleton<IBackgroundActivity>(activity));

        await bench.Host.Main.InitializeAsync();

        Assert.Equal(1, activity.Restored);
        Assert.Contains("Reprise impossible", bench.LogText);
    });

    [Fact]
    public void BackgroundActivitiesLeadToTheirPage()
    {
        var activity = new Activity();
        using var bench = new SourceTestBench(services => services.AddSingleton<IBackgroundActivity>(activity));
        var main = bench.Host.Main;

        Assert.Contains(activity, main.Activities);
        main.ShowActivityCommand.Execute(activity);

        Assert.IsType<WorkspaceViewModel>(main.SelectedPage);
    }

    private sealed class Activity : IBackgroundActivity
    {
        public event PropertyChangedEventHandler? PropertyChanged
        {
            add { }
            remove { }
        }

        public bool IsActive => true;

        public string? Text => "Win11.iso";

        public double? Percent => 42;

        public string PageTypeName => nameof(WorkspaceViewModel);

        public int Restored { get; private set; }

        public Task RestoreAsync()
        {
            Restored++;
            throw new IOException("Dossier illisible.");
        }
    }
}
