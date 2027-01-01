using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Inventory;

namespace Ntlike.Core.Tests.Dism;

/// <summary>
/// Une image montée n'a qu'un lecteur à la fois : DISM en charge les ruches, que NTLike ne peut alors pas ouvrir et qui empêchent de la démonter.
/// Celles qu'un arrêt brutal a laissées chargées sont déchargées avant le démontage.
/// </summary>
public sealed class ImageTurnTests
{
    private const string Mount = @"C:\NTLike\Mount\Tour";
    private const string DismHive = @"HKLM\{bf1a281b-ad7b-4476-ac95-f47682990ce7}C:/NTLike/Mount/Tour/Windows/system32/config/SOFTWARE";
    private const string OtherHive = @"HKLM\{bf1a281b-ad7b-4476-ac95-f47682990ce7}C:/NTLike/Mount/Autre/Windows/system32/config/SOFTWARE";

    private readonly FakeProcessRunner _runner = new();
    private readonly InMemoryRegistryEditor _registry = new();
    private readonly List<TimeSpan> _waits = [];
    private readonly TaskCompletionSource _end = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private DismService Service(IRegistryEditor? registry = null) =>
        new(_runner, "dism.exe", new DismServiceOptions { Registry = registry ?? _registry })
        {
            DelayAsync = wait =>
            {
                _waits.Add(wait);
                return Task.CompletedTask;
            },
        };

    /// <summary>DISM lit l'image jusqu'à <see cref="_end"/>.</summary>
    private void Hold() => _runner.OnAsync(r => r.Arguments.Contains("/Get-Packages", StringComparison.Ordinal), async (_, _, _) =>
    {
        await _end.Task;
        return FakeProcessRunner.Ok();
    });

    private void Loaded(string root, string folder) => _registry.Set(
        OfflineHives.LoadedHivesKey, OfflineHives.LoadedHiveValueName(root), RegistryValueType.String, $@"\Device\HarddiskVolume3\NTLike\Mount\{folder}\Windows\System32\config\SOFTWARE");

    [Theory]
    [InlineData(Mount)]
    [InlineData("c:/ntlike/mount/tour/")]
    public async Task Dismount_waits_for_the_reading_of_its_image(string directory)
    {
        Hold();
        var service = Service();
        var reading = service.GetPackagesAsync(DismImageRef.Offline(Mount));
        var dismount = service.UnmountAsync(directory, commit: false);

        Assert.Single(_runner.CommandLines);
        _end.SetResult();
        await Task.WhenAll(reading, dismount);

        Assert.StartsWith("dism.exe /Unmount-Image", Assert.Single(_runner.CommandLines.Skip(1)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_image_does_not_wait()
    {
        Hold();
        var service = Service();
        var reading = service.GetPackagesAsync(DismImageRef.Offline(Mount));

        await service.UnmountAsync(@"C:\NTLike\Mount\Autre", commit: false);

        Assert.False(reading.IsCompleted);
        _end.SetResult();
        await reading;
    }

    [Fact]
    public async Task Waiting_can_be_cancelled_and_the_next_command_runs()
    {
        Hold();
        var service = Service();
        using var cancellation = new CancellationTokenSource();
        var reading = service.GetPackagesAsync(DismImageRef.Offline(Mount));
        var waiting = service.GetDriversAsync(DismImageRef.Offline(Mount), cancellationToken: cancellation.Token);

        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        _end.SetResult();
        await reading;
        await service.GetDriversAsync(DismImageRef.Offline(Mount));

        Assert.Equal(2, _runner.CommandLines.Count);
    }

    /// <summary>NTLike lit le registre de l'image dans ses ruches : elles ne s'ouvrent pas tant que DISM les a chargées.</summary>
    [Fact]
    public async Task Registry_of_the_image_is_read_after_dism()
    {
        using var image = new TemporaryFolder();
        var system = new HiveBuilder();
        system.Key("Select").Set("Current", 1);
        system.Key(@"ControlSet001\Services\Spooler").Set("Type", 16).Set("Start", 2);
        image.Write(@"Windows\System32\config\SYSTEM", system.Build());
        var inventory = new OfflineImageInventory(new PhysicalFileSystem());

        Task<IReadOnlyList<ImageServiceInfo>> reading;
        using (await ImageTurn.TakeAsync(image.Path, CancellationToken.None))
        {
            reading = inventory.GetServicesAsync(image.Path);
            await Assert.ThrowsAsync<TimeoutException>(() => reading.WaitAsync(TimeSpan.FromMilliseconds(200)));

            // Les fichiers, eux, se lisent toujours.
            Assert.Equal("Windows", Assert.Single(await inventory.ListFolderAsync(image.Path, string.Empty)).Name);

            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => inventory.GetServicesAsync(image.Path, cancellation.Token));
        }

        Assert.Equal("Spooler", Assert.Single(await reading).Name);

        // La lecture finie, c'est le tour suivant.
        (await ImageTurn.TakeAsync(image.Path, CancellationToken.None).WaitAsync(TimeSpan.FromMinutes(1))).Dispose();
    }

    [Theory]
    [InlineData("discard")]
    [InlineData("commit")]
    [InlineData("save")]
    public async Task Hives_left_in_the_image_are_unloaded_first(string operation)
    {
        Loaded(DismHive, "Tour");
        Loaded(OtherHive, "Autre");
        Loaded(@"HKLM\AUTRE_LOGICIEL", "Tour");

        await (operation == "save" ? Service().CommitAsync(Mount) : Service().UnmountAsync(Mount, commit: operation == "commit"));

        string[] commands = operation switch { "save" => ["/Commit-Image"], "commit" => ["/Commit-Image", "/Unmount-Image"], _ => ["/Unmount-Image"] };
        Assert.Equal($"reg.exe unload \"{DismHive}\"", _runner.CommandLines[0]);
        Assert.Equal(commands, _runner.CommandLines.Where(l => l.StartsWith("dism.exe", StringComparison.Ordinal)).Select(l => l.Split(' ')[1]));
        Assert.Equal("dism.exe " + commands[0], string.Join(' ', _runner.CommandLines[1].Split(' ')[..2]));
    }

    [Fact]
    public async Task Hive_that_stays_loaded_is_tried_again_then_left_to_dism()
    {
        Loaded(DismHive, "Tour");
        _runner.On("reg.exe", FakeProcessRunner.Exit(1, error: "ERREUR : Accès refusé."));

        await Service().UnmountAsync(Mount, commit: false);

        Assert.Equal(6, _runner.CommandLines.Count(l => l.StartsWith("reg.exe", StringComparison.Ordinal)));
        Assert.Equal(Enumerable.Repeat(TimeSpan.FromSeconds(2), 5), _waits);
        Assert.StartsWith("dism.exe /Unmount-Image", _runner.CommandLines[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Readings_unload_nothing()
    {
        Loaded(DismHive, "Tour");

        await Service().GetPackagesAsync(DismImageRef.Offline(Mount));

        Assert.StartsWith("dism.exe", Assert.Single(_runner.CommandLines), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unreadable_registry_does_not_prevent_a_dismount()
    {
        await Service(new UnreadableRegistry()).UnmountAsync(Mount, commit: false);

        Assert.Single(_runner.CommandLines);
    }

    /// <summary>Registre dont les valeurs ne s'énumèrent pas.</summary>
    private sealed class UnreadableRegistry : IRegistryEditor
    {
        public bool IsAvailable => true;

        public bool KeyExists(string key) => true;

        public uint? ReadDword(string key, string name) => null;

        public string? ReadString(string key, string name) => null;

        public IReadOnlyList<string> Apply(IReadOnlyList<RegistryOperation> operations, bool verify) => [];
    }
}
