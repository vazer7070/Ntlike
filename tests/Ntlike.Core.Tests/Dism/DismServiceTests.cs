using System.Globalization;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Tests.Execution;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Dism;

public class DismServiceTests
{
    private const string Ok = "The operation completed successfully.\r\n";

    private static (DismService Service, FakeDismRunner Runner) Create(DismServiceOptions? options = null, string dismPath = @"C:\ADK\dism.exe")
    {
        var runner = new FakeDismRunner();
        return (new DismService(runner, dismPath, options ?? new DismServiceOptions()), runner);
    }

    [Fact]
    public void Constructor_ValidatesArguments()
    {
        Assert.Throws<ArgumentNullException>(() => new DismService(null!));
        Assert.Throws<ArgumentException>(() => new DismService(new FakeDismRunner(), " "));
        Assert.Throws<ArgumentNullException>(() => new DismService(new FakeDismRunner(), "dism.exe", null!));
    }

    [Fact]
    public void DefaultConstructor_UsesDismExeAndDefaultOptions()
    {
        var service = new DismService(new FakeDismRunner());

        Assert.Equal("dism.exe", service.DismPath);
        Assert.Null(service.Options.LogPath);
    }

    [Fact]
    public async Task RunAsync_AppendsEnglishAndUsesConfiguredDism()
    {
        var (service, runner) = Create();

        var result = await service.RunAsync("/Get-MountedImageInfo");

        var request = Assert.Single(runner.Requests);
        Assert.Equal(@"C:\ADK\dism.exe", request.FileName);
        Assert.Equal("/Get-MountedImageInfo /English", request.Arguments);
        Assert.Equal(0, result.ExitCode);
        Assert.False(result.RebootRequired);
        Assert.Equal(Ok, result.Output);
    }

    [Theory]
    [InlineData("/english /Get-MountedImageInfo", "/english /Get-MountedImageInfo")]
    [InlineData("  /Get-MountedImageInfo /ENGLISH  ", "/Get-MountedImageInfo /ENGLISH")]
    [InlineData("/Get-MountedImageInfo /EnglishOnly", "/Get-MountedImageInfo /EnglishOnly /English")]
    public void GetEffectiveArguments_AddsEnglishOnlyWhenMissing(string arguments, string expected)
    {
        var (service, _) = Create();

        Assert.Equal(expected, service.GetEffectiveArguments(arguments));
    }

    [Fact]
    public void GetEffectiveArguments_AddsConfiguredGlobalOptions()
    {
        var (service, _) = Create(new DismServiceOptions
        {
            LogPath = @"C:\NTLike\Logs\dism.log",
            LogLevel = 9,
            ScratchDirectory = @"C:\NTLike\Scratch",
        });

        Assert.Equal(
            @"/Image:""C:\M"" /Get-Packages /English /LogPath:""C:\NTLike\Logs\dism.log"" /LogLevel:4 /ScratchDir:""C:\NTLike\Scratch""",
            service.GetEffectiveArguments(@"/Image:""C:\M"" /Get-Packages"));
        Assert.Equal(
            @"/Online /Get-Features /English /LogPath:""C:\NTLike\Logs\dism.log"" /LogLevel:4 /ScratchDir:""C:\NTLike\Scratch""",
            service.GetEffectiveArguments("/Online /Get-Features"));

        // Pas de /ScratchDir hors maintenance d'une image ; options déjà présentes conservées telles quelles.
        Assert.Equal(
            @"/Get-ImageInfo /ImageFile:""C:\a.wim"" /English /LogPath:""C:\NTLike\Logs\dism.log"" /LogLevel:4",
            service.GetEffectiveArguments(@"/Get-ImageInfo /ImageFile:""C:\a.wim"""));
        Assert.Equal(
            @"/Image:""C:\M"" /Get-Drivers /LogPath:""D:\autre.log"" /ScratchDir:""D:\S"" /LogLevel:2 /English",
            service.GetEffectiveArguments(@"/Image:""C:\M"" /Get-Drivers /LogPath:""D:\autre.log"" /ScratchDir:""D:\S"" /LogLevel:2"));
    }

    [Fact]
    public async Task RunAsync_StreamsProgressAndLinesIncludingCarriageReturnRedraws()
    {
        var (service, runner) = Create();
        runner.Returns(0, DismSamples.ProgressRedraw);
        var progress = new RecordingProgress<double>();
        var lines = new RecordingProgress<string>();

        await service.RunAsync("/Online /Cleanup-Image /RestoreHealth", progress, lines);

        Assert.Equal([4.0, 10.0, 45.5, 100.0], progress.Values);
        Assert.Equal(["The restore operation completed successfully.", "The operation completed successfully."], lines.Values);
    }

    [Fact]
    public async Task RunAsync_DeduplicatesRepeatedProgressButKeepsNewBars()
    {
        var (service, runner) = Create();
        runner.Returns(0, "[== 10.0% ]\r[== 10.0% ]\r[===== 20.0% ]\n[ 0.0% ]\r[== 10.0% ]\nThe operation completed successfully.\n");
        var progress = new RecordingProgress<double>();

        await service.RunAsync("/Image:C:\\M /Add-Package /PackagePath:C:\\u", progress);

        Assert.Equal([10.0, 20.0, 0.0, 10.0], progress.Values);
    }

    [Fact]
    public async Task RunAsync_RebootRequired_IsSuccess()
    {
        var (service, runner) = Create();
        runner.Returns(3010, "The operation completed successfully.\r\nRestart Windows to complete this operation.\r\n");

        var result = await service.RunAsync("/Online /Enable-Feature /FeatureName:NetFx3");

        Assert.True(result.RebootRequired);
        Assert.Equal(3010, result.ExitCode);
    }

    [Fact]
    public async Task RunAsync_RebootInitiated_IsSuccessOnlineOnly()
    {
        var (service, runner) = Create();
        runner.Returns(1641, "The operation completed successfully.\r\n");
        runner.Returns(1641, "The operation completed successfully.\r\n");

        var result = await service.RunAsync("/Online /Add-Package /PackagePath:C:\\u.cab");
        var offline = await Assert.ThrowsAsync<DismException>(() => service.RunAsync("/Image:C:\\M /Add-Package /PackagePath:C:\\u.cab"));

        Assert.True(result.RebootRequired);
        Assert.Equal(1641, offline.ExitCode);
    }

    [Fact]
    public async Task RunAsync_Failure_ThrowsExplainedDismException()
    {
        var (service, runner) = Create(new DismServiceOptions { LogPath = @"C:\NTLike\Logs\dism.log" });
        var output = DismSamples.Crlf(DismSamples.Read("error-source-missing-sa.txt"));
        runner.Returns(unchecked((int)0x800F081F), output);

        var ex = await Assert.ThrowsAsync<DismException>(() => service.RunAsync("/Image:\"C:\\M\" /Enable-Feature /FeatureName:NetFx3 /All"));

        Assert.Equal(-2146498529, ex.ExitCode);
        Assert.Equal("0x800f081f", ex.ErrorCode);
        Assert.Equal(output, ex.Output);
        Assert.StartsWith("L'opération DISM /Enable-Feature a échoué (erreur 0x800f081f, CBS_E_SOURCE_MISSING) : The source files could not be found.", ex.Message, StringComparison.Ordinal);
        Assert.EndsWith(@"Journal DISM : C:\NTLike\Logs\dism.log", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Solution : ", ex.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_FailureWithoutLogOption_CitesDefaultOrPassedLog()
    {
        var (service, runner) = Create();
        runner.Returns(87, "Error: 87\r\n\r\nThe option is unknown.\r\n").Returns(87, "Error: 87\r\n");

        var first = await Assert.ThrowsAsync<DismException>(() => service.RunAsync("/Get-Foo"));
        var second = await Assert.ThrowsAsync<DismException>(() => service.RunAsync(@"/Get-Foo /LogPath:""D:\l.log"""));

        Assert.EndsWith(@"Journal DISM : %WINDIR%\Logs\DISM\dism.log", first.Message, StringComparison.Ordinal);
        Assert.Contains("The option is unknown.", first.Message, StringComparison.Ordinal);
        Assert.EndsWith(@"Journal DISM : D:\l.log", second.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_StandardErrorIsPartOfOutput()
    {
        var (service, runner) = Create();
        runner.Returns(5, "Deployment Image Servicing and Management tool\r\n", "Error: 5\r\n\r\nAccess is denied.\r\n");

        var ex = await Assert.ThrowsAsync<DismException>(() => service.RunAsync("/Get-MountedImageInfo"));

        Assert.Equal("5", ex.ErrorCode);
        Assert.Equal("Deployment Image Servicing and Management tool\r\nError: 5\r\n\r\nAccess is denied.\r\n", ex.Output);
        Assert.Contains("ERROR_ACCESS_DENIED", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_EmptyResult_FallsBackToStreamedLines()
    {
        var (service, runner) = Create();
        runner.Returns(new FakeDismResponse(0, "Mounted images:\r\n\r\nNo mounted images found.\r\n" + Ok) { OmitOutputInResult = true });

        var result = await service.RunAsync("/Get-MountedImageInfo");

        Assert.Contains("No mounted images found.", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_Timeout_ThrowsDismException()
    {
        var (service, runner) = Create(new DismServiceOptions { Timeout = TimeSpan.FromMinutes(5) });
        runner.Returns(new FakeDismResponse(-1, "[=== 12.0% ]") { TimedOut = true });

        var ex = await Assert.ThrowsAsync<DismException>(() => service.RunAsync("/Image:C:\\M /Get-Packages"));

        Assert.Contains("interrompu après 5:00 (délai maximal)", ex.Message, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromMinutes(5), runner.Requests[0].Timeout);
        Assert.Null(ex.ErrorCode);
    }

    [Fact]
    public async Task RunAsync_CancelledBeforeStart_DoesNotRun()
    {
        var (service, runner) = Create();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.MountAsync(@"C:\a.wim", 1, @"C:\M", false, null, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetPackagesAsync(DismImageRef.Offline(@"C:\M"), cts.Token));
        Assert.Empty(runner.Requests);
    }

    [Fact]
    public async Task MountOperations_AreNeverInterruptedOnceStarted()
    {
        var options = new DismServiceOptions { Timeout = TimeSpan.FromSeconds(30) };
        var (service, runner) = Create(options);
        using var cts = new CancellationTokenSource();
        runner.Returns(new FakeDismResponse(0, Ok) { During = cts.Cancel });

        await service.UnmountAsync(@"C:\M", commit: true, null, cts.Token);

        Assert.False(runner.Tokens[0].CanBeCanceled);
        Assert.Null(runner.Requests[0].Timeout);
    }

    [Fact]
    public async Task OtherOperations_ForwardCancellationAndTimeout()
    {
        var (service, runner) = Create(new DismServiceOptions { Timeout = TimeSpan.FromSeconds(30) });
        using var cts = new CancellationTokenSource();

        await service.RunAsync(@"/Image:C:\M /Add-Package /PackagePath:C:\maj.cab", cancellationToken: cts.Token);

        Assert.Equal(cts.Token, runner.Tokens[0]);
        Assert.Equal(TimeSpan.FromSeconds(30), runner.Requests[0].Timeout);
    }

    /// <summary>Arrêté net, DISM laisse les ruches de l'image chargées, et elle ne se démonte plus.</summary>
    [Fact]
    public async Task Reading_of_an_image_ends_before_its_cancellation_is_told()
    {
        var (service, runner) = Create(new DismServiceOptions { Timeout = TimeSpan.FromSeconds(30) });
        using var cts = new CancellationTokenSource();
        var wasStopped = true;
        runner.Returns(new FakeDismResponse(0, DismSamples.Read("get-packages-sa.txt"))
        {
            During = () =>
            {
                cts.Cancel();
                wasStopped = runner.Tokens[0].IsCancellationRequested;
            },
        });

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetPackagesAsync(DismImageRef.Offline(@"C:\M"), cts.Token));

        Assert.Equal(cts.Token, error.CancellationToken);
        Assert.False(wasStopped);
        Assert.Equal(TimeSpan.FromSeconds(30), runner.Requests[0].Timeout);
    }

    [Fact]
    public async Task Cancelled_reading_that_does_not_end_is_stopped()
    {
        var (service, runner) = Create(new DismServiceOptions { ReadingGrace = TimeSpan.FromMilliseconds(20) });
        using var cts = new CancellationTokenSource();
        runner.Returns(new FakeDismResponse(0, Ok)
        {
            During = () =>
            {
                cts.Cancel();
                Assert.True(runner.Tokens[0].WaitHandle.WaitOne(TimeSpan.FromMinutes(1)));
                runner.Tokens[0].ThrowIfCancellationRequested();
            },
        });

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetFeaturesAsync(DismImageRef.Offline(@"C:\M"), cts.Token));

        Assert.Equal(cts.Token, error.CancellationToken);
    }

    [Theory]
    [InlineData("/Image:C:\\M /Get-Features", true)]
    [InlineData("/English /Image:\"C:\\Mon image\" /Get-Packages /Format:Table", true)]
    [InlineData("/Image:C:\\M /Add-Package /PackagePath:x.msu", false)]
    [InlineData("/Online /Get-Features", false)]
    [InlineData("/Get-ImageInfo /ImageFile:a.wim", false)]
    public void IsImageReading_IsForReadingsOfAMountedImage(string arguments, bool expected) =>
        Assert.Equal(expected, DismService.IsImageReading(arguments));

    [Theory]
    [InlineData("/Mount-Image /ImageFile:a.wim /Index:1 /MountDir:C:\\M", true)]
    [InlineData("/Unmount-Image /MountDir:C:\\M /Discard", true)]
    [InlineData("/English /Commit-Image /MountDir:C:\\M", true)]
    [InlineData("/Remount-Image /MountDir:C:\\M", true)]
    [InlineData("/Cleanup-Mountpoints", true)]
    [InlineData("/Unmount-Wim /MountDir:C:\\M /Commit", true)]
    [InlineData("/Image:C:\\M /Add-Package /PackagePath:x.msu", false)]
    [InlineData("/Export-Image /SourceImageFile:a.wim /SourceIndex:1 /DestinationImageFile:b.wim", false)]
    [InlineData("/Get-MountedImageInfo", false)]
    public void IsUninterruptible_CoversMountOperations(string arguments, bool expected) =>
        Assert.Equal(expected, DismService.IsUninterruptible(arguments));

    [Fact]
    public async Task GetImageInfoAsync_Summary_ParsesAllEditions()
    {
        var (service, runner) = Create();
        runner.Returns(0, DismSamples.Crlf(DismSamples.Read("get-imageinfo-summary.txt")));

        var images = await service.GetImageInfoAsync(@"D:\sources\install.wim");

        Assert.Equal(@"/Get-ImageInfo /ImageFile:""D:\sources\install.wim"" /English", runner.LastArguments);
        Assert.Equal([1, 6], images.Select(i => i.Index));
        Assert.Equal("Windows 11 Pro", images[1].Name);
        Assert.False(images[1].HasDetails);
    }

    [Fact]
    public async Task GetImageInfoAsync_Index_ParsesDetails()
    {
        var (service, runner) = Create(new DismServiceOptions { DateCulture = CultureInfo.GetCultureInfo("en-US") });
        runner.Returns(0, DismSamples.Crlf(DismSamples.Read("get-imageinfo-detail.txt")));

        var image = await service.GetImageInfoAsync(@"D:\sources\install.wim", 6);

        Assert.Equal(@"/Get-ImageInfo /ImageFile:""D:\sources\install.wim"" /Index:6 /English", runner.LastArguments);
        Assert.Equal(6, image.Index);
        Assert.Equal(ImageArchitecture.Amd64, image.Architecture);
        Assert.Equal(26100, image.Build);
        Assert.Equal("Professional", image.EditionId);
        Assert.Equal(new DateTime(2024, 9, 6, 3, 44, 5), image.Created);
        Assert.Equal(["en-US"], image.Languages);
    }

    /// <summary>Texte vu sur un Windows américain (page 437) pour l'image d'évaluation française de Microsoft.</summary>
    [Theory]
    [InlineData("Version d’évaluation de Windows 11 Entreprise", "", "Version d'évaluation de Windows 11 Entreprise", "Version d’évaluation de Windows 11 Entreprise")]
    [InlineData("Windows 11 Pro", "Windows 11 Профессиональная", "Windows 11 ????????????????", "Windows 11 Профессиональная")]
    [InlineData("Windows 11 Pro", "", "Windows 11 Home", "Windows 11 Home")]
    public async Task GetImageInfoAsync_GivesTheNamesBackTheCharactersThatTheConsoleLacks(string name, string displayName, string shown, string expected)
    {
        using var folder = new TempDirectory();
        var file = folder.Combine("install.wim");
        await File.WriteAllBytesAsync(file, TestWim.CreateTranslated((name, displayName, "Enterprise")));
        var (service, runner) = Create();
        var output = $"Index : 1\r\nName : {shown}\r\n\r\n" + Ok;
        runner.Returns(0, output).Returns(0, output);

        var image = Assert.Single(await service.GetImageInfoAsync(file));
        var details = await service.GetImageInfoAsync(file, 1);

        Assert.Equal(expected, image.Name);
        Assert.Equal(expected, details.Name);
        Assert.Equal(displayName.Length > 0 ? name : null, image.ImageName);
    }

    [Theory]
    [InlineData("fr-FR", 9)]
    [InlineData("en-US", 6)]
    public async Task GetImageInfoAsync_AmbiguousDates_FollowConfiguredCulture(string culture, int expectedMonth)
    {
        var (service, runner) = Create(new DismServiceOptions { DateCulture = CultureInfo.GetCultureInfo(culture) });
        runner.Returns(0, "Index : 2\r\nName : X\r\nArchitecture : x64\r\nCreated : 06/09/2024 - 15:44:05\r\n\r\n" + Ok);

        var image = await service.GetImageInfoAsync(@"C:\a.wim", 2);

        Assert.Equal(expectedMonth, image.Created?.Month);
        Assert.Equal("06/09/2024 - 15:44:05", image.CreatedText);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Deployment Image Servicing and Management tool\r\nVersion: 10.0.26100.1\r\n\r\nThe operation completed successfully.\r\n")]
    public async Task GetImageInfoAsync_NoEdition_ThrowsDismException(string output)
    {
        var (service, runner) = Create();
        runner.Returns(0, output).Returns(0, output);

        var all = await Assert.ThrowsAsync<DismException>(() => service.GetImageInfoAsync(@"C:\a.wim"));
        var one = await Assert.ThrowsAsync<DismException>(() => service.GetImageInfoAsync(@"C:\a.wim", 3));

        Assert.Contains("n'a pas pu être analysée", all.Message, StringComparison.Ordinal);
        Assert.Contains("L'édition 3", one.Message, StringComparison.Ordinal);
        Assert.Equal(0, one.ExitCode);
    }

    [Fact]
    public async Task GetImageInfoAsync_ValidatesArguments()
    {
        var (service, _) = Create();

        await Assert.ThrowsAsync<ArgumentException>(() => service.GetImageInfoAsync(""));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.GetImageInfoAsync(@"C:\a.wim", 0));
    }

    [Fact]
    public async Task GetMountedImagesAsync_ParsesStatuses()
    {
        var (service, runner) = Create();
        runner.Returns(0, DismSamples.Read("get-mountedimageinfo.txt"));

        var mounted = await service.GetMountedImagesAsync();

        Assert.Equal("/Get-MountedImageInfo /English", runner.LastArguments);
        Assert.Equal(2, mounted.Count);
        Assert.Equal(@"C:\NTLike\mnt\re", mounted[1].MountDir);
        Assert.Equal("Needs Remount", mounted[1].Status);
    }

    [Fact]
    public async Task GetMountedImagesAsync_FindsTheFoldersWhoseCharactersTheConsoleLacks()
    {
        using var folder = new TempDirectory();
        var mount = Directory.CreateDirectory(folder.Combine("Maître d’œuvre", "Montage")).FullName;
        var image = folder.Combine("Maître d’œuvre", "été – Łódź.wim");
        await File.WriteAllTextAsync(image, "image");
        var (service, runner) = Create();
        runner.Returns(0, Mounted(folder.Combine("Maître d'ouvre", "Montage"), folder.Combine("Maître d'ouvre", "été - Lódz.wim")));

        var found = Assert.Single(await service.GetMountedImagesAsync());

        Assert.Equal(mount, found.MountDir);
        Assert.Equal(image, found.ImageFile);
    }

    [Fact]
    public async Task GetMountedImagesAsync_KeepsATextThatCouldMeanTwoFolders()
    {
        using var folder = new TempDirectory();
        Directory.CreateDirectory(folder.Combine("Дом"));
        Directory.CreateDirectory(folder.Combine("Сад"));
        var shown = folder.Combine("???");
        var (service, runner) = Create();
        runner.Returns(0, Mounted(shown, folder.Combine("absent.wim")));

        var found = Assert.Single(await service.GetMountedImagesAsync());

        Assert.Equal(shown, found.MountDir);
        Assert.Equal(folder.Combine("absent.wim"), found.ImageFile);
    }

    private static string Mounted(string directory, string file) =>
        $"Mounted images:\r\n\r\nMount Dir : {directory}\r\nImage File : {file}\r\nImage Index : 1\r\nMounted Read/Write : Yes\r\nStatus : Ok\r\n\r\n" + Ok;

    [Fact]
    public async Task MountCommands_UseDismArgs()
    {
        var (service, runner) = Create();
        var progress = new RecordingProgress<double>();
        runner.Returns(0, "[==== 50.0% ]\r[=====100.0%=====]\r\n" + Ok);

        await service.MountAsync(@"C:\W\install.wim", 6, @"C:\M", readOnly: false, progress);
        await service.MountAsync(@"C:\W\install.wim", 2, @"C:\R", readOnly: true);
        await service.UnmountAsync(@"C:\M", commit: true);
        await service.UnmountAsync(@"C:\M", commit: false);
        await service.CommitAsync(@"C:\M");
        await service.RemountAsync(@"C:\M");
        await service.CleanupMountpointsAsync();

        Assert.Equal(
            [
                @"/Mount-Image /ImageFile:""C:\W\install.wim"" /Index:6 /MountDir:""C:\M"" /English",
                @"/Mount-Image /ImageFile:""C:\W\install.wim"" /Index:2 /MountDir:""C:\R"" /ReadOnly /English",
                @"/Commit-Image /MountDir:""C:\M"" /English",
                @"/Unmount-Image /MountDir:""C:\M"" /Discard /English",
                @"/Unmount-Image /MountDir:""C:\M"" /Discard /English",
                @"/Commit-Image /MountDir:""C:\M"" /English",
                @"/Remount-Image /MountDir:""C:\M"" /English",
                "/Cleanup-Mountpoints /English",
            ],
            runner.Requests.Select(r => r.Arguments));
        Assert.Equal([50.0, 100.0], progress.Values);
    }

    /// <summary>L'image est enregistrée, puis démontée : chaque commande compte pour la moitié.</summary>
    [Fact]
    public async Task Saving_dismount_reports_one_progress()
    {
        var (service, runner) = Create();
        var progress = new RecordingProgress<double>();
        runner.Returns(0, "[==== 40.0% ]\r[=====100.0%=====]\r\n" + Ok).Returns(0, "[==== 50.0% ]\r[=====100.0%=====]\r\n" + Ok);

        await service.UnmountAsync(@"C:\NTLike\Mount\Progression", commit: true, progress);

        Assert.Equal([20.0, 50.0, 75.0, 100.0], progress.Values);
    }

    private const string Busy = "Error: 0xc1420117\r\n\r\nThe directory could not be completely unmounted.\r\n";
    private const string HalfUnmounted = "Error: 0xc142011d\r\n\r\nThe specified mounted image cannot be committed back into the WIM.\r\n";

    /// <summary>Un programme garde un fichier de l'image ouvert : elle est enregistrée, et le second essai la démonte sans la perdre.</summary>
    [Fact]
    public async Task Saving_dismount_stopped_by_an_open_file_can_be_tried_again()
    {
        const string mount = @"C:\NTLike\Mount\Occupé";
        var (service, runner) = Create();
        runner.Returns(0, Ok).Returns(unchecked((int)0xC1420117), Busy);
        var error = await Assert.ThrowsAsync<DismException>(() => service.UnmountAsync(mount, commit: true));
        Assert.Equal("0xc1420117", error.ErrorCode);

        // Un autre programme de NTLike, ou un autre service, la retrouve à moitié démontée.
        runner.Returns(unchecked((int)0xC142011D), HalfUnmounted).Returns(0, Ok);
        await service.UnmountAsync(mount + "\\", commit: true);

        Assert.Equal(["/Commit-Image", "/Unmount-Image", "/Commit-Image", "/Unmount-Image"], runner.Requests.Select(r => r.Arguments.Split(' ')[0]));

        // Montée de nouveau, elle n'est plus réputée enregistrée.
        runner.Returns(unchecked((int)0xC142011D), HalfUnmounted);
        error = await Assert.ThrowsAsync<DismException>(() => service.UnmountAsync(mount, commit: true));
        Assert.Equal(("0xc142011d", 5), (error.ErrorCode, runner.Requests.Count));
        Assert.Contains("démontez-la sans enregistrer", error.Explanation);
    }

    /// <summary>Un autre programme l'a à moitié démontée : rien ne dit qu'elle est enregistrée, et rien n'est perdu.</summary>
    [Fact]
    public async Task Image_that_cannot_be_saved_is_not_dismounted()
    {
        var (service, runner) = Create();
        runner.Returns(unchecked((int)0xC142011D), HalfUnmounted);

        await Assert.ThrowsAsync<DismException>(() => service.UnmountAsync(@"C:\NTLike\Mount\Inconnu", commit: true));

        Assert.StartsWith("/Commit-Image", Assert.Single(runner.Requests).Arguments, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ListQueries_TargetImageAndParseResults()
    {
        var (service, runner) = Create();
        var image = DismImageRef.Offline(@"C:\NTLike\Mount\Install");
        runner
            .Returns(0, DismSamples.Read("get-provisionedappxpackages.txt"))
            .Returns(0, DismSamples.Read("get-capabilities.txt"))
            .Returns(0, DismSamples.Read("get-features-list.txt"))
            .Returns(0, DismSamples.Read("get-featureinfo.txt"))
            .Returns(0, DismSamples.Read("get-packages-sa.txt"))
            .Returns(0, DismSamples.Read("get-drivers.txt"))
            .Returns(0, DismSamples.Read("get-drivers.txt"));

        var appx = await service.GetProvisionedAppxAsync(image);
        var capabilities = await service.GetCapabilitiesAsync(image);
        var features = await service.GetFeaturesAsync(image);
        var packages = await service.GetPackagesAsync(image);
        var drivers = await service.GetDriversAsync(image);
        await service.GetDriversAsync(DismImageRef.Online, includeInbox: true);

        Assert.Equal(
            [
                @"/Image:""C:\NTLike\Mount\Install"" /Get-ProvisionedAppxPackages /English",
                @"/Image:""C:\NTLike\Mount\Install"" /Get-Capabilities /English",
                @"/Image:""C:\NTLike\Mount\Install"" /Get-Features /English",
                @"/Image:""C:\NTLike\Mount\Install"" /Get-FeatureInfo /FeatureName:""Microsoft-RemoteDesktopConnection"" /English",
                @"/Image:""C:\NTLike\Mount\Install"" /Get-Packages /English",
                @"/Image:""C:\NTLike\Mount\Install"" /Get-Drivers /English",
                "/Online /Get-Drivers /All /English",
            ],
            runner.Requests.Select(r => r.Arguments));
        Assert.Equal("Microsoft.WindowsCalculator", appx[0].DisplayName);
        Assert.Equal("App.StepsRecorder~~~~0.0.1.0", capabilities[0].Name);
        Assert.Equal("Printing-PrintToPDFServices-Features", features[0].Name);
        Assert.Equal(("Microsoft-RemoteDesktopConnection", FeatureState.Enabled), (features[^1].Name, features[^1].State));
        Assert.Equal(InstallState.InstallPending, Assert.Single(packages).State);
        Assert.Equal("oem0.inf", drivers[0].PublishedName);
    }

    [Fact]
    public async Task ServicingQueries_UseConfiguredScratchDirectory()
    {
        var (service, runner) = Create(new DismServiceOptions { ScratchDirectory = @"D:\Scratch", WorkingDirectory = @"D:\" });
        runner.Returns(0, DismSamples.Read("get-features-table.txt"));

        await service.GetFeaturesAsync(DismImageRef.Offline(@"C:\M"));

        Assert.Equal(@"/Image:""C:\M"" /Get-Features /English /ScratchDir:""D:\Scratch""", runner.Requests[0].Arguments);
        Assert.Equal(@"D:\", runner.Requests[0].WorkingDirectory);
    }

    /// <summary>Une image qui n'a pas la fonctionnalité que DISM ne liste pas le dit par une erreur ; un DISM qui la listerait n'est pas interrogé deux fois.</summary>
    [Fact]
    public async Task UnlistedFeature_IsLeftOutWhenUnknownAndNeverAskedTwice()
    {
        var (service, runner) = Create();
        runner
            .Returns(0, DismSamples.Read("get-features-list.txt"))
            .Returns(unchecked((int)0x800F080C), "\r\nError: 0x800f080c\r\n\r\nFeature name Microsoft-RemoteDesktopConnection is unknown.\r\n")
            .Returns(0, "Feature Name : Microsoft-RemoteDesktopConnection\r\nState : Disabled\r\n\r\n" + Ok);

        var without = await service.GetFeaturesAsync(DismImageRef.Online);
        var listed = await service.GetFeaturesAsync(DismImageRef.Online);

        Assert.NotEmpty(without);
        Assert.DoesNotContain(without, f => f.Name.Contains("RemoteDesktop", StringComparison.Ordinal));
        Assert.Equal(FeatureState.Disabled, Assert.Single(listed).State);
        Assert.Equal(3, runner.Requests.Count);
    }
}
