using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Finish;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.ViewModels.Finish;

public class ExecutionPreconditionsTests
{
    private const long Gigabyte = 1024L * 1024 * 1024;

    [Fact]
    public void Source_NamesTheChosenEditions()
    {
        using var host = new FinishHost();
        var checks = host.Get<ExecutionPreconditions>();
        Assert.Equal((PreconditionStatus.Missing, IssuePages.Source), (checks.Check(null)[0].Status, checks.Check(null)[0].Page));

        host.OpenSource(@"D:\ISO\Win11.iso", 2);
        Assert.Equal("Win11.iso : Windows 11 Professionnel", Source());

        host.Session.SelectedIndexes.Add(3);
        Assert.Equal("Win11.iso : Windows 11 Professionnel, Windows 11 Éducation", Source());

        // Édition inconnue de la source, et liste trop longue pour une ligne.
        host.Session.SelectedIndexes.Add(1);
        host.Session.SelectedIndexes.Add(9);
        Assert.Equal("Win11.iso : Windows 11 Famille, Windows 11 Professionnel et 2 autres éditions", Source());

        string Source() => checks.Check(host.Get<BuildService>().CreateRequest())[0].Text;
    }

    [Fact]
    public void FreeSpace_IsAdvisory()
    {
        using var host = new FinishHost();
        var checks = host.Get<ExecutionPreconditions>();
        Assert.DoesNotContain(checks.CheckHost(), p => p.Title == "Espace libre");

        host.Space.FreeBytes = 60 * Gigabyte;
        Assert.Equal(PreconditionStatus.Ok, Space().Status);

        host.Space.FreeBytes = 12 * Gigabyte;
        Assert.Equal((PreconditionStatus.Warning, IssuePages.Workspace), (Space().Status, Space().Page));
        Assert.StartsWith("12,0 Go pour ", Space().Text, StringComparison.Ordinal);

        Precondition Space() => checks.CheckHost().Single(p => p.Title == "Espace libre");
    }

    [Fact]
    public void Dism_MustExist_AndShouldNotBeOlderThanTheImage()
    {
        var tools = new FakeTools { DismPath = @"C:\ADK\DISM\dism.exe", DismVersion = new Version(10, 0, 22621, 1) };
        using var host = new FinishHost(services => services.AddSingleton<IToolLocator>(tools));
        var checks = host.Get<ExecutionPreconditions>();
        Assert.Equal(PreconditionStatus.Missing, Dism(null).Status);

        host.Files.AddFile(tools.DismPath);
        Assert.Equal((PreconditionStatus.Ok, "Version 10.0.22621.1"), (Dism(22621).Status, Dism(22621).Text));
        Assert.Equal(PreconditionStatus.Warning, Dism(26100).Status);
        Assert.Contains("26100", Dism(26100).Text, StringComparison.Ordinal);

        // 23H2 est une 22H2 avec un paquet d'activation : le même DISM sert les deux.
        Assert.Equal(PreconditionStatus.Ok, Dism(22631).Status);

        // Hors de Windows, seul le système est signalé.
        host.Environment.IsWindows = false;
        Assert.DoesNotContain(checks.CheckHost(), p => p.Title == "DISM");

        Precondition Dism(int? build) => checks.CheckHost(build).Single(p => p.Title == "DISM");
    }

    [Fact]
    public void FogImageOfWindows_NeedsLinux()
    {
        using var host = new FinishHost();
        host.OpenSource(@"D:\ISO\Win11.iso", 2);
        Assert.DoesNotContain(Checks(), p => p.Title == "Linux");

        var fog = host.Session.Preset.Deployment.Fog;
        (fog.Enabled, fog.Capture.Enabled, fog.Capture.Method) = (true, true, FogCaptureMethod.Direct);
        Assert.Single(Checks(), p => p.Title == "Linux");

        fog.Capture.Method = FogCaptureMethod.Machine;
        Assert.DoesNotContain(Checks(), p => p.Title == "Linux");

        IReadOnlyList<Precondition> Checks() => host.Get<ExecutionPreconditions>().Check(host.Get<BuildService>().CreateRequest());
    }

    [Theory]
    [InlineData(@"C:\NTLike\Mount\Browse", @"D:\Images\install.wim", @"D:\ISO\Win11.iso", false)]
    [InlineData(@"C:\NTLike\Mount\Install", @"D:\Images\install.wim", @"D:\ISO\Win11.iso", true)]
    [InlineData(@"C:\NTLike\Mount", @"D:\Images\install.wim", @"D:\ISO\Win11.iso", true)]
    [InlineData(@"C:\NTLike\Mount\Browse", @"C:\NTLike\Media\sources\install.wim", @"D:\ISO\Win11.iso", true)]
    [InlineData(@"C:\NTLike\Mount\Browse", @"c:\ntlike\media\sources\boot.wim", @"D:\ISO\Win11.iso", true)]
    [InlineData(@"C:\NTLike\Mount\Browse", @"D:\Images\install.wim", @"D:\Images\install.wim", true)]
    public void BrowsedImage_BlocksTheRun_OnlyWhenItIsInTheWay(string folder, string file, string source, bool isInTheWay)
    {
        using var host = new FinishHost();
        host.Session.Settings.WorkspaceRoot = @"C:\NTLike";
        host.OpenSource(source, 2);
        host.Session.Mounted = new MountedImageState(file, 2, folder, ReadOnly: true, host.Session.Editions[1]);

        var row = host.Get<ExecutionPreconditions>().Check(host.Get<BuildService>().CreateRequest()).Single(p => p.Title == "Image montée");

        Assert.Equal(isInTheWay ? PreconditionStatus.Missing : PreconditionStatus.Ok, row.Status);
        Assert.Equal(isInTheWay ? PreconditionAction.Unmount : PreconditionAction.None, row.Action);
    }

    [Fact]
    public void LeftoverMounts_IgnoreOtherFoldersAndTheBrowsedImage() => UiThread.Run(async () =>
    {
        using var host = new FinishHost();
        var layout = new WorkspaceLayout(@"C:\NTLike");
        host.OpenSource(@"D:\ISO\Win11.iso", 2);
        foreach (var (folder, file) in new[]
        {
            (@"c:\ntlike\mount\install", @"D:\a.wim"),
            (@"C:\NTLike\Mount\Boot", @"D:\b.wim"),
            (@"C:\NTLike\Mount\Browse", @"C:\NTLike\Media\sources\install.wim"),
            (@"C:\NTLike\Mount\Ailleurs", @"D:\c.wim"),
            (@"D:\Montage", @"D:\d.wim"),
        })
        {
            host.Dism.Mounted.Add(new MountedImageInfo { MountDir = folder, ImageFile = file, Index = 1, Status = "Ok" });
        }

        var checks = host.Get<ExecutionPreconditions>();
        Assert.Equal(
            [@"c:\ntlike\mount\install", @"C:\NTLike\Mount\Boot", @"C:\NTLike\Mount\Browse"],
            (await checks.FindLeftoverMountsAsync(layout)).Select(m => m.MountDir));

        host.Session.Mounted = new MountedImageState(@"C:\NTLike\Media\sources\install.wim", 1, @"C:\NTLike\Mount\Browse", ReadOnly: true, host.Session.Editions[0]);
        Assert.DoesNotContain(await checks.FindLeftoverMountsAsync(layout), m => m.MountDir.EndsWith("Browse", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData("")]
    [InlineData(@"\\serveur\partage\NTLike")]
    [InlineData("chemin relatif")]
    public void Probe_IgnoresPathsWithoutAKnownVolume(string path) => Assert.Null(new FreeSpaceProbe().GetFreeBytes(path));

    [Fact]
    public void Probe_ReadsTheVolumeOfTheFolder()
    {
        var free = new FreeSpaceProbe().GetFreeBytes(Path.Combine(Path.GetTempPath(), "ntlike", "absent"));
        Assert.Equal(OperatingSystem.IsWindows(), free > 0);
    }

    private sealed class FakeTools : IToolLocator
    {
        public string DismPath { get; init; } = "dism.exe";

        public Version? DismVersion { get; init; }

        public string RegPath => "reg.exe";

        public string PowerShellPath => "powershell.exe";

        public string? OscdimgPath => null;

        public string? WinPEAddonPath => null;
    }
}
