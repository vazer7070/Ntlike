using Ntlike.Core.Dism.Parsing;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Tests.Dism.Parsing;

public class ListParsersTests
{
    [Theory]
    [InlineData("lf")]
    [InlineData("crlf")]
    public void MountedImages_ReadsEveryMountAndStatus(string endings)
    {
        var text = DismSamples.WithLineEndings(DismSamples.Read("get-mountedimageinfo.txt"), endings);

        var mounts = MountedImageParser.Parse(text);

        Assert.Collection(
            mounts,
            os =>
            {
                Assert.Equal(@"C:\NTLike\mnt\os", os.MountDir);
                Assert.Equal(@"C:\NTLike\work\install.wim", os.ImageFile);
                Assert.Equal(6, os.Index);
                Assert.True(os.ReadWrite);
                Assert.Equal("Ok", os.Status);
                Assert.True(os.IsOk);
                Assert.Equal(MountStatus.Ok, os.GetStatus());
                Assert.Null(os.GetRecoveryAdvice());
            },
            re =>
            {
                Assert.Equal(@"C:\NTLike\mnt\re", re.MountDir);
                Assert.Equal(1, re.Index);
                Assert.False(re.ReadWrite);
                Assert.True(re.NeedsRemount);
                Assert.Equal(MountStatus.NeedsRemount, re.GetStatus());
                Assert.Contains("/Remount-Image", re.GetRecoveryAdvice());
            });
    }

    [Fact]
    public void MountedImages_NoneFound_ReturnsEmpty() =>
        Assert.Empty(MountedImageParser.Parse(DismSamples.Read("get-mountedimageinfo-none.txt")));

    [Theory]
    [InlineData("Ok", MountStatus.Ok)]
    [InlineData("OK", MountStatus.Ok)]
    [InlineData("Needs Remount", MountStatus.NeedsRemount)]
    [InlineData("needs remount", MountStatus.NeedsRemount)]
    [InlineData("Invalid", MountStatus.Invalid)]
    [InlineData("", MountStatus.Unknown)]
    [InlineData("Corrupted", MountStatus.Unknown)]
    public void MountStatus_IsParsedTolerantly(string raw, MountStatus expected) =>
        Assert.Equal(expected, DismStates.ParseMountStatus(raw));

    [Fact]
    public void MountedImage_InvalidStatus_AdvisesDiscardThenCleanup()
    {
        var advice = new MountedImageInfo { MountDir = @"C:\m", Status = "Invalid" }.GetRecoveryAdvice();

        Assert.NotNull(advice);
        Assert.Contains("/Discard", advice);
        Assert.Contains("/Cleanup-Mountpoints", advice);
    }

    [Fact]
    public void ProvisionedAppx_ReadsEveryPackage()
    {
        var packages = AppxPackageParser.Parse(DismSamples.Read("get-provisionedappxpackages.txt"));

        Assert.Equal(2, packages.Count);
        var calculator = packages[0];
        Assert.Equal("Microsoft.WindowsCalculator", calculator.DisplayName);
        Assert.Equal("2021.2405.2.0", calculator.Version);
        Assert.Equal("neutral", calculator.Architecture);
        Assert.Equal("~", calculator.ResourceId);
        Assert.Equal("Microsoft.WindowsCalculator_2021.2405.2.0_neutral_~_8wekyb3d8bbwe", calculator.PackageName);
        Assert.Equal("all", calculator.Regions);
        Assert.Equal("Microsoft.WindowsTerminal", packages[1].DisplayName);
    }

    [Fact]
    public void ProvisionedAppx_MissingFields_AreToleratedOrSkipped()
    {
        const string text = """
            PackageName : Microsoft.BingWeather_4.53.52892.0_neutral_~_8wekyb3d8bbwe

            DisplayName : Microsoft.Sans.PackageName

            Version : 1.0.0.0
            """;

        var packages = AppxPackageParser.Parse(text);

        Assert.Equal(2, packages.Count);
        Assert.Equal("Microsoft.BingWeather", packages[0].DisplayName);
        Assert.Null(packages[0].Regions);
        Assert.Equal("Microsoft.Sans.PackageName", packages[1].DisplayName);
        Assert.Equal(string.Empty, packages[1].PackageName);
    }

    [Fact]
    public void Capabilities_ListFormat()
    {
        var capabilities = CapabilityParser.Parse(DismSamples.Read("get-capabilities.txt"));

        Assert.Collection(
            capabilities,
            c =>
            {
                Assert.Equal("App.StepsRecorder~~~~0.0.1.0", c.Name);
                Assert.Equal(InstallState.Installed, c.State);
                Assert.Equal("Installed", c.RawState);
            },
            c =>
            {
                Assert.Equal("Browser.InternetExplorer~~~~0.0.11.0", c.Name);
                Assert.Equal(InstallState.NotPresent, c.State);
            });
    }

    [Fact]
    public void Capabilities_TableFormat()
    {
        const string text = """
            Capability listing:

            ------------------------------------------- | -----------------
            Capability Identity                         | State
            ------------------------------------------- | -----------------
            Language.Basic~~~fr-FR~0.0.1.0              | Installed
            OpenSSH.Client~~~~0.0.1.0                   | Install Pending
            Media.WindowsMediaPlayer~~~~0.0.12.0        | Removed

            The operation completed successfully.
            """;

        var capabilities = CapabilityParser.Parse(text);

        Assert.Equal(
            [
                ("Language.Basic~~~fr-FR~0.0.1.0", InstallState.Installed),
                ("OpenSSH.Client~~~~0.0.1.0", InstallState.InstallPending),
                ("Media.WindowsMediaPlayer~~~~0.0.12.0", InstallState.Removed),
            ],
            capabilities.Select(c => (c.Name, c.State)));
    }

    [Theory]
    [InlineData("Installed", InstallState.Installed)]
    [InlineData("Not Present", InstallState.NotPresent)]
    [InlineData("Install Pending", InstallState.InstallPending)]
    [InlineData("Uninstall Pending", InstallState.UninstallPending)]
    [InlineData("Staged", InstallState.Staged)]
    [InlineData("Superseded", InstallState.Superseded)]
    [InlineData("Partially Installed", InstallState.PartiallyInstalled)]
    [InlineData("Removed", InstallState.Removed)]
    [InlineData("not  present", InstallState.NotPresent)]
    [InlineData("Quelque chose", InstallState.Unknown)]
    [InlineData("", InstallState.Unknown)]
    public void InstallState_AllDismValues(string raw, InstallState expected) =>
        Assert.Equal(expected, DismStates.ParseInstallState(raw));

    [Theory]
    [InlineData("Enabled", FeatureState.Enabled)]
    [InlineData("Enable Pending", FeatureState.EnablePending)]
    [InlineData("Disabled", FeatureState.Disabled)]
    [InlineData("Disable Pending", FeatureState.DisablePending)]
    [InlineData("Disabled with Payload Removed", FeatureState.DisabledWithPayloadRemoved)]
    [InlineData("Bizarre", FeatureState.Unknown)]
    public void FeatureState_AllDismValues(string raw, FeatureState expected) =>
        Assert.Equal(expected, DismStates.ParseFeatureState(raw));

    [Theory]
    [InlineData("get-features-list.txt")]
    [InlineData("get-features-table.txt")]
    public void Features_ListAndTableGiveSameResult(string sample)
    {
        var features = FeatureParser.Parse(DismSamples.Crlf(DismSamples.Read(sample)));

        Assert.Equal(
            [
                ("Printing-PrintToPDFServices-Features", FeatureState.Enabled, "Enabled"),
                ("NetFx3", FeatureState.DisabledWithPayloadRemoved, "Disabled with Payload Removed"),
            ],
            features.Select(f => (f.Name, f.State, f.RawState)));
    }

    [Fact]
    public void Packages_VerbatimBlock_EmptyInstallTimeIsNull()
    {
        var package = Assert.Single(PackageParser.Parse(DismSamples.Read("get-packages-sa.txt")));

        Assert.Equal("Package_for_RollupFix~31bf3856ad364e35~amd64~~17134.345.1.5", package.Identity);
        Assert.Equal(InstallState.InstallPending, package.State);
        Assert.Equal("Install Pending", package.RawState);
        Assert.Equal("Security Update", package.ReleaseType);
        Assert.Null(package.InstallTime);
        Assert.True(DismStates.IsPending(package.State));
    }

    [Fact]
    public void Packages_BackToBackBlocksAndTable()
    {
        const string list = """
            Packages listing:
            Package Identity : Microsoft-Windows-Client-LanguagePack-Package~31bf3856ad364e35~amd64~fr-FR~10.0.26100.1742
            State : Installed
            Release Type : Language Pack
            Install Time : 06/09/2024 03:50
            Package Identity : Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.1742.1.10
            State : Superseded
            Release Type : Security Update
            Install Time : 06/09/2024 04:01
            """;
        const string table = """
            -------------------------------------------------------------------------------------------- | --------- | --------------- | ----------------
            Package Identity                                                                             | State     | Release Type    | Install Time
            -------------------------------------------------------------------------------------------- | --------- | --------------- | ----------------
            Microsoft-Windows-Client-LanguagePack-Package~31bf3856ad364e35~amd64~fr-FR~10.0.26100.1742   | Installed | Language Pack   | 06/09/2024 03:50
            Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.1742.1.10                                | Superseded | Security Update |
            """;

        var fromList = PackageParser.Parse(list);
        var fromTable = PackageParser.Parse(table);

        Assert.Equal(2, fromList.Count);
        Assert.Equal(
            fromList.Select(p => (p.Identity, p.State, p.ReleaseType)),
            fromTable.Select(p => (p.Identity, p.State, p.ReleaseType)));
        Assert.Equal("06/09/2024 03:50", fromList[0].InstallTime);
        Assert.Null(fromTable[1].InstallTime);
    }

    [Fact]
    public void Drivers_ListFormat()
    {
        var driver = Assert.Single(DriverParser.Parse(DismSamples.Read("get-drivers.txt")));

        Assert.Equal("oem0.inf", driver.PublishedName);
        Assert.Equal("iastorvd.inf", driver.OriginalFileName);
        Assert.False(driver.Inbox);
        Assert.Equal("SCSIAdapter", driver.ClassName);
        Assert.Equal("Intel Corporation", driver.ProviderName);
        Assert.Equal("10/7/2021", driver.Date);
        Assert.Equal("18.6.1.1016", driver.Version);
        Assert.Null(driver.BootCritical);
    }

    [Fact]
    public void Drivers_TableFormatWithMissingAndExtraCells()
    {
        const string text = """
            Obtaining list of 3rd party drivers from the driver store...

            Driver packages listing:

            -------------- | -------------------- | ----- | ----------- | ----------------- | ---------- | ------------
            Published Name | Original File Name   | Inbox | Class Name  | Provider Name     | Date       | Version
            -------------- | -------------------- | ----- | ----------- | ----------------- | ---------- | ------------
            oem3.inf       | e1d68x64.inf         | No    | Net         | Intel             | 01/03/2025 | 12.19.2.45
            oem7.inf       | rt640x64.inf         | Yes   | Net
            oem9.inf       | odd.inf              | No    | System      | A | B             | 02/02/2025 | 1.0 | extra
            """;

        var drivers = DriverParser.Parse(text);

        Assert.Equal(["oem3.inf", "oem7.inf", "oem9.inf"], drivers.Select(d => d.PublishedName));
        Assert.Equal("12.19.2.45", drivers[0].Version);
        Assert.True(drivers[1].Inbox);
        Assert.Null(drivers[1].ProviderName);
        Assert.Null(drivers[1].Version);
        Assert.Equal("A", drivers[2].ProviderName);
        Assert.Equal("02/02/2025 | 1.0 | extra", drivers[2].Version);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Driver packages listing:\n\nThe operation completed successfully.\n")]
    [InlineData("--------- | --------\nPublished Name | Inbox\n--------- | --------\n")]
    [InlineData("garbage without structure")]
    public void Drivers_EmptyOrHeaderOnly_ReturnsEmpty(string text) => Assert.Empty(DriverParser.Parse(text));

    [Fact]
    public void RecordReader_IgnoresProgressLinesInsideBlocks()
    {
        const string text = "Feature Name : A\r[=====   10.0%   ]\r[==========100.0%==========]\r\nState : Enabled\r\n";

        var record = Assert.Single(DismRecordReader.Read(text));

        Assert.Equal("A", record["Feature Name"]);
        Assert.Equal("Enabled", record["state"]);
        Assert.Null(record["Missing"]);
        Assert.Equal(2, record.Fields.Count);
    }

    [Fact]
    public void RecordReader_KeyWithoutSpaceBeforeColon_IsNotAField()
    {
        var records = DismRecordReader.Read("Version: 10.0.26100.1\nImage Version: 10.0.26100.2\nIndex : 1\n");

        var record = Assert.Single(records);
        Assert.Equal("1", record["Index"]);
        Assert.False(record.Contains("Version"));
    }
}
