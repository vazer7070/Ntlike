using Ntlike.Core.Linux.Hosts;

namespace Ntlike.Core.Tests.Linux.Hosts;

/// <summary>Session : protocole, annulation, arrêt forcé, cache. Sous Linux et en root seulement.</summary>
public sealed class LinuxSessionTests : IDisposable
{
    private readonly string _directory = LinuxMachine.IsUsable ? LinuxMachine.CreateDirectory() : string.Empty;

    public void Dispose()
    {
        if (_directory.Length > 0)
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task Steps_receive_their_files_arguments_and_secrets()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        File.WriteAllText(_directory + "/l'entrée.txt", "contenu\n");
        var host = new PrivateLinuxHost(_directory);
        await using var session = await host.OpenAsync();
        var lines = new List<string>();

        var code = await session.RunAsync(
            new LinuxScript
            {
                Name = "001-essai",
                Place = LinuxPlace.Host,
                Body = "cat \"$NTL_DIR/inputs/x\"\necho \"$1|$PASSWORD\"\necho \"$SOURCE\"\numask\nprintf 'sans fin de ligne'\nexit 3",
                Arguments = ["é d'été $x"],
                Inputs = [new LinuxInput("x", _directory + "/l'entrée.txt")],
                HostPaths = new Dictionary<string, string> { ["SOURCE"] = _directory + "/l'entrée.txt" },
                Secrets = new Dictionary<string, string> { ["PASSWORD"] = "p'a\"ss\n$wörd" },
            },
            lines.Add);

        Assert.Equal(3, code);
        Assert.Equal(["contenu", "é d'été $x|p'a\"ss", "$wörd", _directory + "/l'entrée.txt", "0022", "sans fin de ligne"], lines);
    }

    [Fact]
    public async Task Cancelled_step_stops_and_the_session_goes_on()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var host = new PrivateLinuxHost(_directory);
        await using var session = await host.OpenAsync();
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.RunAsync(
            Host("long", "trap 'echo range' EXIT; echo prêt; sleep 600"), line => { if (line == "prêt") { stop.Cancel(); } }, stop.Token));

        Assert.Equal(0, await session.RunAsync(Host("suite", "mkdir -p \"$NTL_SESSION/x\"; ls /proc | grep -c '^[0-9]' >/dev/null"), _ => { }));
    }

    [Fact]
    public async Task Nothing_is_left_after_the_session()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var host = new PrivateLinuxHost(_directory);
        await using (var session = await host.OpenAsync())
        {
            Assert.Equal(0, await session.RunAsync(Host("monter", "mkdir -p \"$NTL_SESSION/m\"; mount -t tmpfs essai \"$NTL_SESSION/m\"; : >\"$NTL_CACHE/gardé\""), _ => { }));
        }

        Assert.Equal(["cache"], Directory.GetFileSystemEntries(_directory + "/work/ntlike").Select(Path.GetFileName));
        Assert.True(File.Exists(_directory + "/work/ntlike/cache/gardé"));
        Assert.Empty(Directory.GetDirectories(_directory + "/run"));
    }

    /// <summary>Un dossier de plusieurs gigaoctets s'efface en plus de temps que n'en a l'arrêt : il ne doit rien en rester.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_long_cleaning_goes_to_its_end(bool isStuck)
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var host = new PrivateLinuxHost(_directory) { StopTimeout = TimeSpan.FromSeconds(1), CleaningSeconds = 4 };
        var session = await host.OpenShellAsync(null, CancellationToken.None);
        Assert.True(Directory.Exists(session.Directory));
        if (isStuck)
        {
            using var stop = new CancellationTokenSource();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.RunAsync(
                Host("long", "trap '' TERM; echo prêt; while :; do sleep 0.2; done"), line => { if (line == "prêt") { stop.Cancel(); } }, stop.Token));
        }

        await session.DisposeAsync();

        Assert.False(Directory.Exists(session.Directory));
        Assert.Empty(Directory.GetDirectories(_directory + "/run"));
        Assert.Equal(0, host.Terminated);
    }

    [Fact]
    public async Task Second_channel_stops_a_session_and_the_next_one_cleans_up()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        Directory.CreateDirectory(_directory + "/work/ntlike/session-n0123456789ab/x");
        Directory.CreateDirectory(_directory + "/work/ntlike/export.123");
        string[] others = ["ntlike/session-notes", "ntlike/export.old", "ntlike/session-n0123456789abc", "session-n0123456789ab", "cache"];
        Array.ForEach(others, o => Directory.CreateDirectory($"{_directory}/work/{o}"));
        var host = new PrivateLinuxHost(_directory);
        var session = await host.OpenShellAsync(null, CancellationToken.None);
        Assert.All(others, o => Assert.True(Directory.Exists($"{_directory}/work/{o}"), o));
        Assert.False(Directory.Exists(_directory + "/work/ntlike/session-n0123456789ab"));
        Assert.False(Directory.Exists(_directory + "/work/ntlike/export.123"));

        var started = new TaskCompletionSource();
        var run = session.RunAsync(Host("long", "echo prêt; sleep 600"), line => started.TrySetResult());
        await started.Task;
        Assert.True(await host.StopSessionAsync(session.Id, CancellationToken.None));
        await run.ContinueWith(_ => { }, TaskScheduler.Default);
        await session.DisposeAsync();

        Assert.Empty(Directory.GetDirectories(_directory + "/run"));
        Assert.False(Directory.Exists(session.Directory));
        Assert.Equal(0, host.Terminated);
    }

    [Fact]
    public async Task Waiting_for_another_build_is_reported_and_can_be_cancelled()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var host = new PrivateLinuxHost(_directory);
        await using var first = await host.OpenAsync();
        using var stop = new CancellationTokenSource();
        var told = new List<string>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.OpenAsync(
            line =>
            {
                told.Add(line);
                stop.Cancel();
            },
            stop.Token));

        Assert.Contains("attente", Assert.Single(told), StringComparison.Ordinal);
        Assert.Equal(0, await first.RunAsync(Host("suite", "true"), _ => { }));
    }

    [Fact]
    public async Task Cache_keeps_the_most_recently_used_files_under_its_limit()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        Directory.CreateDirectory(_directory + "/work/ntlike/cache/a b");
        foreach (var name in new[] { "ancien", "servi", "neuf" })
        {
            File.WriteAllBytes($"{_directory}/work/ntlike/cache/a b/{name}", new byte[1_000_000]);
            await Task.Delay(20);
        }

        LinuxMachine.Run($"touch -a '{_directory}/work/ntlike/cache/a b/servi'");
        await using (await new PrivateLinuxHost(_directory) { CacheLimit = 2_100_000 }.OpenAsync())
        {
        }

        Assert.Equal(["neuf", "servi"], Directory.GetFiles(_directory + "/work/ntlike/cache/a b").Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task Failure_before_the_answer_shows_what_was_received()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var host = new PrivateLinuxHost(_directory) { Instead = "echo 'pas de bash ici' >&2; exit 77" };

        var error = await Assert.ThrowsAsync<LinuxHostException>(() => host.OpenAsync());

        Assert.Contains("pas de bash ici", error.Message, StringComparison.Ordinal);
        Assert.Equal(LinuxHostState.RightsMissing, error.State);
    }

    /// <summary>Le programme lit la session puis s'arrête : son explication compte, pas l'envoi qui échoue ensuite.</summary>
    [Fact]
    public async Task Program_already_ended_says_why()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var host = new PrivateLinuxHost(_directory) { Instead = "read -r size; head -c \"$size\" >/dev/null; echo 'pas de bash ici' >&2; exit 77", EndsEarly = true };

        var error = await Assert.ThrowsAsync<LinuxHostException>(() => host.OpenAsync());

        Assert.Contains("pas de bash ici", error.Message, StringComparison.Ordinal);
        Assert.Equal(LinuxHostState.RightsMissing, error.State);
    }

    [Fact]
    public async Task Step_after_the_end_of_the_session_says_so()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var host = new PrivateLinuxHost(_directory);
        await using var session = await host.OpenShellAsync(null, CancellationToken.None);
        host.Last!.Kill();
        await host.Last.Exit;

        var error = await Assert.ThrowsAsync<LinuxHostException>(() => session.RunAsync(Host("late", "echo trop tard"), _ => { }));

        Assert.StartsWith("La session Linux s'est arrêtée.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_killed_session_is_reported_and_the_next_one_cleans_up()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var host = new PrivateLinuxHost(_directory);
        var session = await host.OpenShellAsync(null, CancellationToken.None);
        var started = new TaskCompletionSource();
        var run = session.RunAsync(Host("long", "echo prêt; sleep 600"), _ => started.TrySetResult());
        await started.Task;
        host.Last!.Kill();
        await Assert.ThrowsAsync<LinuxHostException>(() => run);
        await session.DisposeAsync();
        Assert.Equal(0, host.Terminated);

        await using var next = await host.OpenAsync();
        Assert.False(Directory.Exists(session.Directory));
    }

    private static LinuxScript Host(string name, string body) => new() { Name = name, Place = LinuxPlace.Host, Body = body };
}
