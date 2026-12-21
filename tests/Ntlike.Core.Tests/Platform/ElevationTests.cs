using Ntlike.Platform.Windows;

namespace Ntlike.Core.Tests.Platform;

public class ElevationTests
{
    [Fact]
    public void IsElevated_MatchesTheDetailedStatus()
    {
        var status = Elevation.GetStatus();

        Assert.Equal(status.IsElevated, Elevation.IsElevated());
        Assert.Equal(OperatingSystem.IsWindows(), status.IsWindows);
        Assert.False(status.IsElevated && status.CanElevate);
        Assert.False(string.IsNullOrWhiteSpace(status.Describe()));
    }

    [NonWindowsFact]
    public void OutsideWindows_NothingIsElevated()
    {
        var status = Elevation.GetStatus();

        Assert.False(Elevation.IsElevated());
        Assert.Equal(new ElevationStatus(IsWindows: false, IsElevated: false, CanElevate: false), status);
        Assert.Contains("autre que Windows", status.Describe(), StringComparison.Ordinal);
    }

    [Fact]
    public void Describe_CoversEachState()
    {
        Assert.Contains("droits d'administrateur", new ElevationStatus(true, true, false).Describe(), StringComparison.Ordinal);
        Assert.Contains("en tant qu'administrateur", new ElevationStatus(true, false, true).Describe(), StringComparison.Ordinal);
        Assert.Contains("n'est pas administrateur", new ElevationStatus(true, false, false).Describe(), StringComparison.Ordinal);
    }

    [Fact]
    public void ElevatedStartInfo_UsesRunAsAndWindowsQuoting()
    {
        var info = Elevation.CreateElevatedStartInfo(
            @"C:\Program Files\NTLike\ntlike.exe",
            ["build", @"C:\Mes presets\poste.json", "--iso", ""],
            @"C:\Mes presets");

        Assert.Equal(@"C:\Program Files\NTLike\ntlike.exe", info.FileName);
        Assert.Equal(@"build ""C:\Mes presets\poste.json"" --iso """"", info.Arguments);
        Assert.Equal("runas", info.Verb);
        Assert.True(info.UseShellExecute);
        Assert.Equal(@"C:\Mes presets", info.WorkingDirectory);
    }

    [Fact]
    public void ElevatedStartInfo_RequiresAnExecutable()
    {
        Assert.Throws<ArgumentException>(() => Elevation.CreateElevatedStartInfo("  "));
        Assert.Equal(string.Empty, Elevation.CreateElevatedStartInfo("ntlike.exe").Arguments);
    }
}
