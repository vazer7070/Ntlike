using Ntlike.Cli.Planning;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Utilities;

namespace Ntlike.Cli.Tests.Planning;

public sealed class HostPathsTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();
    private readonly FakeHostEnvironment _host = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void WindowsPaths_AreKeptOnEverySystem()
    {
        Assert.Equal(@"D:\ISO\Win11.iso", HostPaths.ToAbsolute(@" D:\ISO\Win11.iso "));
        Assert.Equal(@"\\serveur\partage\Win11.iso", HostPaths.ToAbsolute(@"\\serveur\partage\Win11.iso"));
        Assert.Equal(@"{output}\Win11.iso", HostPaths.ToAbsoluteOrToken(@"{output}\Win11.iso"));
        Assert.Equal(Path.GetFullPath("Win11.iso"), HostPaths.ToAbsolute("Win11.iso"));
        Assert.Equal(Path.GetFullPath("Win11.iso"), HostPaths.ToAbsoluteOrToken("Win11.iso"));
        Assert.True(HostPaths.IsWindowsAbsolute(@"D:\x"));
        Assert.True(HostPaths.IsWindowsAbsolute(@"\\serveur\x"));
        Assert.False(HostPaths.IsWindowsAbsolute("/home/x"));
        Assert.False(HostPaths.IsWindowsAbsolute("x"));
    }

    [NonWindowsFact]
    public void LocalPaths_AreRecoveredFromTheWindowsForm()
    {
        Assert.Equal("/home/admin/preset", HostPaths.ToLocal(@"\home\admin\preset"));
        Assert.Null(HostPaths.ToLocal(@"D:\preset"));
        Assert.Null(HostPaths.ToLocal(@"\\serveur\preset"));
    }

    [NonWindowsFact]
    public void ExistingFiles_AreFoundWithoutCaseSensitivity()
    {
        var file = _directory.Write(Path.Combine("Logiciels", "Outil.msi"), "x");

        Assert.Equal(file, HostPaths.FindExisting(Path.Combine(_directory.Path, "logiciels", "OUTIL.MSI")));
        Assert.Null(HostPaths.FindExisting(_directory.File("absent.msi")));
    }

    [Fact]
    public void PlanInputs_ReadTheMovedPresetDirectory()
    {
        _directory.Write(Path.Combine("Logiciels", "outil.msi"), "contenu");
        _directory.Write(Path.Combine("Logiciels", "sous", "autre.msi"), "x");
        var inputs = new HostPlanInputs(_host, @"E:\Presets", _directory.Path, @"D:\ISO\Win11.iso");

        Assert.True(inputs.IsAvailable);
        Assert.True(inputs.FileExists(@"E:\Presets\Logiciels\outil.msi"));
        Assert.True(inputs.DirectoryExists(@"E:\Presets"));
        Assert.False(inputs.FileExists(@"E:\Presets\absent.msi"));
        Assert.Equal("contenu", inputs.TryReadText(@"E:\Presets\Logiciels\outil.msi"));
        Assert.Equal(7, inputs.GetFileSize(@"E:\Presets\Logiciels\outil.msi"));
        Assert.Null(inputs.GetFileSize(@"E:\Presets\absent.msi"));
        Assert.Equal(
            [@"E:\Presets\Logiciels\outil.msi", @"E:\Presets\Logiciels\sous\autre.msi"],
            inputs.EnumerateFiles(@"E:\Presets\Logiciels", "*.msi", recurse: true));
        Assert.Equal([@"E:\Presets\Logiciels\outil.msi"], inputs.EnumerateFiles(@"E:\Presets\Logiciels", "*.msi", recurse: false));
        Assert.Empty(inputs.EnumerateFiles(@"E:\Presets\Absent", "*", recurse: true));
        Assert.Empty(inputs.UnverifiablePaths);
    }

    [Fact]
    public void PlanInputs_ReadLocalFiles()
    {
        var file = _directory.Write("reglages.reg", "Windows Registry Editor");
        var inputs = new HostPlanInputs(_host, null, null, null);

        Assert.True(inputs.FileExists(file));
        Assert.True(inputs.DirectoryExists(_directory.Path));
        Assert.Equal("Windows Registry Editor", inputs.TryReadText(file));
        Assert.Equal(file, inputs.FindLocal(WinPath.Normalize(file)));
        Assert.False(inputs.FileExists(_directory.File("absent.reg")));
        Assert.Null(inputs.TryReadBytes(_directory.File("absent.reg")));
        Assert.Null(inputs.FindLocal(_directory.File("absent.reg")));
        Assert.Empty(inputs.UnverifiablePaths);
    }

    [Fact]
    public void PlanInputs_AssumeTheSourceAndRememberTheOtherWindowsPaths()
    {
        var iso = new HostPlanInputs(_host, null, null, @"D:\ISO\Win11.iso");
        var folder = new HostPlanInputs(_host, null, null, @"D:\Support\");

        Assert.True(iso.FileExists(@"d:\iso\win11.iso"));
        Assert.True(folder.DirectoryExists(@"D:\Support"));
        Assert.True(folder.FileExists(@"D:\Support\sources\install.wim"));
        Assert.False(folder.FileExists(@"D:\Support\sources\install.esd"));
        Assert.Empty(iso.UnverifiablePaths);
        Assert.Empty(folder.UnverifiablePaths);

        Assert.False(iso.DirectoryExists(@"D:\Pilotes"));
        Assert.Null(iso.TryReadText(@"\\serveur\reglages.reg"));
        Assert.Equal([@"D:\Pilotes", @"\\serveur\reglages.reg"], iso.UnverifiablePaths);
    }
}
