using Ntlike.App.Services;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.Core.Imaging;

namespace Ntlike.App.Tests.ViewModels.Source;

public sealed class PageOperationTests : IDisposable
{
    private readonly TestHost _host = new();
    private readonly PageOperation _operation;

    public PageOperationTests()
    {
        _operation = _host.Get<PageOperation>();
    }

    private ActivityLog Log => _host.Get<ActivityLog>();

    private BusyService Busy => _host.Get<BusyService>();

    public void Dispose() => _host.Dispose();

    [Fact]
    public void ReportsItsProgressEverywhere() => UiThread.Run(async () =>
    {
        var gate = new TaskCompletionSource();
        var idleChanges = 0;
        _operation.IdleChanged += (_, _) => idleChanges++;

        var run = _operation.RunAsync("Lecture…", "Lire", async (progress, _) =>
        {
            progress.Report(new SourceProgress("Édition 2 sur 4", 50));
            await gate.Task;
        });

        Assert.True(_operation.IsRunning);
        Assert.False(_operation.IsIdle);
        Assert.Equal(("Édition 2 sur 4", 50d, false), (_operation.Text, _operation.Percent, _operation.IsPercentUnknown));
        Assert.Equal((true, "Édition 2 sur 4", 50d), (Busy.IsBusy, Busy.Message, Busy.Progress));

        gate.SetResult();
        Assert.True(await run);

        Assert.True(_operation.IsIdle);
        Assert.Null(_operation.Text);
        Assert.True(_operation.IsPercentUnknown);
        Assert.False(Busy.IsBusy);
        Assert.True(idleChanges >= 2);
    });

    [Fact]
    public void CanBeCancelledExceptDuringAnUninterruptibleStep() => UiThread.Run(async () =>
    {
        IProgress<SourceProgress>? reporter = null;
        var stopped = new TaskCompletionSource();
        var run = _operation.RunAsync("Export…", "Consulter l'édition", async (progress, token) =>
        {
            reporter = progress;

            // DISM met un moment à s'arrêter après la demande d'annulation.
            await stopped.Task;
            token.ThrowIfCancellationRequested();
        });
        Assert.True(_operation.CancelCommand.CanExecute(null));

        reporter!.Report(new SourceProgress("Montage…", CanCancel: false));
        Assert.False(_operation.CancelCommand.CanExecute(null));

        reporter.Report(new SourceProgress("Export…", 10));
        _operation.CancelCommand.Execute(null);
        reporter.Report(new SourceProgress("Export…", 20));
        Assert.Equal("Annulation…", _operation.Text);
        Assert.False(_operation.CancelCommand.CanExecute(null));

        stopped.SetResult();
        Assert.False(await run);
        Assert.Contains("Consulter l'édition : opération annulée.", Log.ToText(), StringComparison.Ordinal);
        Assert.Empty(_host.Dialogs.Messages);
        Assert.True(_operation.IsIdle);
    });

    [Fact]
    public void ShowsAnExpectedErrorThenRunsTheFollowUp() => UiThread.Run(async () =>
    {
        Exception? seen = null;
        var failure = new DismException("L'image est utilisée.", 5, "0x80070005", string.Empty) { };

        var completed = await _operation.RunAsync("Montage…", "Monter l'édition", (_, _) => throw failure, ex => seen = ex);

        Assert.False(completed);
        Assert.Same(failure, seen);
        var message = Assert.Single(_host.Dialogs.Messages);
        Assert.Equal(("error", "Monter l'édition"), (message.Kind, message.Title));
        Assert.Contains("L'image est utilisée.", message.Message, StringComparison.Ordinal);
        Assert.Contains("Monter l'édition", Log.ToText(), StringComparison.Ordinal);
        Assert.False(Busy.IsBusy);
    });

    [Fact]
    public void RefusesToOverlapAnotherOperation() => UiThread.Run(async () =>
    {
        using (Busy.Begin("Autre page"))
        {
            var called = false;
            Assert.False(_operation.IsIdle);
            Assert.False(await _operation.RunAsync("x", "x", (_, _) =>
            {
                called = true;
                return Task.CompletedTask;
            }));
            Assert.False(called);
        }

        Assert.True(_operation.IsIdle);
    });

    [Fact]
    public void IgnoresAReportThatArrivesTooLate() => UiThread.Run(async () =>
    {
        IProgress<SourceProgress>? reporter = null;
        await _operation.RunAsync("x", "x", (progress, _) =>
        {
            reporter = progress;
            return Task.CompletedTask;
        });

        reporter!.Report(new SourceProgress("trop tard", 99));

        Assert.Null(_operation.Text);
        Assert.Null(_operation.Percent);
        Assert.False(_operation.CanCancel);
    });

    [Fact]
    public void AProgrammingErrorIsNotHidden() => UiThread.Run(async () =>
    {
        await Assert.ThrowsAsync<NullReferenceException>(() => _operation.RunAsync("x", "x", (_, _) => throw new NullReferenceException()));

        Assert.True(_operation.IsIdle);
        Assert.False(Busy.IsBusy);
    });

    [Fact]
    public void EachPageHasItsOwnOperation() => Assert.NotSame(_operation, _host.Get<PageOperation>());
}
