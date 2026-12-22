using Ntlike.App.Services;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;

namespace Ntlike.App.Tests.ViewModels.Source;

public sealed class SourceInspectorTests
{
    [Fact]
    public async Task IsoIsAttachedAndItsEditionsFillTheSession()
    {
        using var bench = new SourceTestBench().AddIso();
        bench.Inputs.AddBytes(SourceTestBench.IsoFile, new byte[2048]);
        var inspector = bench.Host.Get<SourceInspector>();
        var steps = new List<SourceProgress>();

        var inspection = await inspector.LoadAsync(SourceTestBench.IsoFile, new ImmediateProgress<SourceProgress>(steps.Add));

        Assert.Equal(SourceKind.Iso, inspection.Kind);
        Assert.Equal(@"E:\", inspection.MediaRoot);
        Assert.Equal(new InstallImageLocation(@"E:\sources\install.wim", SourceKind.Wim), inspection.InstallImage);
        Assert.True(inspection.HasBootWim);
        Assert.Equal(1024, inspection.InstallImageBytes);
        Assert.Equal(2048, inspection.IsoBytes);
        Assert.Same(inspection, inspector.Current);

        var session = bench.Session;
        Assert.Equal(SourceTestBench.IsoFile, session.SourcePath);
        Assert.Equal(@"E:\", session.MediaRoot);
        Assert.Equal(@"E:\sources\install.wim", session.InstallImagePath);
        Assert.Equal([1, 5, 6], session.Editions.Select(e => e.Index));
        Assert.Equal("Professional", session.SelectedEdition?.EditionId);
        Assert.Empty(session.SelectedIndexes);

        // Résumé puis détails, une édition à la fois.
        Assert.Equal(
            [
                @"GetImageInfo E:\sources\install.wim",
                @"GetImageInfo E:\sources\install.wim 1",
                @"GetImageInfo E:\sources\install.wim 5",
                @"GetImageInfo E:\sources\install.wim 6",
            ],
            bench.Dism.Calls);
        Assert.Contains(steps, s => s.Message.Contains("édition 2 sur 3", StringComparison.Ordinal) && s.Percent is > 33 and < 34);
        Assert.Equal(SourceTestBench.IsoFile, session.Settings.LastSourcePath);
        Assert.Equal([SourceTestBench.IsoFile], session.Settings.RecentSources);
        Assert.Same(session.Settings, bench.Host.Get<IAppSettingsStore>().Load());
    }

    [Fact]
    public async Task MediaFolderIsReadWithoutPowerShell()
    {
        using var bench = new SourceTestBench().AddMedia(installName: "install.esd", bootWim: false);

        var inspection = await bench.Host.Get<SourceInspector>().LoadAsync($"  \"{SourceTestBench.MediaFolder}\\\" ");

        Assert.Equal(SourceKind.MediaFolder, inspection.Kind);
        Assert.Equal(SourceTestBench.MediaFolder, inspection.Path);
        Assert.Equal(SourceKind.Esd, inspection.InstallImage.Kind);
        Assert.False(inspection.HasBootWim);
        Assert.Empty(bench.Processes.Requests);
    }

    [Fact]
    public async Task SourcesFolderIsBroughtBackToTheMediaRoot()
    {
        using var bench = new SourceTestBench().AddMedia();

        var inspection = await bench.Host.Get<SourceInspector>().LoadAsync(SourceTestBench.MediaFolder + @"\sources");

        Assert.Equal(SourceTestBench.MediaFolder, inspection.Path);
        Assert.Equal(SourceTestBench.MediaFolder, bench.Session.SourcePath);
        Assert.Equal(SourceTestBench.MediaFolder, bench.Session.MediaRoot);
    }

    [Fact]
    public async Task ImageChosenAloneHasNoMediaRootButKnowsItsMedia()
    {
        using var bench = new SourceTestBench().AddMedia();

        var inspection = await bench.Host.Get<SourceInspector>().LoadAsync(SourceTestBench.MediaInstallWim);

        Assert.Equal(SourceKind.Wim, inspection.Kind);
        Assert.Null(bench.Session.MediaRoot);
        Assert.Equal(SourceTestBench.MediaInstallWim, bench.Session.InstallImagePath);
        Assert.Equal(SourceTestBench.MediaFolder, inspection.ContainingMedia);
    }

    [Fact]
    public async Task SplitImageAddsUpItsFiles()
    {
        using var bench = new SourceTestBench().AddMedia(installName: "install.swm");
        foreach (var part in new[] { "install2.swm", "install3.swm" })
        {
            var path = SourceTestBench.MediaFolder + @"\sources\" + part;
            bench.Files.AddFile(path);
            bench.Inputs.AddBytes(path, new byte[100]);
        }

        var inspection = await bench.Host.Get<SourceInspector>().LoadAsync(SourceTestBench.MediaFolder);

        Assert.Equal(3, inspection.SplitFileCount);
        Assert.Equal(1224, inspection.InstallImageBytes);
        Assert.Equal(SourceKind.Swm, inspection.InstallImage.Kind);

        var second = await Assert.ThrowsAsync<SourceOperationException>(
            () => bench.Host.Get<SourceInspector>().LoadAsync(SourceTestBench.MediaFolder + @"\sources\install2.swm"));
        Assert.Contains("install.swm", second.Explanation);
    }

    [Theory]
    [InlineData("", "Indiquez un ISO")]
    [InlineData("Win11.iso", "Chemin incomplet")]
    [InlineData(@"D:\absent.iso", "Source introuvable")]
    [InlineData(@"D:\lisezmoi.txt", "non pris en charge")]
    [InlineData(@"D:\Vide", "n'est pas un support d'installation")]
    [InlineData(@"D:\Double", "plusieurs architectures (x64, x86)")]
    public async Task UnusableSourcesAreExplained(string path, string expected)
    {
        using var bench = new SourceTestBench();
        bench.Files.AddFile(@"D:\lisezmoi.txt").AddFile(@"D:\Vide\setup.exe");
        bench.Files.AddFile(@"D:\Double\x64\sources\install.esd").AddFile(@"D:\Double\x86\sources\install.esd");

        var error = await Assert.ThrowsAsync<SourceOperationException>(() => bench.Host.Get<SourceInspector>().LoadAsync(path));

        Assert.Contains(expected, error.Message);
        Assert.Null(bench.Session.SourcePath);
        Assert.Empty(bench.Dism.Calls);
        Assert.Empty(bench.Session.Settings.RecentSources);
    }

    [Theory]
    [InlineData(false, false, "Windows 10, Windows 11 ou Windows Server")]
    [InlineData(true, false, "droits d'administrateur")]
    public async Task MissingWindowsOrRightsIsExplainedBeforeAnything(bool windows, bool elevated, string expected)
    {
        using var bench = new SourceTestBench().AddIso();
        bench.Machine.IsWindows = windows;
        bench.Machine.IsElevated = elevated;

        var error = await Assert.ThrowsAsync<SourceOperationException>(() => bench.Host.Get<SourceInspector>().LoadAsync(SourceTestBench.IsoFile));

        Assert.Contains(expected, error.Explanation);
        Assert.Empty(bench.Processes.Requests);
        Assert.Empty(bench.Dism.Calls);
    }

    [Fact]
    public async Task FailedIsoIsEjectedAndThePreviousSourceStays()
    {
        using var bench = new SourceTestBench().AddMedia().AddIso();
        var inspector = bench.Host.Get<SourceInspector>();
        await inspector.LoadAsync(SourceTestBench.MediaFolder);
        bench.Dism.FailNext = new DismException("Illisible", 13, "13", string.Empty, "Paquet endommagé");

        await Assert.ThrowsAsync<DismException>(() => inspector.LoadAsync(SourceTestBench.IsoFile));

        Assert.Equal(1, bench.CountDismounts());
        Assert.Equal(SourceTestBench.MediaFolder, bench.Session.SourcePath);
        Assert.Equal(3, bench.Session.Editions.Count);
        Assert.Equal(SourceTestBench.MediaFolder, inspector.Current?.Path);
    }

    [Fact]
    public async Task PreviousIsoIsEjectedWhenAnotherSourceIsLoaded()
    {
        using var bench = new SourceTestBench().AddMedia().AddIso();
        var inspector = bench.Host.Get<SourceInspector>();
        await inspector.LoadAsync(SourceTestBench.IsoFile);

        await inspector.LoadAsync(SourceTestBench.MediaFolder);

        Assert.Equal(1, bench.CountDismounts());
        Assert.Equal([SourceTestBench.MediaFolder, SourceTestBench.IsoFile], bench.Session.Settings.RecentSources);
    }

    [Fact]
    public async Task IsoUsedByTheMountedEditionIsNotEjected()
    {
        using var bench = new SourceTestBench().AddMedia().AddIso();
        var inspector = bench.Host.Get<SourceInspector>();
        await inspector.LoadAsync(SourceTestBench.IsoFile);
        bench.Session.Mounted = new MountedImageState(@"E:\sources\install.wim", 6, SourceTestBench.BrowseDirectory, true, null);

        await inspector.LoadAsync(SourceTestBench.MediaFolder);

        Assert.Equal(0, bench.CountDismounts());
        Assert.Single(bench.Host.Get<IsoMountService>().Active);
    }

    [Fact]
    public async Task ReloadingKeepsTheChosenEditions()
    {
        using var bench = new SourceTestBench().AddMedia();
        var inspector = bench.Host.Get<SourceInspector>();
        await inspector.LoadAsync(SourceTestBench.MediaFolder);
        bench.Session.SelectedEdition = bench.Session.Editions[0];
        bench.Session.SelectedIndexes.Add(1);
        bench.Session.SelectedIndexes.Add(5);
        bench.Dism.Images[SourceTestBench.MediaInstallWim].RemoveAll(e => e.Index == 5);

        await inspector.LoadAsync(SourceTestBench.MediaFolder.ToUpperInvariant());

        Assert.Equal(1, bench.Session.SelectedEdition?.Index);
        Assert.Equal([1], bench.Session.SelectedIndexes);
        Assert.Single(bench.Session.Settings.RecentSources);
    }

    [Fact]
    public async Task AnotherSourceForgetsIndexesButKeepsTheSameKindOfEdition()
    {
        using var bench = new SourceTestBench().AddMedia();
        bench.AddMedia(@"D:\Autre", editions: [SourceTestBench.Edition(1, "Windows 11 Pro", "Professional"), SourceTestBench.Edition(2, "Windows 11 Enterprise", "Enterprise")]);
        var inspector = bench.Host.Get<SourceInspector>();
        await inspector.LoadAsync(SourceTestBench.MediaFolder);
        bench.Session.SelectedEdition = bench.Session.Editions.Single(e => e.EditionId == "Enterprise");
        bench.Session.SelectedIndexes.Add(1);

        await inspector.LoadAsync(@"D:\Autre");

        Assert.Empty(bench.Session.SelectedIndexes);
        Assert.Equal(2, bench.Session.SelectedEdition?.Index);
    }

    [Fact]
    public async Task CancellationWhileReadingDetailsKeepsTheEditions()
    {
        using var bench = new SourceTestBench();
        var summary = SourceTestBench.FrenchEditions().Select(e => new WimImageInfo { Index = e.Index, Name = e.Name, SizeBytes = e.SizeBytes }).ToList();
        bench.AddMedia(editions: summary);
        using var cancellation = new CancellationTokenSource();
        var progress = new ImmediateProgress<SourceProgress>(p =>
        {
            if (p.Message.Contains("édition 2 sur 3", StringComparison.Ordinal))
            {
                cancellation.Cancel();
            }
        });

        var inspection = await bench.Host.Get<SourceInspector>().LoadAsync(SourceTestBench.MediaFolder, progress, cancellation.Token);

        Assert.Equal(SourceTestBench.MediaFolder, inspection.Path);
        Assert.Equal(3, bench.Session.Editions.Count);
        Assert.Contains("détails non lus pour 2 édition(s)", bench.LogText);
    }

    [Fact]
    public async Task UnreadableEditionKeepsItsSummary()
    {
        using var bench = new SourceTestBench().AddMedia();
        var progress = new ImmediateProgress<SourceProgress>(p =>
        {
            if (p.Message.Contains("édition 3 sur 3", StringComparison.Ordinal))
            {
                bench.Dism.FailNext = new DismException("Index illisible", 13, "13", string.Empty);
            }
        });

        await bench.Host.Get<SourceInspector>().LoadAsync(SourceTestBench.MediaFolder, progress);

        Assert.Equal(3, bench.Session.Editions.Count);
        Assert.Contains("Index illisible", bench.LogText);
    }

    [Fact]
    public async Task ClosingTheSourceEmptiesTheSessionAndEjectsTheIso()
    {
        using var bench = new SourceTestBench().AddIso();
        var inspector = bench.Host.Get<SourceInspector>();
        await inspector.LoadAsync(SourceTestBench.IsoFile);

        await inspector.CloseAsync();

        Assert.Null(bench.Session.SourcePath);
        Assert.Null(bench.Session.InstallImagePath);
        Assert.Null(bench.Session.MediaRoot);
        Assert.Null(bench.Session.SelectedEdition);
        Assert.Empty(bench.Session.Editions);
        Assert.Null(inspector.Current);
        Assert.Equal(1, bench.CountDismounts());
    }

    [Theory]
    [InlineData("  \"C:\\Images\\Win 11.iso\"  ", @"C:\Images\Win 11.iso")]
    [InlineData(@"C:/Images//install.wim", @"C:\Images\install.wim")]
    [InlineData(@"E:", @"E:\")]
    [InlineData(@"E:\", @"E:\")]
    [InlineData(@"\\serveur\iso\", @"\\serveur\iso")]
    [InlineData(null, "")]
    public void PathsAreCleaned(string? input, string expected) => Assert.Equal(expected, SourceClassifier.CleanPath(input));

    [Fact]
    public void RecentSourcesAreLimitedAndUnique()
    {
        var settings = new AppSettings();
        for (var i = 0; i < 12; i++)
        {
            settings.AddRecentSource($@"D:\{i}.iso");
        }

        settings.AddRecentSource(@"d:\5.ISO");

        Assert.Equal(10, settings.RecentSources.Count);
        Assert.Equal(@"d:\5.ISO", settings.RecentSources[0]);
        Assert.Single(settings.RecentSources, p => p.Contains("5.", StringComparison.Ordinal));
    }
}

public sealed class SourceDiagnosticsTests
{
    private static SourceDiagnosticsInput Input(params WimImageInfo[] editions) => new()
    {
        Editions = editions,
        InstallImagePath = @"E:\sources\install.wim",
        MediaRoot = @"E:\",
        HasBootWim = true,
        DismVersion = new Version(10, 0, 26100, 1150),
    };

    [Fact]
    public void HealthySourceHasNoRemark() =>
        Assert.Empty(SourceDiagnostics.Analyze(Input([.. SourceTestBench.FrenchEditions()])));

    [Fact]
    public void EsdAndSwmExplainTheExport()
    {
        var esd = Input([.. SourceTestBench.FrenchEditions()]) with { InstallKind = SourceKind.Esd, InstallImagePath = @"E:\sources\install.esd" };
        var swm = esd with { InstallKind = SourceKind.Swm, InstallImagePath = @"E:\sources\install.swm" };

        Assert.Contains("ne peut pas être montée", Assert.Single(SourceDiagnostics.Analyze(esd)).Text);
        Assert.Contains("image découpée", Assert.Single(SourceDiagnostics.Analyze(swm)).Text);
    }

    [Fact]
    public void UnknownArchitectureAndMixedBuildsAreReported()
    {
        var notices = SourceDiagnostics.Analyze(Input(
            SourceTestBench.Edition(1, "A", "Core", architecture: ImageArchitecture.Unknown),
            SourceTestBench.Edition(2, "B", "Professional", build: 22631),
            SourceTestBench.Edition(3, "C", "Enterprise", architecture: ImageArchitecture.Arm64)));

        Assert.Contains(notices, n => n.Text.Contains("Architecture inconnue pour 1 édition", StringComparison.Ordinal));
        Assert.Contains(notices, n => n.Text.Contains("plusieurs architectures (x64, ARM64)", StringComparison.Ordinal));
        Assert.Contains(notices, n => n.Text.Contains("22631, 26100", StringComparison.Ordinal));
    }

    [Fact]
    public void BootImageMissingBootWimAndUnreadDetailsAreReported()
    {
        var boot = SourceTestBench.Edition(1, "Microsoft Windows PE (amd64)", "WindowsPE");
        boot.InstallationType = "WindowsPE";
        Assert.Contains(SourceDiagnostics.Analyze(Input(boot)), n => n.Text.Contains("environnement de démarrage", StringComparison.Ordinal));

        var byName = Input(new WimImageInfo { Index = 1, Name = "PE" }) with { InstallImagePath = @"E:\sources\boot.wim" };
        Assert.Contains(SourceDiagnostics.Analyze(byName), n => n.Text.Contains("environnement de démarrage", StringComparison.Ordinal));
        Assert.Contains(SourceDiagnostics.Analyze(byName), n => n.Text.Contains("non lues pour 1 édition", StringComparison.Ordinal));

        var noBoot = Input([.. SourceTestBench.FrenchEditions()]) with { HasBootWim = false };
        Assert.Contains("boot.wim", Assert.Single(SourceDiagnostics.Analyze(noBoot)).Text);
        Assert.Empty(SourceDiagnostics.Analyze(noBoot with { HasBootWim = null }));
    }

    [Fact]
    public void ImageAloneSuggestsTheWholeMedia()
    {
        var alone = Input([.. SourceTestBench.FrenchEditions()]) with { MediaRoot = null, HasBootWim = false, ContainingMedia = @"D:\Win11" };

        Assert.Contains(@"D:\Win11", Assert.Single(SourceDiagnostics.Analyze(alone)).Text);
    }

    [Theory]
    [InlineData(26200, "10.0.26100.1150", false)]
    [InlineData(26100, "10.0.26100.1", false)]
    [InlineData(22621, "10.0.26100.1", false)]
    [InlineData(26100, "10.0.22621.2792", true)]
    [InlineData(22631, "10.0.22621.1", false)]
    [InlineData(19045, "10.0.19041.3636", false)]
    [InlineData(28000, "10.0.26200.1", true)]
    [InlineData(26100, null, false)]
    public void ImageNewerThanDismIsDetected(int build, string? dism, bool expected) =>
        Assert.Equal(expected, SourceDiagnostics.IsNewerThanDism(build, dism is null ? null : Version.Parse(dism)));

    [Fact]
    public void NewerImageAndOldWindowsAreReported()
    {
        var newer = Input(SourceTestBench.Edition(1, "A", "Core")) with { DismVersion = new Version(10, 0, 19041, 1) };
        Assert.Contains("plus récente que DISM", Assert.Single(SourceDiagnostics.Analyze(newer)).Text);

        var old = Input(SourceTestBench.Edition(1, "Windows 7", "Ultimate", build: 7601));
        Assert.Contains("antérieur à Windows 10", Assert.Single(SourceDiagnostics.Analyze(old)).Text);
    }
}
