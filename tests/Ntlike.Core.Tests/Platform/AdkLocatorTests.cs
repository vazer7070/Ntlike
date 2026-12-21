using System.Runtime.InteropServices;
using Ntlike.Platform.Windows;

namespace Ntlike.Core.Tests.Platform;

public class AdkLocatorTests
{
    [Fact]
    public void NoAdk_ReportsEveryComponentAsMissing()
    {
        var info = AdkLocator.Locate(FakeHost.WithSystemTools().ToProbe());

        Assert.False(info.IsInstalled);
        Assert.Null(info.KitsRoot);
        Assert.Null(info.AdkRoot);
        Assert.Equal("amd64", info.HostArchitectureFolder);
        Assert.Equal(AdkComponents.All, info.MissingComponents);
        Assert.Contains("non installé", info.Describe(), StringComparison.Ordinal);
    }

    [Fact]
    public void KitsRoot_IsReadFromTheWow64KeyFirst()
    {
        var host = new FakeHost()
            .WithAdk(@"D:\Kits\10\", registry: false)
            .WithAdk(@"E:\Kits\10\", registry: false)
            .Registry(AdkLocator.InstalledRootsKeyWow64, AdkLocator.KitsRootValueName, @"D:\Kits\10\")
            .Registry(AdkLocator.InstalledRootsKey, AdkLocator.KitsRootValueName, @"E:\Kits\10\");

        var info = AdkLocator.Locate(host.ToProbe());

        Assert.Equal(@"D:\Kits\10\", info.KitsRoot);
        Assert.Equal(@"D:\Kits\10\Assessment and Deployment Kit", info.AdkRoot);
        Assert.Equal(@"D:\Kits\10\Assessment and Deployment Kit\Deployment Tools", info.DeploymentToolsPath);
        Assert.Equal(@"HKLM\" + AdkLocator.InstalledRootsKeyWow64 + @"\KitsRoot10", info.KitsRootSource);
    }

    [Fact]
    public void KitsRoot_FallsBackToTheNativeKey()
    {
        var host = new FakeHost()
            .WithAdk(@"E:\Kits\10\", registry: false)
            .Registry(AdkLocator.InstalledRootsKey, AdkLocator.KitsRootValueName, @"E:\Kits\10\");

        var info = AdkLocator.Locate(host.ToProbe());

        Assert.Equal(@"E:\Kits\10\", info.KitsRoot);
        Assert.Equal(@"E:\Kits\10\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg\oscdimg.exe", info.OscdimgPath);
    }

    [Fact]
    public void KitsRoot_FallsBackToTheDefaultLocation()
    {
        var host = new FakeHost().WithAdk(registry: false);

        var info = AdkLocator.Locate(host.ToProbe());

        Assert.Equal(FakeHost.DefaultKitsRoot, info.KitsRoot);
        Assert.Equal(AdkLocator.DefaultLocationSource, info.KitsRootSource);
        Assert.True(info.IsInstalled);
    }

    [Fact]
    public void RegistryRootWithoutAdk_IsSkippedForTheDefaultLocation()
    {
        // KitsRoot10 écrit par le seul Windows SDK, ADK installé à l'emplacement par défaut.
        var host = new FakeHost()
            .Directory(@"D:\SDK\10")
            .Registry(AdkLocator.InstalledRootsKeyWow64, AdkLocator.KitsRootValueName, @"D:\SDK\10\")
            .WithAdk(registry: false);

        var info = AdkLocator.Locate(host.ToProbe());

        Assert.Equal(FakeHost.DefaultKitsRoot, info.KitsRoot);
        Assert.True(info.IsInstalled);
    }

    [Fact]
    public void RegistryRootWithoutAdkFolder_IsReportedAsNotInstalled()
    {
        var host = new FakeHost()
            .Directory(@"D:\SDK\10")
            .Registry(AdkLocator.InstalledRootsKeyWow64, AdkLocator.KitsRootValueName, @"D:\SDK\10\");

        var info = AdkLocator.Locate(host.ToProbe());

        Assert.False(info.IsInstalled);
        Assert.Equal(@"D:\SDK\10\", info.KitsRoot);
        Assert.Contains("introuvable", info.Describe(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"D:\Kits\10")]
    [InlineData(@"""D:\Kits\10\""")]
    [InlineData(@"D:/Kits/10/")]
    public void KitsRoot_IsNormalized(string registryValue)
    {
        var host = new FakeHost()
            .WithAdk(@"D:\Kits\10\", registry: false)
            .Registry(AdkLocator.InstalledRootsKeyWow64, AdkLocator.KitsRootValueName, registryValue);

        var info = AdkLocator.Locate(host.ToProbe());

        Assert.Equal(@"D:\Kits\10\", info.KitsRoot);
        Assert.Equal(@"D:\Kits\10\Assessment and Deployment Kit", info.AdkRoot);
    }

    [Theory]
    [InlineData("Kits\\10")]
    [InlineData("   ")]
    public void UnusableRegistryValue_IsIgnored(string registryValue)
    {
        var host = new FakeHost()
            .WithAdk(registry: false)
            .Registry(AdkLocator.InstalledRootsKeyWow64, AdkLocator.KitsRootValueName, registryValue);

        var info = AdkLocator.Locate(host.ToProbe());

        Assert.Equal(FakeHost.DefaultKitsRoot, info.KitsRoot);
    }

    [Fact]
    public void WinPEAddon_RequiresWinPEWim()
    {
        var host = new FakeHost()
            .WithAdk(winPE: false)
            .Directory(FakeHost.DefaultAdkRoot + @"\Windows Preinstallation Environment\amd64\en-us");

        var info = AdkLocator.Locate(host.ToProbe());

        Assert.Null(info.WinPEAddonPath);
        Assert.Empty(info.WinPEArchitectures);
        Assert.Equal(AdkComponents.WinPEAddon, info.MissingComponents);
        Assert.Contains("module WinPE", info.Describe(), StringComparison.Ordinal);
    }

    [Fact]
    public void DeploymentToolsAbsent_ReportsDismAndOscdimgAsMissing()
    {
        var host = new FakeHost().WithAdk(dism: false, oscdimg: false);

        var info = AdkLocator.Locate(host.ToProbe());

        Assert.True(info.IsInstalled);
        Assert.Null(info.DeploymentToolsPath);
        Assert.Null(info.DismPath);
        Assert.Null(info.OscdimgPath);
        Assert.Equal(AdkComponents.Dism | AdkComponents.Oscdimg, info.MissingComponents);
        Assert.NotNull(info.WinPEAddonPath);
    }

    [Fact]
    public void Versions_ComeFromTheUninstallEntries()
    {
        var host = new FakeHost()
            .WithAdk()
            .Uninstall("{old-adk}", "Windows Assessment and Deployment Kit - Windows 10", "10.1.19041.1")
            .Uninstall("{adk}", "Windows Assessment and Deployment Kit", "10.1.26100.2454")
            .Uninstall("{winpe}", "Windows Assessment and Deployment Kit Windows Preinstallation Environment Add-ons", "10.1.26100.2454", wow64: false)
            .Uninstall("{sdk}", "Windows Software Development Kit - Windows 10.0.26100.1", "10.1.26100.1")
            .Uninstall("{broken}", "Windows Assessment and Deployment Kit", "inconnue");

        var info = AdkLocator.Locate(host.ToProbe());

        Assert.Equal(new Version(10, 1, 26100, 2454), info.Version);
        Assert.Equal(new Version(10, 1, 26100, 2454), info.WinPEAddonVersion);
        Assert.Equal(new Version(10, 0, 26100, 2454), info.DismVersion);
    }

    [Fact]
    public void WinPEVersion_IsIgnoredWithoutWinPEFiles()
    {
        var host = new FakeHost()
            .WithAdk(winPE: false)
            .Uninstall("{winpe}", "Windows Assessment and Deployment Kit Windows Preinstallation Environment Add-ons", "10.1.26100.2454");

        var info = AdkLocator.Locate(host.ToProbe());

        Assert.Null(info.WinPEAddonVersion);
        Assert.Null(info.Version);
        Assert.Contains("version inconnue", info.Describe(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Architecture.X64, "amd64")]
    [InlineData(Architecture.Arm64, "arm64")]
    [InlineData(Architecture.X86, "x86")]
    [InlineData(Architecture.Arm, null)]
    public void ArchitectureFolder_MapsTheHostArchitecture(Architecture architecture, string? expected)
    {
        Assert.Equal(expected, AdkLocator.ArchitectureFolder(architecture));
    }

    [Fact]
    public void OscdimgFolders_StartWithTheHostArchitecture()
    {
        Assert.Equal(new[] { "amd64", "x86" }, AdkLocator.OscdimgArchitectureFolders(Architecture.X64));
        Assert.Equal(new[] { "arm64", "x86", "amd64" }, AdkLocator.OscdimgArchitectureFolders(Architecture.Arm64));
        Assert.Equal(new[] { "x86" }, AdkLocator.OscdimgArchitectureFolders(Architecture.X86));
        Assert.Empty(AdkLocator.OscdimgArchitectureFolders(Architecture.Arm));
    }

    [Fact]
    public void DescribeComponents_UsesFrenchNames()
    {
        Assert.Equal("aucun", AdkInfo.DescribeComponents(AdkComponents.None));
        Assert.Equal(
            "DISM (Deployment Tools), oscdimg (Deployment Tools), module WinPE",
            AdkInfo.DescribeComponents(AdkComponents.All));
    }
}
