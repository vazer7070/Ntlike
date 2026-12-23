using Ntlike.App.Services;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.Core.Execution;

namespace Ntlike.App.Tests.ViewModels.Source;

public sealed class IsoMountServiceTests
{
    [Fact]
    public void MountReturnsTheDriveOfTheIso() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddIso();
        var service = bench.Host.Get<IsoMountService>();

        var mount = await service.MountAsync(SourceTestBench.IsoFile);

        Assert.Equal(@"E:\", mount.RootPath);
        Assert.Equal("CCCOMA_X64FRE_FR-FR_DV9", mount.VolumeLabel);
        Assert.False(mount.WasAlreadyAttached);
        Assert.Null(mount.AssignedLetter);
        Assert.Equal(mount, Assert.Single(service.Active));
    });

    [Fact]
    public void DismountEjectsOnlyWhatNtlikeAttached() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddIso();
        var service = bench.Host.Get<IsoMountService>();
        await service.MountAsync(SourceTestBench.IsoFile);

        Assert.True(await service.DismountAsync(SourceTestBench.IsoFile));

        var request = Assert.Single(bench.Processes.Requests, SourceTestBench.IsDismount);
        Assert.Contains("$eject = $true", request.Arguments);
        Assert.Empty(service.Active);

        // Un second appel n'a plus rien à éjecter.
        Assert.True(await service.DismountAsync(SourceTestBench.IsoFile));
        Assert.Equal(1, bench.CountDismounts());
    });

    [Fact]
    public void IsoOpenedByTheUserIsReusedAndLeftInPlace() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddIso(alreadyAttached: true);
        var service = bench.Host.Get<IsoMountService>();

        var mount = await service.MountAsync(SourceTestBench.IsoFile);
        await service.DismountAllAsync();

        Assert.True(mount.WasAlreadyAttached);
        Assert.Equal(0, bench.CountDismounts());
        Assert.Empty(service.Active);
    });

    [Fact]
    public void IsoReopenedByNtlikeStaysItsOwn() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        bench.Files.AddFile(SourceTestBench.IsoFile);
        var attached = false;
        bench.Processes.When(SourceTestBench.IsMount, _ =>
        {
            var output = SourceTestBench.Result(new { status = "ok", root = @"F:\", alreadyAttached = attached });
            attached = true;
            return new ProcessResult(0, output, string.Empty, TimeSpan.Zero);
        });
        bench.Processes.When(SourceTestBench.IsDismount, stdout: SourceTestBench.Result(new { status = "ok" }));
        var service = bench.Host.Get<IsoMountService>();

        await service.MountAsync(SourceTestBench.IsoFile);
        var second = await service.MountAsync(SourceTestBench.IsoFile);

        Assert.False(second.WasAlreadyAttached);
        Assert.Single(service.Active);
        await service.DismountAllAsync();
        Assert.Equal(1, bench.CountDismounts());
    });

    [Fact]
    public void LetterAssignedByNtlikeIsRemovedEvenWhenTheIsoStaysAttached() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddIso(alreadyAttached: true, assignedLetter: "Z");
        var service = bench.Host.Get<IsoMountService>();

        await service.MountAsync(SourceTestBench.IsoFile);
        await service.DismountAllAsync();

        var request = Assert.Single(bench.Processes.Requests, SourceTestBench.IsDismount);
        Assert.Contains("$assigned = 'Z'", request.Arguments);
        Assert.Contains("$eject = $false", request.Arguments);
    });

    [Theory]
    [InlineData("HRESULT 0x80070005,Mount-DiskImage", "0x80070005", "Accès refusé")]
    [InlineData("HRESULT 0xc03a001a,Mount-DiskImage", "0xC03A001A", "disque NTFS")]
    [InlineData("HRESULT 0x80070570,Mount-DiskImage", "0x80070570", "endommagé")]
    [InlineData("AutreErreur", "0x80070020", "utilisé par un autre programme")]
    public void WindowsErrorsAreExplained(string errorId, string code, string expectedAdvice) => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        bench.Files.AddFile(SourceTestBench.IsoFile);
        bench.Processes.When(
            SourceTestBench.IsMount,
            stdout: SourceTestBench.Result(new { status = "error", message = "Échec à l'ouverture.", code = errorId == "AutreErreur" ? code : "0x80131501", errorId }));

        var error = await Assert.ThrowsAsync<SourceOperationException>(() => bench.Host.Get<IsoMountService>().MountAsync(SourceTestBench.IsoFile));

        Assert.Contains("Échec à l'ouverture", error.Message);
        Assert.Contains(code, error.Message);
        Assert.Contains(expectedAdvice, error.Explanation);
        Assert.Empty(bench.Host.Get<IsoMountService>().Active);
    });

    [Theory]
    [InlineData("ntlike:not-found", "introuvable")]
    [InlineData("ntlike:no-volume", "ISO illisible")]
    [InlineData("ntlike:no-letter", "lettre de lecteur")]
    public void ScriptMarkersBecomeFrenchMessages(string marker, string expected) => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        bench.Processes.When(SourceTestBench.IsMount, stdout: SourceTestBench.Result(new { status = "error", message = marker, code = "0x80131501", errorId = marker }));

        var error = await Assert.ThrowsAsync<SourceOperationException>(() => bench.Host.Get<IsoMountService>().MountAsync(SourceTestBench.IsoFile));

        Assert.Contains(expected, error.Message);
        Assert.DoesNotContain("ntlike:", SourceErrors.Describe(error));
        Assert.False(string.IsNullOrWhiteSpace(error.Explanation));
    });

    [Fact]
    public void MissingResultReportsTheExitCodeAndPowerShellMessage() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        bench.Processes.When(SourceTestBench.IsMount, exitCode: 1, stdout: "Rien d'utile", stderr: "#< CLIXML\r\nL'exécution de scripts est désactivée.");

        var error = await Assert.ThrowsAsync<SourceOperationException>(() => bench.Host.Get<IsoMountService>().MountAsync(SourceTestBench.IsoFile));

        Assert.Contains("code 1", error.Message);
        Assert.Contains("L'exécution de scripts est désactivée.", error.Explanation);
    });

    [Fact]
    public void TimeoutAndMissingPowerShellAreExplained() => UiThread.Run(async () =>
    {
        using var slow = new SourceTestBench();
        slow.Processes.When(SourceTestBench.IsMount, _ => new ProcessResult(-1, string.Empty, string.Empty, TimeSpan.FromMinutes(3)) { TimedOut = true });
        var timeout = await Assert.ThrowsAsync<SourceOperationException>(() => slow.Host.Get<IsoMountService>().MountAsync(SourceTestBench.IsoFile));
        Assert.Contains("trop longue", timeout.Message);

        using var missing = new SourceTestBench();
        missing.Processes.When(SourceTestBench.IsMount, _ => throw new InvalidOperationException("powershell.exe introuvable"));
        var absent = await Assert.ThrowsAsync<SourceOperationException>(() => missing.Host.Get<IsoMountService>().MountAsync(SourceTestBench.IsoFile));
        Assert.Contains("powershell.exe introuvable", absent.Message);
        Assert.Contains("Extrayez l'ISO", absent.Explanation);
    });

    [Fact]
    public void FailedEjectionIsLoggedAndDoesNotThrow() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        bench.Files.AddFile(SourceTestBench.IsoFile);
        bench.Processes.When(SourceTestBench.IsMount, stdout: SourceTestBench.Result(new { status = "ok", root = @"E:\" }));
        bench.Processes.When(SourceTestBench.IsDismount, stdout: SourceTestBench.Result(new { status = "error", message = "Périphérique occupé", code = "0x800700AA", errorId = "x" }));
        var service = bench.Host.Get<IsoMountService>();
        await service.MountAsync(SourceTestBench.IsoFile);

        Assert.False(await service.DismountAsync(SourceTestBench.IsoFile));

        Assert.Contains("n'a pas pu être éjecté", bench.LogText);
        Assert.Contains("Périphérique occupé", bench.LogText);
    });

    [Fact]
    public void CancellationBeforeTheScriptStartsNothing() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddIso();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bench.Host.Get<IsoMountService>().MountAsync(SourceTestBench.IsoFile, cancellation.Token));

        Assert.Empty(bench.Processes.Requests);
    });

    [Fact]
    public void CancellationDuringTheScriptEjectsTheIso() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        using var cancellation = new CancellationTokenSource();
        bench.Processes.When(SourceTestBench.IsMount, _ =>
        {
            cancellation.Cancel();
            return new ProcessResult(0, SourceTestBench.Result(new { status = "ok", root = @"E:\" }), string.Empty, TimeSpan.Zero);
        });
        bench.Processes.When(SourceTestBench.IsDismount, stdout: SourceTestBench.Result(new { status = "ok" }));
        var service = bench.Host.Get<IsoMountService>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.MountAsync(SourceTestBench.IsoFile, cancellation.Token));

        Assert.Equal(1, bench.CountDismounts());
        Assert.Empty(service.Active);
    });

    [Fact]
    public void NothingRunsOutsideWindows() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddIso();
        bench.Machine.IsWindows = false;

        await Assert.ThrowsAsync<SourceOperationException>(() => bench.Host.Get<IsoMountService>().MountAsync(SourceTestBench.IsoFile));

        Assert.Empty(bench.Processes.Requests);
    });

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("NTLIKE-RESULT:pas du base64 !")]
    [InlineData("NTLIKE-RESULT:cGFzIGR1IEpTT04=")]
    public void UnreadableOutputHasNoResult(string? output) => Assert.Null(IsoMountService.ParseResult(output));

    [Fact]
    public void LiteralDoublesEveryKindOfApostrophe() =>
        Assert.Equal("'L''été d’’ici ‘‘x‚‚‛‛'", IsoScripts.Literal("L'été d’ici ‘x‚‛"));
}
