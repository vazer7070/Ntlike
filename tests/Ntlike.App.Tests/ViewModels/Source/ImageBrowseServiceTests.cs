using Ntlike.App.Services;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;

namespace Ntlike.App.Tests.ViewModels.Source;

public sealed class ImageBrowseServiceTests
{
    private const string Wim = SourceTestBench.MediaInstallWim;
    private const string Esd = SourceTestBench.MediaFolder + @"\sources\install.esd";
    private const string Browse = SourceTestBench.BrowseDirectory;

    private static BrowseRequest Request(string file = Wim, SourceKind kind = SourceKind.Wim, bool readOnly = true) =>
        new(file, kind, SourceTestBench.Edition(6, "Windows 11 Professionnel", "Professional"), readOnly);

    [Fact]
    public void MountsReadOnlyInTheBrowseFolder() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        var service = bench.Host.Get<ImageBrowseService>();
        var steps = new List<SourceProgress>();

        var state = await service.MountAsync(Request(), new ImmediateProgress<SourceProgress>(steps.Add));

        Assert.Equal(["GetMountedImages", $"Mount {Wim} 6 {Browse} readOnly=True"], bench.Dism.Calls);
        Assert.Same(state, bench.Session.Mounted);
        Assert.Equal(new MountedImageState(Wim, 6, Browse, true, state.Info), state);
        Assert.Equal("Windows 11 Professionnel", state.DisplayName);
        Assert.Equal(1, bench.ContentsChangedCount);
        Assert.True(bench.Files.DirectoryExists(Browse));
        Assert.False(service.IsTemporaryImage);

        // Le montage ne s'interrompt pas : l'interface désactive « Annuler » pendant ce temps.
        Assert.Contains(steps, s => s is { CanCancel: false, Percent: 100 });
    });

    [Fact]
    public void ReadWriteIsOnlyOnRequest() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();

        var state = await bench.Host.Get<ImageBrowseService>().MountAsync(Request(readOnly: false));

        Assert.False(state.ReadOnly);
        Assert.Contains($"Mount {Wim} 6 {Browse} readOnly=False", bench.Dism.Calls);
    });

    [Theory]
    [InlineData(SourceKind.Esd, "install.esd")]
    [InlineData(SourceKind.Swm, "install.swm")]
    public void CompressedImagesAreExportedFirstThenDeleted(SourceKind kind, string name) => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        var source = SourceTestBench.MediaFolder + @"\sources\" + name;
        var service = bench.Host.Get<ImageBrowseService>();

        var state = await service.MountAsync(Request(source, kind, readOnly: false));

        var export = Assert.Single(bench.DismCalls("Run "));
        Assert.StartsWith($"Run /Export-Image /SourceImageFile:\"{source}\"", export, StringComparison.Ordinal);
        Assert.Contains("/SourceIndex:6", export);
        Assert.Contains("/Compress:Fast", export, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(kind == SourceKind.Swm, export.Contains(@"\sources\install*.swm", StringComparison.Ordinal));
        Assert.StartsWith(SourceTestBench.TemporaryDirectory + @"\install-6-", state.ImageFile, StringComparison.Ordinal);
        Assert.Equal(1, state.Index);
        Assert.True(state.ReadOnly);
        Assert.Equal(6, state.Info?.Index);
        Assert.True(service.IsTemporaryImage);

        bench.Files.AddFile(state.ImageFile);
        await service.UnmountAsync();

        Assert.Null(bench.Session.Mounted);
        Assert.False(bench.Files.FileExists(state.ImageFile));
        Assert.False(service.IsTemporaryImage);
    });

    [Fact]
    public void UnmountByAnotherPageAlsoDeletesTheTemporaryImage() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        var service = bench.Host.Get<ImageBrowseService>();
        var state = await service.MountAsync(Request(Esd, SourceKind.Esd));
        bench.Files.AddFile(state.ImageFile);

        // La page « Appliquer » démonte avec DISM puis libère la session, sans passer par ce service.
        bench.Session.Mounted = null;

        Assert.False(bench.Files.FileExists(state.ImageFile));
        Assert.False(service.IsTemporaryImage);
        Assert.True(service.ConfirmClose());
        Assert.Empty(bench.Dialogs.Messages);
    });

    [Fact]
    public void CancelledExportDeletesThePartialFile() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        using var cancellation = new CancellationTokenSource();
        var service = bench.Host.Get<ImageBrowseService>();
        var progress = new ImmediateProgress<SourceProgress>(p =>
        {
            if (p.Message.StartsWith("Export", StringComparison.Ordinal))
            {
                Assert.True(p.CanCancel);
                bench.Dism.Delay = TimeSpan.FromMinutes(5);
                cancellation.CancelAfter(20);
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.MountAsync(Request(Esd, SourceKind.Esd), progress, cancellation.Token));

        Assert.Null(bench.Session.Mounted);
        Assert.Empty(bench.DismCalls("Mount "));
        Assert.DoesNotContain(bench.Files.Files.Keys, f => f.StartsWith(SourceTestBench.TemporaryDirectory, StringComparison.OrdinalIgnoreCase));
    });

    [Fact]
    public void FailedMountLeavesNothingBehind() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        var service = bench.Host.Get<ImageBrowseService>();
        var progress = new ImmediateProgress<SourceProgress>(p =>
        {
            if (p.Message.StartsWith("Montage", StringComparison.Ordinal))
            {
                foreach (var destination in bench.DismCalls("Run ").Select(c => c.Split("/DestinationImageFile:\"")[1].Split('"')[0]))
                {
                    bench.Files.AddFile(destination);
                }

                bench.Dism.FailNext = new DismException("Échec du montage", 1392, "0xc1420127", string.Empty, "Déjà montée");
            }
        });

        await Assert.ThrowsAsync<DismException>(() => service.MountAsync(Request(Esd, SourceKind.Esd), progress));

        Assert.Null(bench.Session.Mounted);
        Assert.Empty(bench.Files.Files);
        Assert.Equal(0, bench.ContentsChangedCount);
    });

    [Fact]
    public void HealthyMountOfTheSameEditionIsReused() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        bench.Dism.Mounted.Add(new MountedImageInfo { MountDir = Browse, ImageFile = Wim.ToUpperInvariant(), Index = 6, ReadWrite = false, Status = "Ok" });

        var state = await bench.Host.Get<ImageBrowseService>().MountAsync(Request());

        Assert.Equal(Browse, state.MountDirectory);
        Assert.Empty(bench.DismCalls("Mount "));
        Assert.Same(state, bench.Session.Mounted);
    });

    [Fact]
    public void OccupiedBrowseFoldersAreSkipped() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        bench.Dism.Mounted.Add(new MountedImageInfo { MountDir = Browse, ImageFile = @"D:\autre.wim", Index = 1, Status = "Invalid" });
        bench.Files.Directories.Add(Browse + @"2\Windows");
        bench.Files.Directories.Add(Browse + "2");

        var state = await bench.Host.Get<ImageBrowseService>().MountAsync(Request());

        Assert.Equal(Browse + "3", state.MountDirectory);
    });

    [Fact]
    public void NoFreeBrowseFolderIsExplained() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        foreach (var suffix in new[] { "", "2", "3", "4", "5", "6", "7", "8", "9" })
        {
            bench.Files.AddFile(Browse + suffix + @"\reste.txt");
        }

        var error = await Assert.ThrowsAsync<SourceOperationException>(() => bench.Host.Get<ImageBrowseService>().MountAsync(Request()));

        Assert.Contains("Espace de travail", error.Explanation);
    });

    [Fact]
    public void OnlyOneEditionIsMountedAtATime() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        var service = bench.Host.Get<ImageBrowseService>();
        await service.MountAsync(Request());

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.MountAsync(Request()));

        Assert.Single(bench.DismCalls("Mount "));
    });

    [Fact]
    public void CommitNeedsAReadWriteMount() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        var service = bench.Host.Get<ImageBrowseService>();
        await service.MountAsync(Request());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UnmountAsync(commit: true));
        await service.UnmountAsync();
        await service.MountAsync(Request(readOnly: false));

        await service.UnmountAsync(commit: true);

        Assert.Equal([$"Unmount {Browse} commit=False", $"Unmount {Browse} commit=True"], bench.DismCalls("Unmount"));
        Assert.Null(bench.Session.Mounted);
        Assert.Equal(4, bench.ContentsChangedCount);

        // Plus rien à démonter : sans effet.
        await service.UnmountAsync();
        Assert.Equal(2, bench.DismCalls("Unmount").Count);
    });

    [Theory]
    [InlineData("Ok", true)]
    [InlineData("Invalid", false)]
    public void FailedUnmountKeepsTheSessionOnlyWhileTheMountIsHealthy(string status, bool stillMounted) => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        var service = bench.Host.Get<ImageBrowseService>();
        await service.MountAsync(Request());
        bench.Dism.Mounted[0].Status = status;
        bench.Dism.FailNext = new DismException("Fichiers ouverts", 5, "0xc1420117", string.Empty, "Fermez l'Explorateur");

        await Assert.ThrowsAsync<DismException>(() => service.UnmountAsync());

        Assert.Equal(stillMounted, bench.Session.IsMounted);
    });

    [Fact]
    public void ClosingAsksThenUnmountsBeforeEjectingTheIso() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddIso();
        await bench.Host.Get<SourceInspector>().LoadAsync(SourceTestBench.IsoFile);
        await bench.Host.Get<ImageBrowseService>().MountAsync(Request(@"E:\sources\install.wim", readOnly: false));
        var lifetime = bench.Host.Get<AppLifetime>();
        var busy = bench.Host.Get<BusyService>();
        var shown = new List<string?>();
        busy.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BusyService.Message))
            {
                shown.Add(busy.Message);
            }
        };
        var order = new List<string>();
        bench.Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ProjectSession.Mounted))
            {
                order.Add($"démonté, éjections : {bench.CountDismounts()}");
            }
        };

        bench.Dialogs.ConfirmAnswer = false;
        Assert.False(lifetime.CanClose());
        bench.Dialogs.ConfirmAnswer = true;
        Assert.True(lifetime.CanClose());
        Assert.Empty(await lifetime.ShutdownAsync(TimeSpan.FromMinutes(1)));

        Assert.Equal(["Démontage de l'image…"], shown);
        Assert.Equal(["démonté, éjections : 0"], order);
        Assert.Equal(1, bench.CountDismounts());
        Assert.Contains($"Unmount {Browse} commit=False", bench.Dism.Calls);
        Assert.All(bench.Dialogs.Messages, m => Assert.Contains("seront perdues", m.Message));
    });

    [Fact]
    public void ClosingWithAReadOnlyImageAsksNothing() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        await bench.Host.Get<ImageBrowseService>().MountAsync(Request());

        Assert.True(bench.Host.Get<AppLifetime>().CanClose());
        Assert.Empty(bench.Dialogs.Messages);
    });

    [Fact]
    public void ClosingWithoutImageAsksNothing()
    {
        using var bench = new SourceTestBench();
        _ = bench.Host.Get<ImageBrowseService>();

        Assert.True(bench.Host.Get<AppLifetime>().CanClose());
        Assert.Empty(bench.Dialogs.Messages);
    }

    [Fact]
    public void LeftoversListEverythingExceptTheCurrentImage() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        var service = bench.Host.Get<ImageBrowseService>();
        await service.MountAsync(Request());
        bench.Dism.Mounted.Add(new MountedImageInfo { MountDir = Browse + "2", ImageFile = Wim, Index = 1, Status = "Needs Remount" });
        bench.Dism.Mounted.Add(new MountedImageInfo { MountDir = @"C:\NTLike\Mount\Install", ImageFile = @"C:\NTLike\Media\sources\install.wim", Index = 1, ReadWrite = true, Status = "Invalid" });
        bench.Dism.Mounted.Add(new MountedImageInfo { MountDir = @"D:\MDT\Mount", ImageFile = @"D:\MDT\boot.wim", Index = 1, ReadWrite = true, Status = "Ok" });
        bench.Files.Directories.Add(@"C:\NTLike\Mount\Boot\Windows");

        var leftovers = await service.FindLeftoversAsync();

        Assert.Equal(
            [
                (Browse + "2", LeftoverKind.NeedsRemount, true, true),
                (@"C:\NTLike\Mount\Install", LeftoverKind.Invalid, true, false),
                (@"D:\MDT\Mount", LeftoverKind.Mounted, false, false),
                (@"C:\NTLike\Mount\Boot", LeftoverKind.OrphanFolder, true, false),
            ],
            leftovers.Select(l => (l.MountDirectory, l.Kind, l.IsInWorkspace, l.IsBrowseFolder)));
    });

    [Fact]
    public void UnusedTemporaryImagesAreDeletedDuringTheSearch() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        const string Used = SourceTestBench.TemporaryDirectory + @"\utilise.wim";
        const string Unused = SourceTestBench.TemporaryDirectory + @"\oublie.wim";
        bench.Files.AddFile(Used).AddFile(Unused);
        bench.Dism.Mounted.Add(new MountedImageInfo { MountDir = Browse, ImageFile = Used, Index = 1, Status = "Ok" });

        await bench.Host.Get<ImageBrowseService>().FindLeftoversAsync();

        Assert.True(bench.Files.FileExists(Used));
        Assert.False(bench.Files.FileExists(Unused));
        Assert.Contains("oublie.wim", bench.LogText);
    });

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void LeftoversAreNotSearchedWithoutDism(bool windows, bool elevated) => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        bench.Machine.IsWindows = windows;
        bench.Machine.IsElevated = elevated;

        Assert.Empty(await bench.Host.Get<ImageBrowseService>().FindLeftoversAsync());
        Assert.Empty(bench.Dism.Calls);
    });

    [Fact]
    public void ResumingRemountsWhenNeededAndIdentifiesTheEdition() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        var service = bench.Host.Get<ImageBrowseService>();
        bench.Dism.Mounted.Add(new MountedImageInfo { MountDir = Browse, ImageFile = Wim, Index = 5, Status = "Needs Remount" });
        var leftover = Assert.Single(await service.FindLeftoversAsync());

        var state = await service.ResumeAsync(leftover);

        Assert.Contains($"Remount {Browse}", bench.Dism.Calls);
        Assert.Equal("Windows 11 Entreprise", state.DisplayName);
        Assert.True(state.ReadOnly);
        Assert.Same(state, bench.Session.Mounted);
        Assert.Empty(await service.FindLeftoversAsync());
    });

    [Fact]
    public void ResumedTemporaryImageIsDeletedAfterUse() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        const string Temporary = SourceTestBench.TemporaryDirectory + @"\install-6-20260101000000.wim";
        bench.Files.AddFile(Temporary);
        bench.Dism.Mounted.Add(new MountedImageInfo { MountDir = Browse, ImageFile = Temporary, Index = 1, Status = "Ok" });
        var service = bench.Host.Get<ImageBrowseService>();
        var leftover = Assert.Single(await service.FindLeftoversAsync());

        var state = await service.ResumeAsync(leftover);

        Assert.Equal("Édition 1", state.DisplayName);
        Assert.True(service.IsTemporaryImage);
        await service.UnmountAsync();
        Assert.False(bench.Files.FileExists(Temporary));
    });

    [Fact]
    public void DiscardingABrokenMountFallsBackToCleanup() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        var service = bench.Host.Get<ImageBrowseService>();
        var invalid = new LeftoverMount { MountDirectory = Browse, ImageFile = Wim, Index = 6, Kind = LeftoverKind.Invalid, IsInWorkspace = true };
        bench.Dism.FailNext = new DismException("Montage endommagé", 1, "0xc1420117", string.Empty);

        await service.DiscardAsync(invalid);

        Assert.Equal([$"Unmount {Browse} commit=False", "CleanupMountpoints"], bench.Dism.Calls);

        // Un montage sain qui refuse le démontage n'est pas nettoyé de force : l'erreur est montrée.
        bench.Dism.FailNext = new DismException("Fichiers ouverts", 1, "0xc1420117", string.Empty);
        await Assert.ThrowsAsync<DismException>(() => service.DiscardAsync(invalid with { Kind = LeftoverKind.Mounted }));
    });

    [Fact]
    public void OrphanFolderIsCleanedThenDeleted() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        bench.Files.AddFile(Browse + @"\Windows\System32\notepad.exe");
        var service = bench.Host.Get<ImageBrowseService>();
        var orphan = Assert.Single(await service.FindLeftoversAsync());

        await service.DiscardAsync(orphan);

        Assert.Equal(["GetMountedImages", "CleanupMountpoints"], bench.Dism.Calls);
        Assert.False(bench.Files.DirectoryExists(Browse));
        Assert.Empty(await service.FindLeftoversAsync());
    });

    [Fact]
    public void MountDemandsWindowsAndAdministratorRights() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        bench.Machine.IsElevated = false;
        var service = bench.Host.Get<ImageBrowseService>();

        await Assert.ThrowsAsync<SourceOperationException>(() => service.MountAsync(Request()));
        await Assert.ThrowsAsync<SourceOperationException>(() => service.CleanupAsync());

        Assert.Empty(bench.Dism.Calls);
    });
}
