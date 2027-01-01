using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Tests.Execution;
using static Ntlike.Core.Tests.Execution.TestPlans;

namespace Ntlike.Core.Tests.Dism;

/// <summary>Un démontage refusé parce que le dossier est utilisé nomme les programmes qui le tiennent.</summary>
public sealed class BusyMountTests
{
    private const string Mount = @"C:\NTLike\Mount\Install";
    private const string Busy = "Error: 0xc1420117\r\n\r\nThe directory could not be completely unmounted.\r\n";
    private static readonly MountHolder Notepad = new("notepad.exe", 4321);

    [Theory]
    [InlineData("0xC1420117")]
    [InlineData("0xC1420116")]
    [InlineData("0xC0040007")]
    [InlineData("0xC004000A")]
    [InlineData("32")]
    [InlineData("0x80070020")]
    public async Task Service_NamesTheProgramsThatHoldTheFolder(string code)
    {
        var holders = new FakeMountHolders(Notepad);
        var runner = new FakeProcessRunner().On("/Unmount-Image", FakeProcessRunner.Exit(1, $"Error: {code}\r\n\r\nrefus\r\n"));
        var service = new DismService(runner, "dism.exe", new DismServiceOptions { MountHolders = holders });

        var error = await Assert.ThrowsAsync<DismException>(() => service.UnmountAsync(Mount, commit: true));

        Assert.Equal("Dossier utilisé par notepad.exe (PID 4321) : fermez, puis réessayez.", error.Explanation);
        Assert.Equal((Mount, BusyMount.SearchLimit), Assert.Single(holders.Searches));
    }

    [Fact]
    public async Task Service_LooksForNothingWhenTheFolderIsNotTheCause()
    {
        var holders = new FakeMountHolders(Notepad);
        var runner = new FakeProcessRunner { Default = _ => FakeProcessRunner.Exit(1, "Error: 0xc1420117\r\n\r\nrefus\r\n") };
        var service = new DismService(runner, "dism.exe", new DismServiceOptions { MountHolders = holders });

        await Assert.ThrowsAsync<DismException>(() => service.GetMountedImagesAsync());
        runner.Default = _ => FakeProcessRunner.Exit(112, "Error: 112\r\n\r\nplein\r\n");
        var full = await Assert.ThrowsAsync<DismException>(() => service.CommitAsync(Mount));

        Assert.Empty(holders.Searches);
        Assert.Contains("Espace disque", full.Explanation);
    }

    [Fact]
    public async Task Service_KeepsTheErrorOfDismWhenTheSearchFails()
    {
        var service = new DismService(
            new FakeProcessRunner { Default = _ => FakeProcessRunner.Exit(1, Busy) },
            "dism.exe",
            new DismServiceOptions { MountHolders = new FakeMountHolders { Failure = new InvalidOperationException("recherche impossible") } });

        var error = await Assert.ThrowsAsync<DismException>(() => service.UnmountAsync(Mount, commit: false));

        Assert.Equal("0xc1420117", error.ErrorCode);
        Assert.Contains("/Cleanup-Mountpoints", error.Explanation);
    }

    [Fact]
    public async Task Build_NamesThemAtEachAttemptAndInTheErrorOfTheStep()
    {
        var holders = new FakeMountHolders(Notepad, new MountHolder(@"HKLM\ESSAI"));
        var runner = new FakeProcessRunner().On("/Discard", FakeProcessRunner.Exit(unchecked((int)0xC1420117), Busy));
        var release = new RunProcessAction("dism.exe", DismArgs.UnmountImage(Mount, commit: false)) { OutputKind = ProcessOutputKind.Dism, Retries = 1, RetryDelaySeconds = 3 };
        var observer = new RecordingObserver();

        var result = await new PlanExecutor(runner, new InMemoryFileSystem(), new FakeDismService(), services: holders) { DelayAsync = (_, _) => Task.CompletedTask }
            .ExecuteAsync(Plan(Step("unmount", release)), observer: observer);

        Assert.Contains("Dossier utilisé par notepad.exe (PID 4321) : fermez, puis réessayez.", result.Steps[0].Error);
        Assert.EndsWith(@"Registre de l'image encore chargé : HKLM\ESSAI.", result.Steps[0].Error);
        Assert.Contains(observer.Outputs, line => line.StartsWith("Dossier utilisé par notepad.exe", StringComparison.Ordinal));

        // Jamais plus longtemps que la pause entre deux tentatives.
        Assert.Equal([(Mount, TimeSpan.FromSeconds(3)), (Mount, BusyMount.SearchLimit)], holders.Searches);
    }

    [Fact]
    public async Task Build_ToleratedFailureAlsoNamesThem()
    {
        var runner = new FakeProcessRunner().On("/Discard", FakeProcessRunner.Exit(1, Busy));
        var discard = new RunProcessAction("dism.exe", DismArgs.UnmountImage(Mount, commit: false)) { OutputKind = ProcessOutputKind.Dism, AllowFailure = true };

        var result = await new PlanExecutor(runner, new InMemoryFileSystem(), new FakeDismService(), services: new FakeMountHolders(Notepad))
            .ExecuteAsync(Plan(Step("discard", discard)));

        Assert.Contains("notepad.exe (PID 4321)", Assert.Single(result.Steps[0].Warnings));
    }

    [Fact]
    public async Task Rollback_TriesOnceWhenTheImageIsAlreadyUnmounted()
    {
        var runner = new FakeProcessRunner().On("/Discard", FakeProcessRunner.Exit(50, "Error: 50\r\n\r\nThe request is not supported.\r\n"));
        var discard = DismCommand.Discard(new TestTools(), new WorkspaceLayout(@"C:\NTLike"), Mount, "Démontage sans enregistrer") with { Retries = 2, RetryDelaySeconds = 10 };

        var result = await new PlanExecutor(runner, new InMemoryFileSystem(), new FakeDismService()) { DelayAsync = (_, _) => throw new InvalidOperationException("aucune attente") }
            .ExecuteAsync(Plan(Step("discard", discard)));

        Assert.Empty(result.Steps[0].Warnings);
        Assert.Single(runner.Requests);
    }

    [Fact]
    public void Describe_SaysWhatToCloseOnlyWhenNobodyWasFound()
    {
        Assert.Equal("Aucun programme trouvé : fermez l'Explorateur et les consoles ouverts dans ce dossier, puis réessayez.", BusyMount.Describe([]));
        Assert.Equal(
            "Dossier utilisé par a.exe (PID 11), a.exe (PID 12), a.exe (PID 13), a.exe (PID 14), a.exe (PID 15), a.exe (PID 16), a.exe (PID 17), a.exe (PID 18) et 2 autres : fermez, puis réessayez.",
            BusyMount.Describe([.. Enumerable.Range(11, 10).Select(id => new MountHolder("a.exe", id))]));
    }

    private sealed class FakeMountHolders(params MountHolder[] holders) : IMountHolders, IServiceProvider
    {
        public Exception? Failure { get; init; }

        public List<(string Directory, TimeSpan Limit)> Searches { get; } = [];

        public Task<IReadOnlyList<MountHolder>> FindAsync(string mountDirectory, TimeSpan limit, CancellationToken cancellationToken = default)
        {
            Searches.Add((mountDirectory, limit));
            return Failure is null ? Task.FromResult<IReadOnlyList<MountHolder>>(holders) : Task.FromException<IReadOnlyList<MountHolder>>(Failure);
        }

        public object? GetService(Type serviceType) => serviceType == typeof(IMountHolders) ? this : null;
    }
}
