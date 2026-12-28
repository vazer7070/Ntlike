using System.Text;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Deployment.Fog;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Updates;

/// <summary>Présence d'une mise à jour avant son ajout, paquets extraits gardés, relecture après l'intégration.</summary>
public sealed class UpdatePresenceTests : IDisposable
{
    private const string Token = "~31bf3856ad364e35~amd64~~";

    private static readonly ImageCbsPackageInfo Cumulative = new($"Package_for_RollupFix{Token}26100.6584.1.20") { State = 112, Kb = 5065426 };
    private static readonly ImageCbsPackageInfo Stack = new($"Package_for_ServicingStack_5074{Token}26100.5074.1.7") { State = 112, Kb = 5064531 };

    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [CabinetFact]
    public async Task APackageTheImageHas_IsNotAddedAgain()
    {
        var file = Save("windows11.0-kb5065426-x64.cab", RealFiles.Package("Package_for_RollupFix", "26100.6584.1.20", "KB5065426"));
        var context = new RealContext(new PackagesOnly(Cumulative, Stack), Cache());

        Assert.Null(await Guard(file).PrepareAsync(Action(file), context, default));

        var entry = Assert.Single(context.Entries);
        Assert.Equal((ReportStatus.Info, "KB5065426 (mise à jour cumulative)"), (entry.Status, entry.Name));
        Assert.StartsWith("Déjà présent, installé", entry.Detail);
    }

    [CabinetFact]
    public async Task ANewerPackage_IsAddedFromItsExtractedFolder_AndTheNextEditionReusesIt()
    {
        var file = Save("windows11.0-kb5072033-x64.cab", RealFiles.Package("Package_for_RollupFix", "26100.7462.1.5", "KB5072033"));
        var cache = Cache();
        var runner = new Counter();
        var context = new RealContext(new PackagesOnly(Cumulative), cache) { Processes = runner };

        var first = Assert.IsType<RunProcessAction>(await Guard(file).PrepareAsync(Action(file), context, default));
        var second = Assert.IsType<RunProcessAction>(await Guard(file).PrepareAsync(Action(file), context, default));

        Assert.Equal(first.Arguments, second.Arguments);
        Assert.Contains(cache.Folder, first.Arguments);
        Assert.Equal(1, runner.Count);
        Assert.True(cache.Size > 0);
        Assert.True(cache.Clear() > 0);
        Assert.Equal(0, cache.Size);
    }

    [CabinetFact]
    public async Task AFileOfTwoPackages_OnlyAddsTheMissingOne()
    {
        var combined = RealFiles.Cabinet(
            ("SSU-26100.5074-x64.cab", RealFiles.Package("Package_for_ServicingStack_5074", "26100.5074.1.7", "KB5064531")),
            ("Windows11.0-KB5072033-x64.cab", RealFiles.Package("Package_for_RollupFix", "26100.7462.1.5", "KB5072033")));
        var file = Save("windows11.0-kb5072033-x64.msu", combined);

        var all = Assert.IsType<PowerShellAction>(await Guard(file).PrepareAsync(Action(file), new RealContext(new PackagesOnly(), Cache()), default));
        var one = Assert.IsType<RunProcessAction>(await Guard(file).PrepareAsync(Action(file), new RealContext(new PackagesOnly(Cumulative, Stack), Cache()), default));

        Assert.True(all.Script.IndexOf("/1", StringComparison.Ordinal) is > 0 and var stack && stack < all.Script.IndexOf("/2", StringComparison.Ordinal) || OperatingSystem.IsWindows());
        Assert.EndsWith("2\"", one.Arguments);
    }

    [CabinetFact]
    public async Task AfterALanguage_TheSamePackageIsAddedAgain()
    {
        var file = Save("windows11.0-kb5065426-x64.cab", RealFiles.Package("Package_for_RollupFix", "26100.6584.1.20", "KB5065426"));
        var again = Guard(file) with { CanSkip = false };
        Assert.NotNull(await again.PrepareAsync(Action(file), new RealContext(new PackagesOnly(Cumulative), Cache()), default));
    }

    [Fact]
    public async Task ADifferentialOrUnreadableFile_IsGivenToDismAsItIs()
    {
        var file = Save("windows11.0-kb5072033-x64.msu", "MSWIM"u8.ToArray());
        var action = Action(file);
        Assert.Same(action, await Guard(file).PrepareAsync(action, new RealContext(new PackagesOnly(Cumulative), Cache()), default));
    }

    [Fact]
    public async Task ARefusal_IsTold_AndAnImageWithoutStoreProvesNothing()
    {
        var file = Save("windows11.0-kb5072033-x64.msu", "MSWIM"u8.ToArray());
        var context = new RealContext();
        var guard = Guard(file) with { MountDirectory = _directory.FullName };
        Assert.NotNull(await guard.PrepareAsync(Action(file), context, default));
        guard.Failed(Action(file), "0x800F081E", context);
        guard.Succeeded(Action(file), context);
        Assert.Equal([ReportStatus.Refused, ReportStatus.Added], context.Entries.Select(e => e.Status));
        Assert.Equal("0x800F081E", context.Entries[0].Detail);
    }

    [Fact]
    public void TheCache_ForgetsWhatIsOldThenWhatIsTooBig()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero));
        var cache = new PackageCache(Path.Combine(_directory.FullName, "cache"), limit: 1500, time);
        foreach (var (name, days) in new[] { ("a", 100), ("b", 5), ("c", 1) })
        {
            var folder = Directory.CreateDirectory(Path.Combine(cache.Folder, new string(name[0], 64))).FullName;
            File.WriteAllText(Path.Combine(folder, "ntlike-paquet.json"), $$"""{"file":"{{name}}.cab","bytes":1000,"used":"{{time.GetUtcNow().AddDays(-days):O}}","packages":[{"folder":"0","identity":"x~y~z~~1.0.0.0"}]}""");
        }

        Assert.Equal(3000, cache.Size);
        Assert.Equal(2000, cache.Clean());
        Assert.Equal(1000, cache.Size);
        Assert.True(Directory.Exists(Path.Combine(cache.Folder, new string('c', 64))));
    }

    [Fact]
    public void TheVersionOfAProgram_IsReadWithoutWindows()
    {
        Assert.Equal(new Version(10, 0, 26100, 5074), PeVersion.Read(new MemoryStream(RealFiles.Program("10.0.26100.5074"))));
        Assert.Null(PeVersion.Read(new MemoryStream("texte"u8.ToArray())));
        var assembly = typeof(PeVersion).Assembly;
        Assert.Equal(System.Diagnostics.FileVersionInfo.GetVersionInfo(assembly.Location).FileVersion, PeVersion.Read(assembly.Location)?.ToString());
    }

    [Fact]
    public void SetupFiles_OnlyReplaceOlderOnes()
    {
        var update = Path.Combine(_directory.FullName, "maj");
        var sources = Path.Combine(_directory.FullName, "sources");
        RealFiles.Write(update, "setup.exe", RealFiles.Program("10.0.26100.5000"));
        RealFiles.Write(update, "appraiser.dll", RealFiles.Program("10.0.26100.4000"));
        RealFiles.Write(update, @"fr-fr\setup.exe.mui", "nouveau"u8.ToArray());
        RealFiles.Write(update, "same.txt", "pareil"u8.ToArray());
        RealFiles.Write(sources, "Setup.exe", RealFiles.Program("10.0.26100.1"));
        var newer = RealFiles.Write(sources, "appraiser.dll", RealFiles.Program("10.0.26100.7000"));
        RealFiles.Write(sources, "same.txt", "pareil"u8.ToArray());

        var (copied, kept) = SetupFilesGuard.CopyNewer(update, sources);

        Assert.Equal(["fr-fr/setup.exe.mui", "setup.exe"], copied.Select(c => c.Replace('\\', '/')));
        Assert.Equal(["appraiser.dll", "same.txt"], kept);
        Assert.Equal(new Version(10, 0, 26100, 7000), PeVersion.Read(newer));
        Assert.Equal(new Version(10, 0, 26100, 5000), PeVersion.Read(Path.Combine(sources, "Setup.exe")));
    }

    [CabinetFact]
    public async Task ASetupUpdate_SaysWhatItReplaced()
    {
        var file = Save("windows11.0-kb5070000-x64.cab", RealFiles.Cabinet(("setup.exe", RealFiles.Program("10.0.26100.5000"))));
        var sources = Directory.CreateDirectory(Path.Combine(_directory.FullName, "sources")).FullName;
        var guard = new SetupFilesGuard(Info(file) with { Kind = UpdateKind.SetupDynamicUpdate }, sources, Path.Combine(_directory.FullName, "temp"));
        var context = new RealContext();
        var expand = new RunProcessAction("expand.exe", $"\"{file}\" -F:* \"{sources}\"");

        Assert.Null(await guard.PrepareAsync(expand, context, default));
        Assert.Null(await guard.PrepareAsync(expand, context, default));

        Assert.Equal([ReportStatus.Added, ReportStatus.Info], context.Entries.Select(e => e.Status));
        Assert.True(File.Exists(Path.Combine(sources, "setup.exe")));
        Assert.False(Directory.Exists(guard.Temporary));
    }

    [Fact]
    public async Task Verification_NamesWhatIsMissing()
    {
        UpdateFileInfo Expected(string name, UpdateKind kind) => UpdateClassifier.Classify(@"D:\MAJ\" + name, kind);
        var action = new VerifyUpdatesAction("install.wim #1", _directory.FullName, [
            Expected("windows11.0-kb5065426-x64.msu", UpdateKind.Cumulative), Expected("windows11.0-kb5064401-x64-ndp481.msu", UpdateKind.DotNet)]);
        var context = new RealContext(new PackagesOnly(Cumulative, Stack));

        await action.RunAsync(context, default);

        Assert.Equal("KB5064401 (mise à jour .NET Framework) : absent de l'image après l'intégration.", Assert.Single(context.Warnings));
        Assert.Contains("KB5065426 (mise à jour cumulative) 26100.6584.1.20, installé", context.Entries[0].Detail);
        Assert.Equal(ReportStatus.NotFound, context.Entries[1].Status);
        Assert.Equal(6584, (await action.ReadAsync(new PackagesOnly(Cumulative))).Revision);
    }

    [Fact]
    public async Task ASource_IsReadWithItsRecoveryAndSetupImages_ThenClosed()
    {
        var media = Directory.CreateDirectory(Path.Combine(_directory.FullName, "sources")).FullName;
        var install = RealFiles.Write(media, "install.wim", []);
        RealFiles.Write(media, "boot.wim", []);
        var dism = new MountingDism();
        var inventory = new PackagesOnly(Stack);
        inventory.ByFolder["edition"] = [Cumulative];

        var folder = Path.Combine(_directory.FullName, "montages");
        var source = await new ImageUpdateReader(dism, inventory).ReadAsync(install, 3, folder);

        Assert.Equal(["install.wim #3 ro", "Winre.wim #1 ro", "boot.wim #2 ro"], dism.Mounted);
        Assert.Equal(3, dism.Unmounted);
        Assert.Equal(6584, source.Edition.Revision);
        Assert.Equal(["install.wim #3", "WinRE", "boot.wim #2"], source.All.Select(i => i.Image));
        Assert.False(Directory.Exists(folder));

        var target = new UpdateTarget { Release = WindowsReleases.Find(26200, false)!, Architecture = ImageArchitecture.Amd64 }.With(source);
        Assert.Equal(6584, target.Revision);
        Assert.NotNull(target.Recovery);
    }

    [Fact]
    public async Task AFailedReading_StillClosesTheImage()
    {
        var install = RealFiles.Write(_directory.FullName, "install.wim", []);
        var dism = new MountingDism { FailsOn = "Winre.wim" };
        await Assert.ThrowsAsync<IOException>(() => new ImageUpdateReader(dism, new PackagesOnly()).ReadAsync(install, 1, Path.Combine(_directory.FullName, "montages")));
        Assert.Equal(1, dism.Unmounted);
    }

    [Fact]
    public async Task AResumedStep_DoesNotAddTwice()
    {
        var first = Save("windows11.0-kb5072033-x64.msu", [1]);
        var second = Save("windows11.0-kb5049624-x64.msu", [1]);
        var inventory = new PackagesOnly();
        var runner = new FakeProcessRunner()
            .OnAsync(r => r.Arguments.Contains("kb5072033", StringComparison.Ordinal), (_, _, _) =>
            {
                inventory.ByFolder["image"] = [new($"Package_for_RollupFix{Token}26100.7462.1.5") { State = 112, Kb = 5072033 }];
                return Task.FromResult(FakeProcessRunner.Ok());
            })
            .On("kb5049624", FakeProcessRunner.Exit(5), FakeProcessRunner.Ok());
        var plan = TestPlans.Plan(TestPlans.Step("updates", [.. new[] { first, second }.Select(f => Action(f) with { Guard = Guard(f) })]));
        var executor = new PlanExecutor(runner, new InMemoryFileSystem(), new FakeDismService(), services: new Services(inventory, Cache()));

        Assert.Equal("updates", (await executor.ExecuteAsync(plan)).ResumeStepId);
        runner.Requests.Clear();
        var resumed = await executor.ExecuteAsync(plan, new ExecutionOptions { StartAtStepId = "updates" });

        Assert.True(resumed.Success, resumed.Error);
        Assert.DoesNotContain(runner.CommandLines, c => c.Contains("kb5072033", StringComparison.Ordinal));
        Assert.Contains(runner.CommandLines, c => c.Contains("kb5049624", StringComparison.Ordinal));
    }

    private sealed class Services(params object[] all) : IServiceProvider
    {
        public object? GetService(Type serviceType) => all.FirstOrDefault(serviceType.IsInstanceOfType);
    }

    private PackageCache Cache() => new(Path.Combine(_directory.FullName, "cache"));

    private string Save(string name, byte[] content) => RealFiles.Write(_directory.FullName, name, content);

    /// <summary>Chemin du disque : les plans, eux, n'ont que des chemins Windows.</summary>
    private static UpdateFileInfo Info(string file) => UpdateClassifier.Classify(file, UpdateKind.Cumulative) with { Path = file };

    private static UpdatePackageGuard Guard(string file) => new("/image", [new PackageCall(Info(file), Arguments(file))]);

    private static string Arguments(string file) => $"/Image:\"/image\" /Add-Package /PackagePath:\"{file}\"";

    private static RunProcessAction Action(string file) => new("dism.exe", Arguments(file));
}
