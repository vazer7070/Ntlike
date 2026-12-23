using Ntlike.App.Services;
using Ntlike.App.Services.Downloads;
using Ntlike.Core.Downloads;

namespace Ntlike.App.Tests.ViewModels.Downloads;

public class DownloadQueueTests
{
    [Fact]
    public void Image_is_downloaded_then_listed() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        var changes = 0;
        bench.Queue.LibraryChanged += (_, _) => changes++;

        // Le serveur attend : sans cela, un si petit fichier peut être reçu avant les contrôles.
        bench.Server.Gate.Reset();
        var item = bench.Queue.Add(bench.Serve("win.iso"), null, allowInsecure: false);
        Assert.True(bench.Queue.IsActive);
        Assert.Equal("win.iso", bench.Queue.Name);
        Assert.Equal(1, bench.Sleep.Active);
        bench.Server.Gate.Set();
        await bench.Queue.WhenIdleAsync();

        Assert.Equal(DownloadItemState.Done, item.State);
        Assert.Equal("100 %", item.PercentText);
        Assert.Empty(bench.Queue.Items);
        Assert.Equal(1, changes);
        Assert.Equal(["win.image.json", "win.iso"], bench.FileNames);
        Assert.Contains("Image prête : win.iso, non vérifiable sans empreinte.", bench.LogText);
        Assert.Equal((false, null, null, 0), (bench.Queue.IsActive, bench.Queue.Name, bench.Queue.Text, bench.Queue.PendingCount));
        Assert.Equal(0, bench.Sleep.Active);
    });

    [Fact]
    public void Status_bar_follows_the_download() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        var activity = Assert.Single(bench.Source.Host.Main.Activities.OfType<DownloadActivity>());
        var changes = new HashSet<string?>();
        activity.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        Assert.Equal((false, null, null), (activity.IsActive, activity.Text, activity.Percent));

        bench.Server.Gate.Reset();
        bench.Queue.Add(bench.Serve("a.iso"), null, false);
        await UiLoop.UntilAsync(() => activity.Percent >= 50);
        Assert.Equal((true, "a.iso"), (activity.IsActive, activity.Text));
        Assert.Equal(["IsActive", "Percent", "Text"], changes.Order(StringComparer.Ordinal));
        bench.Source.Host.Main.ShowActivityCommand.Execute(activity);
        Assert.Same(bench.Page, bench.Source.Host.Main.SelectedPage);

        bench.Server.Gate.Set();
        await bench.Queue.WhenIdleAsync();
        Assert.False(activity.IsActive);
    });

    [Fact]
    public void Unfinished_downloads_are_back_when_the_window_opens() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Queue.Library.Add(bench.Serve("a.iso"));
        await bench.Source.Host.Main.InitializeAsync();
        Assert.Equal(DownloadItemState.Paused, Assert.Single(bench.Queue.Items).State);
        Assert.Equal(1, bench.Queue.PendingCount);
        Assert.Empty(bench.Server.Requests);
    });

    [Fact]
    public void One_download_runs_at_a_time() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Server.Gate.Reset();
        var first = bench.Queue.Add(bench.Serve("a.iso"), null, false);
        var second = bench.Queue.Add(bench.Serve("b.iso", 2), null, false);
        await UiLoop.UntilAsync(() => first.Percent >= 50);

        Assert.Equal((DownloadItemState.Downloading, DownloadItemState.Waiting), (first.State, second.State));
        Assert.Equal("En attente", second.StateText);
        Assert.Equal(1, bench.Queue.PendingCount);
        Assert.Equal("a.iso · 50 %", bench.Queue.Text);
        Assert.StartsWith("98 Ko sur 195 Ko", first.ProgressText);

        bench.Server.Gate.Set();
        await bench.Queue.WhenIdleAsync();
        Assert.Equal(DownloadItemState.Done, second.State);
        Assert.Equal(["https://dl.example/a.iso", "https://dl.example/b.iso"], bench.Server.Requests);
    });

    [Fact]
    public void Pause_leaves_the_place_to_the_next_and_resume_keeps_what_is_received() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Server.Gate.Reset();
        var first = bench.Queue.Add(bench.Serve("a.iso"), null, false);
        var second = bench.Queue.Add(bench.Serve("b.iso", 2), null, false);
        await UiLoop.UntilAsync(() => first.Percent >= 50);

        bench.Queue.Pause(first);
        await UiLoop.UntilAsync(() => second.State == DownloadItemState.Downloading);
        Assert.Equal("En pause", first.StateText);
        Assert.True(first.CanResume);
        Assert.False(first.CanPause);

        bench.Queue.Resume(first);
        Assert.Equal(DownloadItemState.Waiting, first.State);
        bench.Server.Gate.Set();
        await bench.Queue.WhenIdleAsync();
        Assert.Contains("https://dl.example/a.iso @100000", bench.Server.Requests);
        Assert.Equal(DownloadBench.Iso(), await File.ReadAllBytesAsync(bench.At("a.iso")));
    });

    [Fact]
    public void Waiting_download_can_be_paused() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Server.Gate.Reset();
        bench.Queue.Add(bench.Serve("a.iso"), null, false);
        var second = bench.Queue.Add(bench.Serve("b.iso", 2), null, false);

        bench.Queue.Pause(second);
        bench.Server.Gate.Set();
        await bench.Queue.WhenIdleAsync();

        Assert.Equal(DownloadItemState.Paused, second.State);
        Assert.Equal([second], bench.Queue.Items);
        Assert.Equal(1, bench.Queue.PendingCount);
    });

    [Fact]
    public void Cancel_removes_what_is_received() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Server.Gate.Reset();
        var running = bench.Queue.Add(bench.Serve("a.iso"), null, false);
        var waiting = bench.Queue.Add(bench.Serve("b.iso", 2), null, false);
        await UiLoop.UntilAsync(() => running.Percent >= 50);

        bench.Queue.Cancel(waiting);
        bench.Queue.Cancel(running);
        await bench.Queue.WhenIdleAsync();

        Assert.Empty(bench.Queue.Items);
        Assert.Empty(bench.FileNames);
    });

    [Fact]
    public void Failure_stays_in_the_list_and_can_be_retried() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        var item = bench.Queue.Add("https://dl.example/absent.iso", null, false);
        await bench.Queue.WhenIdleAsync();

        Assert.Equal(("Échec", "Réessayer"), (item.StateText, item.ResumeText));
        Assert.True(item.HasFailed);
        Assert.NotNull(item.Message);
        Assert.Contains("absent.iso : " + item.Message, bench.LogText);

        bench.Serve("absent.iso");
        bench.Queue.Resume(item);
        Assert.Null(item.Message);
        await bench.Queue.WhenIdleAsync();
        Assert.Equal(DownloadItemState.Done, item.State);
    });

    [Fact]
    public void Failure_does_not_stop_the_next() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Queue.Add("https://dl.example/absent.iso", null, false);
        var next = bench.Queue.Add(bench.Serve("b.iso"), null, false);
        await bench.Queue.WhenIdleAsync();
        Assert.Equal(DownloadItemState.Done, next.State);
    });

    [Fact]
    public void Same_image_is_queued_once() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Server.Gate.Reset();
        var image = bench.ServeEsd();
        var first = bench.Queue.Add(image);
        Assert.Same(first, bench.Queue.Add(image));
        Assert.Single(bench.Queue.Items);
        bench.Queue.Cancel(first);
        await bench.Queue.WhenIdleAsync();
    });

    [Fact]
    public void Closing_pauses_and_the_next_start_offers_the_download_again() => UiLoop.Run(async loop =>
    {
        using var folder = new DownloadBench(loop);
        using (var bench = new DownloadBench(loop, folder.Folder))
        {
            bench.Server.Gate.Reset();
            var item = bench.Queue.Add(bench.Serve("a.iso"), null, false);
            var waiting = bench.Queue.Add(bench.Serve("b.iso", 2), null, false);
            await UiLoop.UntilAsync(() => item.Percent >= 50);

            await bench.Source.Host.Get<AppLifetime>().ShutdownAsync(TimeSpan.FromSeconds(20));

            Assert.Equal(DownloadItemState.Paused, item.State);
            Assert.Equal(DownloadItemState.Waiting, waiting.State);
            Assert.False(bench.Queue.IsActive);
            Assert.Equal(0, bench.Sleep.Active);
        }

        using var next = new DownloadBench(loop, folder.Folder);
        await next.Queue.RestoreAsync();
        await next.Queue.RestoreAsync();
        Assert.Equal(["a.iso", "b.iso"], next.Queue.Items.Select(i => i.Title).Order());
        var restored = next.Queue.Items.Single(i => i.Title == "a.iso");
        Assert.Equal((DownloadItemState.Paused, "98 Ko"), (restored.State, restored.ProgressText));
        Assert.False(next.Queue.IsActive);
        Assert.Equal(2, next.Queue.PendingCount);

        next.Serve("a.iso");
        next.Queue.Resume(restored);
        await next.Queue.WhenIdleAsync();
        Assert.Equal(["https://dl.example/a.iso @100000"], next.Server.Requests);
        Assert.Equal(DownloadBench.Iso(), await File.ReadAllBytesAsync(next.At("a.iso")));
    });

    [Theory]
    [InlineData(false, new[] { "Windows11_26H2_26300.1234_fr-FR_x64_Consumer", "Windows11_26H2_26300.1234_fr-FR_x64_Consumer.image.json" })]
    [InlineData(true, new[] { "Windows11_26H2_26300.1234_fr-FR_x64_Consumer", "Windows11_26H2_26300.1234_fr-FR_x64_Consumer.esd", "Windows11_26H2_26300.1234_fr-FR_x64_Consumer.image.json" })]
    public void Esd_becomes_a_media_folder(bool keepEsd, string[] files) => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Source.Session.Settings.KeepDownloadedEsd = keepEsd;
        var item = bench.Queue.Add(bench.ServeEsd());
        var states = new List<string>();
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DownloadItem.StateText))
            {
                states.Add(item.StateText);
            }
        };
        await bench.Queue.WhenIdleAsync();

        Assert.True(item.State == DownloadItemState.Done, item.Message);
        Assert.Contains("Préparation", states);
        Assert.Equal("Terminé", states[^1]);
        Assert.Equal(files, bench.FileNames);
        Assert.True(File.Exists(Path.Combine(bench.At(item.Entry.Name), "sources", "install.wim")));
    });

    [Fact]
    public void Esd_waits_for_administrator_rights() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Source.Machine.IsElevated = false;
        bench.Queue.Add(bench.ServeEsd());
        await bench.Queue.WhenIdleAsync();

        Assert.Empty(bench.Preparation.Commands);
        Assert.Contains("La préparation demande de relancer NTLike en administrateur.", bench.LogText);
        var item = Assert.Single(bench.Queue.Library.List());
        Assert.Equal(LibraryState.ToPrepare, item.State);

        bench.Source.Machine.IsElevated = true;
        bench.Queue.Prepare(item.Entry!);
        await bench.Queue.WhenIdleAsync();
        Assert.Equal(LibraryState.Ready, Assert.Single(bench.Queue.Library.List()).State);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Interrupted_preparation_keeps_the_file(bool byClosing) => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        bench.Preparation.Hangs = true;
        var item = bench.Queue.Add(bench.ServeEsd());
        await UiLoop.UntilAsync(() => item.State == DownloadItemState.Preparing && bench.Preparation.Commands.Count > 0);
        Assert.False(item.CanPause);

        if (byClosing)
        {
            await bench.Source.Host.Get<AppLifetime>().ShutdownAsync(TimeSpan.FromSeconds(20));
        }
        else
        {
            bench.Queue.Cancel(item);
            await bench.Queue.WhenIdleAsync();
        }

        Assert.Empty(bench.Queue.Items);
        Assert.Equal([item.Entry.Name + ".esd", item.Entry.Name + ".image.json"], bench.FileNames);
        Assert.Equal(LibraryState.ToPrepare, Assert.Single(bench.Queue.Library.List()).State);
    });

    [Fact]
    public void Folder_follows_the_workspace_unless_it_is_chosen() => UiLoop.Run(async loop =>
    {
        using var bench = new DownloadBench(loop);
        Assert.Equal(bench.Folder, bench.Queue.Folder);
        var settings = bench.Source.Session.Settings;
        settings.ImagesFolder = null;
        settings.WorkspaceRoot = bench.At("Travail");
        Assert.Equal(Path.Combine(bench.At("Travail"), "Images"), bench.Queue.Folder);
        await Task.CompletedTask;
    });
}
