using Ntlike.App.Services.Integrate;

namespace Ntlike.App.Tests.ViewModels.Integrate;

public sealed class LatestTaskTests
{
    [Fact]
    public void ANewRequestCancelsThePreviousOne() => UiThread.Run(async () =>
    {
        var latest = new LatestTask();
        var first = CancellationToken.None;
        var previous = latest.Start(token => Task.Delay(Timeout.Infinite, first = token));

        await latest.Start(_ => Task.CompletedTask);
        await previous;

        Assert.True(first.IsCancellationRequested);
        Assert.True(latest.Completion.IsCompletedSuccessfully);
    });

    /// <summary>Une demande qui arrive au moment où la précédente finit sur un autre fil ne trouve pas une source déjà libérée.</summary>
    [Fact]
    public void TheSourceOfAFinishedRequestStaysUsable() => UiThread.Run(async () =>
    {
        var latest = new LatestTask();
        var finished = CancellationToken.None;

        await latest.Start(token =>
        {
            finished = token;
            return Task.CompletedTask;
        });

        Assert.False(finished.WaitHandle.WaitOne(0));
        latest.Cancel();
    });
}
