using Microsoft.Extensions.DependencyInjection;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;

namespace Ntlike.App.Tests.Infrastructure;

public class CoreFakesTests
{
    [Fact]
    public async Task FakeDismServiceRecordsCallsAndTracksMounts()
    {
        var dism = new FakeDismService();
        dism.Images[@"D:\sources\install.wim"] = [new WimImageInfo { Index = 1, Name = "Windows 11 Pro" }];
        using var host = new TestHost(s => s.AddSingleton<IDismService>(dism));

        var images = await host.Get<IDismService>().GetImageInfoAsync(@"d:\SOURCES\install.wim");
        Assert.Single(images);

        await dism.MountAsync(@"D:\sources\install.wim", 1, @"C:\NTLike\Mount\Browse", readOnly: true);
        Assert.False(Assert.Single(dism.Mounted).ReadWrite);
        await dism.UnmountAsync(@"c:\ntlike\mount\browse", commit: false);
        Assert.Empty(dism.Mounted);

        dism.FailNext = new DismException("échec", 87, "87", string.Empty);
        await Assert.ThrowsAsync<DismException>(() => dism.GetMountedImagesAsync());
        await Assert.ThrowsAsync<DismException>(() => dism.GetImageInfoAsync(@"X:\absent.wim"));
        Assert.Contains("Mount D:\\sources\\install.wim 1 C:\\NTLike\\Mount\\Browse readOnly=True", dism.Calls);
    }

    [Fact]
    public async Task FakeProcessRunnerAppliesFirstMatchingRule()
    {
        var runner = new FakeProcessRunner()
            .When(r => r.Arguments.Contains("Mount-DiskImage"), 0, "E:\\", "", "ligne 1")
            .When(_ => true, 5);
        var lines = new List<string>();

        var mount = await runner.RunAsync(new ProcessRequest("powershell.exe", "-Command Mount-DiskImage"), lines.Add);
        var other = await runner.RunAsync(new ProcessRequest("reg.exe", "query"));

        Assert.Equal("E:\\", mount.StandardOutput);
        Assert.Equal(["ligne 1"], lines);
        Assert.Equal(5, other.ExitCode);
        Assert.Equal(2, runner.Requests.Count);
    }

    [Fact]
    public void FakeFileSystemHandlesWindowsPaths()
    {
        var fs = new FakeFileSystem().AddFile(@"D:\ISO\sources\install.wim").AddFile(@"D:\ISO\sources\boot.wim").AddFile(@"D:\ISO\setup.exe");

        Assert.True(fs.FileExists(@"d:\iso\SOURCES\install.wim"));
        Assert.True(fs.DirectoryExists(@"D:\ISO\sources\"));
        Assert.Equal([@"D:\ISO\sources\boot.wim", @"D:\ISO\sources\install.wim"], fs.EnumerateFiles(@"D:\ISO\sources", "*.wim", recurse: false));
        Assert.Equal(3, fs.EnumerateFiles(@"D:\ISO", "*", recurse: true).Count());

        fs.Copy(@"D:\ISO", @"C:\NTLike\Media", recurse: true, overwrite: true);
        Assert.True(fs.FileExists(@"C:\NTLike\Media\sources\install.wim"));
        fs.Delete(@"C:\NTLike\Media", recurse: true);
        Assert.False(fs.FileExists(@"C:\NTLike\Media\setup.exe"));
    }
}
