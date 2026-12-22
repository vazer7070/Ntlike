using System.Runtime.InteropServices;
using Ntlike.Core.Planning;
using Ntlike.Platform.Windows;

namespace Ntlike.Core.Tests.Platform;

public class WindowsToolLocatorTests
{
    private const string AdkDism = FakeHost.DefaultAdkRoot + @"\Deployment Tools\amd64\DISM\dism.exe";
    private const string AdkOscdimg = FakeHost.DefaultAdkRoot + @"\Deployment Tools\amd64\Oscdimg\oscdimg.exe";

    [Fact]
    public void UnknownHost_UsesBareToolNames()
    {
        var locator = new WindowsToolLocator(ToolProbe.None);

        Assert.Equal("dism.exe", locator.DismPath);
        Assert.Equal("reg.exe", locator.RegPath);
        Assert.Equal("powershell.exe", locator.PowerShellPath);
        Assert.Equal("djoin.exe", locator.DjoinPath);
        Assert.Equal("expand.exe", locator.ExpandPath);
        Assert.Equal("icacls.exe", locator.IcaclsPath);
        Assert.Null(locator.DismVersion);
        Assert.Null(locator.OscdimgPath);
        Assert.Null(locator.WinPEAddonPath);
        Assert.Equal(DismSource.SearchPath, locator.Tools.DismSource);
        Assert.False(locator.UsesAdkDism);
        Assert.False(locator.Adk.IsInstalled);
        Assert.Equal(AdkComponents.All, locator.Adk.MissingComponents);
    }

    [Fact]
    public void DefaultConstructor_IsSafeOnAnyHost()
    {
        var locator = new WindowsToolLocator();

        if (OperatingSystem.IsWindows())
        {
            Assert.EndsWith("dism.exe", locator.DismPath, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith("reg.exe", locator.RegPath, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith("powershell.exe", locator.PowerShellPath, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith("djoin.exe", locator.DjoinPath, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith("expand.exe", locator.ExpandPath, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith("icacls.exe", locator.IcaclsPath, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            Assert.Equal("dism.exe", locator.DismPath);
            Assert.Equal("reg.exe", locator.RegPath);
            Assert.Equal("powershell.exe", locator.PowerShellPath);
            Assert.Equal("djoin.exe", locator.DjoinPath);
            Assert.Equal("expand.exe", locator.ExpandPath);
            Assert.Equal("icacls.exe", locator.IcaclsPath);
            Assert.Null(locator.OscdimgPath);
            Assert.Null(locator.WinPEAddonPath);
        }

        Assert.False(string.IsNullOrWhiteSpace(locator.Tools.Describe()));
    }

    [Fact]
    public void SystemTools_ComeFromSystem32()
    {
        var locator = new WindowsToolLocator(FakeHost.WithSystemTools().ToProbe());

        Assert.Equal(@"C:\Windows\System32\dism.exe", locator.DismPath);
        Assert.Equal(@"C:\Windows\System32\reg.exe", locator.RegPath);
        Assert.Equal(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", locator.PowerShellPath);
        Assert.Equal(@"C:\Windows\System32\djoin.exe", locator.DjoinPath);
        Assert.Equal(@"C:\Windows\System32\expand.exe", locator.ExpandPath);
        Assert.Equal(@"C:\Windows\System32\icacls.exe", locator.IcaclsPath);
        Assert.Equal(new Version(10, 0, 26100, 1), locator.DismVersion);
        Assert.Equal(DismSource.System, locator.Tools.DismSource);
        Assert.Null(locator.OscdimgPath);
        Assert.Null(locator.WinPEAddonPath);
        Assert.False(locator.Adk.IsInstalled);
    }

    [Fact]
    public void Wow64Process_ReachesNativeToolsThroughSysnative()
    {
        var host = FakeHost.WithSystemTools(systemFolder: "Sysnative");
        host.Is64BitProcess = false;

        var locator = new WindowsToolLocator(host.ToProbe());

        Assert.Equal(@"C:\Windows\Sysnative\dism.exe", locator.DismPath);
        Assert.Equal(@"C:\Windows\Sysnative\reg.exe", locator.RegPath);
        Assert.Equal(@"C:\Windows\Sysnative\WindowsPowerShell\v1.0\powershell.exe", locator.PowerShellPath);
        Assert.Equal(@"C:\Windows\Sysnative\djoin.exe", locator.DjoinPath);
        Assert.Equal(@"C:\Windows\Sysnative\expand.exe", locator.ExpandPath);
        Assert.Equal(@"C:\Windows\Sysnative\icacls.exe", locator.IcaclsPath);
        Assert.Equal(@"C:\Windows\Sysnative\takeown.exe", locator.TakeownPath);
        Assert.Equal(@"C:\Windows\Sysnative\cmd.exe", locator.CommandProcessorPath);
    }

    [Fact]
    public void MissingSystemFiles_FallBackToBareNames()
    {
        var host = new FakeHost();

        var locator = new WindowsToolLocator(host.ToProbe());

        Assert.Equal("dism.exe", locator.DismPath);
        Assert.Equal("reg.exe", locator.RegPath);
        Assert.Equal("powershell.exe", locator.PowerShellPath);
        Assert.Equal("djoin.exe", locator.DjoinPath);
        Assert.Equal("expand.exe", locator.ExpandPath);
        Assert.Equal("icacls.exe", locator.IcaclsPath);
    }

    [Fact]
    public void ToolLocator_IsUsedThroughTheInterface()
    {
        // Les membres ajoutés à IToolLocator ont une implémentation par défaut (nom seul, version inconnue) : ceux du
        // localisateur Windows doivent bien la remplacer quand il est utilisé comme IToolLocator.
        IToolLocator locator = new WindowsToolLocator(FakeHost.WithSystemTools().ToProbe());
        IToolLocator fallback = DefaultToolLocator.Instance;

        Assert.Equal(@"C:\Windows\System32\djoin.exe", locator.DjoinPath);
        Assert.Equal(@"C:\Windows\System32\expand.exe", locator.ExpandPath);
        Assert.Equal(@"C:\Windows\System32\icacls.exe", locator.IcaclsPath);
        Assert.Equal(new Version(10, 0, 26100, 1), locator.DismVersion);
        Assert.Equal(("djoin.exe", "expand.exe", "icacls.exe"), (fallback.DjoinPath, fallback.ExpandPath, fallback.IcaclsPath));
        Assert.Equal(("takeown.exe", "cmd.exe"), (fallback.TakeownPath, fallback.CommandProcessorPath));
        Assert.Null(fallback.DismVersion);
    }

    [Theory]
    [InlineData("10.0.26100.2454", "10.0.22621.1", true)]
    [InlineData("10.0.26100.1", "10.0.26100.5074", false)]
    [InlineData("10.0.26100.1", "10.0.26100.1", false)]
    [InlineData(null, "10.0.22621.1", false)]
    [InlineData("10.0.26100.2454", null, false)]
    public void AdkDism_IsPreferredOnlyWhenStrictlyNewer(string? adkVersion, string? systemVersion, bool expectAdk)
    {
        var host = FakeHost.WithSystemTools(systemVersion).WithAdk(dismVersion: adkVersion);

        var locator = new WindowsToolLocator(host.ToProbe());

        Assert.Equal(expectAdk, locator.UsesAdkDism);
        Assert.Equal(expectAdk ? AdkDism : @"C:\Windows\System32\dism.exe", locator.DismPath);
        Assert.Equal(AdkDism, locator.Adk.DismPath);
        Assert.Equal(systemVersion is null ? null : Version.Parse(systemVersion), locator.Tools.SystemDismVersion);
    }

    [Fact]
    public void AdkDism_IsUsedWhenTheSystemHasNone()
    {
        var host = new FakeHost().WithAdk(dismVersion: null);

        var locator = new WindowsToolLocator(host.ToProbe());

        Assert.Equal(AdkDism, locator.DismPath);
        Assert.Equal(DismSource.Adk, locator.Tools.DismSource);
        Assert.Null(locator.Tools.SystemDismPath);
    }

    [Theory]
    [InlineData(true, "10.0.26100.2454", "10.0.22621.1", true)]
    [InlineData(true, "10.0.22621.1", "10.0.26100.1", false)]
    [InlineData(true, null, null, false)]
    [InlineData(false, null, null, true)]
    [InlineData(false, "10.0.19041.1", null, true)]
    public void PreferAdkDism_Rule(bool systemExists, string? adk, string? system, bool expected)
    {
        var result = WindowsToolSet.PreferAdkDism(
            adk is null ? null : Version.Parse(adk),
            systemExists,
            system is null ? null : Version.Parse(system));

        Assert.Equal(expected, result);
    }

    [Fact]
    public void Oscdimg_AndWinPE_ComeFromTheAdk()
    {
        var host = FakeHost.WithSystemTools().WithAdk(architectures: ["amd64", "x86", "arm64"]);

        var locator = new WindowsToolLocator(host.ToProbe());

        Assert.Equal(AdkOscdimg, locator.OscdimgPath);
        Assert.Equal(FakeHost.DefaultAdkRoot + @"\Windows Preinstallation Environment", locator.WinPEAddonPath);
        Assert.Equal(new[] { "amd64", "arm64", "x86" }, locator.Adk.WinPEArchitectures);
        Assert.Equal(AdkComponents.None, locator.Adk.MissingComponents);
    }

    [Fact]
    public void Arm64Host_UsesArm64DeploymentTools()
    {
        var host = FakeHost.WithSystemTools().WithAdk(architectures: ["arm64", "amd64", "x86"]);
        host.Architecture = Architecture.Arm64;

        var locator = new WindowsToolLocator(host.ToProbe());

        Assert.Equal("arm64", locator.Adk.HostArchitectureFolder);
        Assert.Equal(FakeHost.DefaultAdkRoot + @"\Deployment Tools\arm64\DISM\dism.exe", locator.DismPath);
        Assert.Equal(FakeHost.DefaultAdkRoot + @"\Deployment Tools\arm64\Oscdimg\oscdimg.exe", locator.OscdimgPath);
    }

    [Fact]
    public void Arm64Host_WithoutArm64Tools_KeepsSystemDismAndFallsBackToX86Oscdimg()
    {
        var host = FakeHost.WithSystemTools().WithAdk(architectures: ["amd64", "x86"]);
        host.Architecture = Architecture.Arm64;

        var locator = new WindowsToolLocator(host.ToProbe());

        Assert.Equal(@"C:\Windows\System32\dism.exe", locator.DismPath);
        Assert.Null(locator.Adk.DismPath);
        Assert.Equal(FakeHost.DefaultAdkRoot + @"\Deployment Tools\x86\Oscdimg\oscdimg.exe", locator.OscdimgPath);
        Assert.True(locator.Adk.MissingComponents.HasFlag(AdkComponents.Dism));
        Assert.False(locator.Adk.MissingComponents.HasFlag(AdkComponents.Oscdimg));
    }

    [Fact]
    public void X64Host_PrefersAmd64OscdimgOverX86()
    {
        var host = FakeHost.WithSystemTools().WithAdk(architectures: ["x86", "amd64"]);

        var locator = new WindowsToolLocator(host.ToProbe());

        Assert.Equal(AdkOscdimg, locator.OscdimgPath);
    }

    [Fact]
    public void UnsupportedArchitecture_FindsNoAdkTool()
    {
        var host = FakeHost.WithSystemTools().WithAdk(architectures: ["amd64", "x86", "arm64"]);
        host.Architecture = Architecture.Arm;

        var locator = new WindowsToolLocator(host.ToProbe());

        Assert.Null(locator.Adk.HostArchitectureFolder);
        Assert.Null(locator.OscdimgPath);
        Assert.Equal(@"C:\Windows\System32\dism.exe", locator.DismPath);
    }

    [Fact]
    public void Refresh_ResolvesTheHostAgain()
    {
        var host = FakeHost.WithSystemTools();
        var locator = new WindowsToolLocator(host.ToProbe());
        Assert.Null(locator.OscdimgPath);

        host.WithAdk();
        Assert.Null(locator.OscdimgPath);

        locator.Refresh();
        Assert.Equal(AdkOscdimg, locator.OscdimgPath);
    }

    [Fact]
    public void Describe_ListsTheSelectedTools()
    {
        var host = FakeHost.WithSystemTools("10.0.22621.1").WithAdk()
            .Uninstall("{adk}", "Windows Assessment and Deployment Kit", "10.1.26100.2454");

        var text = new WindowsToolLocator(host.ToProbe()).Tools.Describe();

        Assert.Contains(AdkDism, text, StringComparison.Ordinal);
        Assert.Contains("plus récent que celui du système (10.0.22621.1)", text, StringComparison.Ordinal);
        Assert.Contains(@"C:\Windows\System32\reg.exe", text, StringComparison.Ordinal);
        Assert.Contains(AdkOscdimg, text, StringComparison.Ordinal);
        Assert.Contains("ADK 10.1.26100.2454", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Describe_WithoutAdk_MentionsTheImapiFallback()
    {
        var text = new WindowsToolLocator(FakeHost.WithSystemTools().ToProbe()).Tools.Describe();

        Assert.Contains("IMAPI2", text, StringComparison.Ordinal);
        Assert.Contains("non installé", text, StringComparison.Ordinal);
    }
}
