using Ntlike.App.Services.Source;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Tests.ViewModels.Source;

public sealed class ToolStatusTests
{
    private sealed class Tools : IToolLocator
    {
        public string DismPath { get; init; } = @"C:\Windows\System32\dism.exe";

        public string RegPath => @"C:\Windows\System32\reg.exe";

        public string PowerShellPath => @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";

        public string? OscdimgPath { get; init; }

        public string? WinPEAddonPath { get; init; }

        public Version? DismVersion { get; init; }
    }

    [Fact]
    public void DescribesTheToolsOfTheMachine()
    {
        var provider = new LocatorToolStatusProvider(
            new Tools { DismVersion = new Version(10, 0, 26100, 1742), OscdimgPath = @"C:\ADK\oscdimg.exe" },
            new FakeHostEnvironment());

        var report = provider.GetTools();

        Assert.Equal(["DISM", "Windows PowerShell", "oscdimg", "Module WinPE"], report.Items.Select(i => i.Name));
        Assert.Equal("Version 10.0.26100.1742", report.Items[0].Summary);
        Assert.Equal(ToolAvailability.Available, report.Items[2].Availability);
        Assert.Equal(@"C:\ADK\oscdimg.exe", report.Items[2].Path);
        Assert.Equal(ToolAvailability.Optional, report.Items[3].Availability);
        Assert.Contains("boot.wim", report.Items[3].Summary, StringComparison.Ordinal);
        Assert.True(report.IsAdkInstalled);
    }

    [Theory]
    [InlineData(@"D:\Kits\10", @"D:\Kits\10")]
    [InlineData("  \"D:\\Kits\\10\\\" ", @"D:\Kits\10")]
    [InlineData(@"D:\Kits\10\Assessment and Deployment Kit", @"D:\Kits\10")]
    [InlineData(@"D:\Kits\10\assessment and deployment kit\", @"D:\Kits\10")]
    [InlineData(@"D:\Autre", null)]
    [InlineData("Kits", null)]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void FindsTheKitsRootOfAChosenFolder(string? chosen, string? expected)
    {
        var root = AdkFolder.FindKitsRoot(chosen, path => WinPath.EqualsPath(path, @"D:\Kits\10\Assessment and Deployment Kit"));

        Assert.True(expected is null ? root is null : WinPath.EqualsPath(expected, root), $"Obtenu : {root}");
    }

    [Fact]
    public void NothingIsAssertedOutsideWindows()
    {
        var provider = new LocatorToolStatusProvider(new Tools(), new FakeHostEnvironment { IsWindows = false, IsElevated = false });

        var report = provider.GetTools(refresh: true);

        Assert.Equal(ToolAvailability.Unknown, report.Items[0].Availability);
        Assert.Null(report.IsAdkInstalled);
        Assert.False(provider.GetElevation().IsElevated);
        Assert.False(provider.GetElevation().CanRestartElevated);
    }

    [Fact]
    public void ExplainsTheMissingRights()
    {
        var elevated = new LocatorToolStatusProvider(new Tools(), new FakeHostEnvironment());
        var limited = new LocatorToolStatusProvider(new Tools(), new FakeHostEnvironment { IsElevated = false });

        Assert.Contains("droits d'administrateur", elevated.GetElevation().Description, StringComparison.Ordinal);
        Assert.True(elevated.GetElevation().IsElevated);
        Assert.Contains("administrateur", limited.GetElevation().Description, StringComparison.Ordinal);
        Assert.Contains("Exécuter en tant qu'administrateur", Assert.Throws<InvalidOperationException>(() => limited.RestartElevated()).Message, StringComparison.Ordinal);
    }
}
