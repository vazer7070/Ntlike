using System.Diagnostics;
using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;

namespace Ntlike.App.Tests.Services;

public class HostServicesTests
{
    [Fact]
    public void HostEnvironmentFallsBackToNotElevated()
    {
        Assert.True(new HostEnvironment(() => true).IsElevated);
        Assert.False(new HostEnvironment(() => throw new NotImplementedException()).IsElevated);
        Assert.False(new HostEnvironment().IsElevated);
        Assert.False(string.IsNullOrEmpty(new HostEnvironment().OsDescription));
    }

    [Fact]
    public void ShellServiceBuildsExplorerCommandLines()
    {
        var started = new List<ProcessStartInfo>();
        var shell = new ShellService(started.Add);

        shell.OpenFolder(@"C:\NTLike\Output\");
        shell.ShowInFolder(@"C:\NTLike\Output\win 11.iso");
        shell.OpenFolder(@"D:\");
        shell.OpenUrl("https://fogproject.org/");

        Assert.Equal(("explorer.exe", "\"C:\\NTLike\\Output\""), (started[0].FileName, started[0].Arguments));
        Assert.Equal("/select,\"C:\\NTLike\\Output\\win 11.iso\"", started[1].Arguments);
        Assert.Equal(@"D:\", started[2].Arguments);
        Assert.Equal("https://fogproject.org/", started[3].FileName);
        Assert.True(started[3].UseShellExecute);
        Assert.Throws<InvalidOperationException>(() => shell.OpenUrl("file:///C:/Windows/notepad.exe"));
        Assert.Throws<ArgumentException>(() => shell.OpenFolder(" "));
    }

    [Fact]
    public void ShellServiceWrapsStartFailures()
    {
        var shell = new ShellService(_ => throw new System.ComponentModel.Win32Exception(2));
        var error = Assert.Throws<InvalidOperationException>(() => shell.OpenFile(@"C:\absent.log"));
        Assert.Contains("Impossible d'ouvrir", error.Message);
    }

    [Fact]
    public async Task LifetimeRunsGuardsAndAllShutdownTasks()
    {
        using var host = new TestHost();
        var lifetime = host.Get<AppLifetime>();
        var calls = new List<string>();
        lifetime.AddCloseGuard(() => true);
        Assert.True(lifetime.CanClose());
        lifetime.AddCloseGuard(() => false);
        Assert.False(lifetime.CanClose());

        lifetime.AddShutdownTask("iso", _ => { calls.Add("iso"); return Task.CompletedTask; });
        lifetime.AddShutdownTask("échec", _ => throw new IOException("verrouillé"));
        lifetime.AddShutdownTask("image", async ct => { await Task.Yield(); calls.Add("image"); });

        var failed = await lifetime.ShutdownAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["iso", "image"], calls);
        Assert.Equal(["échec"], failed);
        Assert.Contains(host.Get<ActivityLog>().Entries, e => e.Message.Contains("verrouillé"));
    }

    /// <summary>Le démontage d'une image ne s'interrompt pas et peut dépasser le délai : l'ISO s'éjecte quand même ensuite.</summary>
    [Fact]
    public async Task LifetimeGivesItsTurnToEachTaskAfterALongOne()
    {
        var lifetime = new AppLifetime();
        var calls = new List<string>();
        lifetime.AddShutdownTask("image", _ => Task.Delay(TimeSpan.FromSeconds(1.2), CancellationToken.None));
        lifetime.AddShutdownTask("iso", ct =>
        {
            ct.ThrowIfCancellationRequested();
            calls.Add("iso");
            return Task.CompletedTask;
        });
        lifetime.AddShutdownTask("sans fin", ct => Task.Delay(Timeout.Infinite, ct));

        Assert.Equal(["sans fin"], await lifetime.ShutdownAsync(TimeSpan.FromSeconds(1)));
        Assert.Equal(["iso"], calls);
    }
}
