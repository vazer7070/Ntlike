using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Media.Usb;
using Ntlike.Core.Planning;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Media.Usb;

/// <summary>Plan « clé USB » : étapes de chaque disposition, refus avant effacement, découpage.</summary>
public sealed class UsbKeyPlannerTests
{
    private const long Gigabyte = UsbTestData.Gigabyte;

    private static BuildPlan Plan(UsbKeyRequest? request = null, IPlanInputs? inputs = null) =>
        UsbKeyPlanner.BuildPlan(request ?? UsbTestData.Request(), TestTools.System32(), inputs ?? UsbTestData.Media(3 * Gigabyte));

    private static IEnumerable<string> Names(BuildPlan plan) => plan.Steps.Select(s => s.Id["usb:".Length..]);

    private static string Script(BuildPlan plan, string step) =>
        Assert.IsType<PowerShellAction>(Assert.Single(plan.Steps.Single(s => s.Id == "usb:" + step).Actions)).Script;

    private static string Code(BuildPlan plan, IssueSeverity severity = IssueSeverity.Error) => Assert.Single(plan.Issues, i => i.Severity == severity).Code;

    [Theory]
    [InlineData(UsbKeyLayout.MbrFat32)]
    [InlineData(UsbKeyLayout.GptFat32)]
    [InlineData(UsbKeyLayout.Fat32Ntfs)]
    public void Each_layout_gives_a_valid_plan(UsbKeyLayout layout)
    {
        var plan = Plan(UsbTestData.Request(layout: layout));

        Assert.Empty(plan.Issues);
        PlanAssert.WellFormed(plan.Steps);
        Assert.Equal(["workspace", "source", "disk", "copy", "boot", "finish"], Names(plan));
        foreach (var script in plan.Steps.SelectMany(s => s.OpensScope?.Rollback ?? []).Concat(plan.AllActions).OfType<PowerShellAction>())
        {
            ScriptChecks.AssertPowerShell51(script.Script);
            Assert.DoesNotContain(script.Script.Split("\r\n"), line => line.Contains('\n'));
        }

        var disk = Script(plan, "disk");
        Assert.Contains($"$NtlGpt = ${(layout == UsbKeyLayout.GptFat32 ? "true" : "false")}", disk);
        Assert.Contains($"$NtlTwoPartitions = ${(layout == UsbKeyLayout.Fat32Ntfs ? "true" : "false")}", disk);
        Assert.Contains($"$NtlBios = ${(layout == UsbKeyLayout.GptFat32 ? "false" : "true")}", Script(plan, "boot"));
    }

    private static readonly LinuxImageInfo Ubuntu = new()
    {
        Kind = LinuxImageKind.Casper,
        Distribution = "ubuntu",
        Texts = new Dictionary<string, string> { ["boot/grub/grub.cfg"] = "menuentry \"Ubuntu\" {\n linux /casper/vmlinuz ---\n initrd /casper/initrd\n}\n" },
    };

    private static readonly SizedFiles LinuxIso = new SizedFiles().Add(@"D:\ubuntu.iso", 3 * Gigabyte);

    [Fact]
    public void Linux_iso_is_written_as_it_is()
    {
        var plan = Plan(UsbTestData.Request(@"D:\ubuntu.iso", UsbKeyLayout.Raw) with { Linux = Ubuntu }, LinuxIso);

        Assert.Empty(plan.Issues);
        Assert.True(UsbKeyPlanner.IsUsbPlan(plan));
        PlanAssert.WellFormed(plan.Steps);
        Assert.Equal(["workspace", "disk", "write", "verify"], Names(plan));
        foreach (var script in plan.AllActions.OfType<PowerShellAction>())
        {
            ScriptChecks.AssertPowerShell51(script.Script);
        }

        ScriptChecks.AssertPowerShell51(new PowerShellScriptExporter().Export(plan));
        foreach (var step in new[] { "disk", "write", "verify" })
        {
            Assert.Contains(@"$NtlProtected = @('D:\ubuntu.iso', 'C:\NTLike')", Script(plan, step));
        }
    }

    [Fact]
    public void Raw_copy_is_checked()
    {
        Assert.Equal(UsbIssues.RawNeedsFile, Code(Plan(UsbTestData.Request(layout: UsbKeyLayout.Raw))));
        Assert.Equal(UsbIssues.NotBootable, Code(Plan(UsbTestData.Request(@"D:\ubuntu.iso", UsbKeyLayout.Raw), LinuxIso), IssueSeverity.Warning));
        Assert.Equal(UsbIssues.NotEnoughSpace, Code(Plan(UsbTestData.Request(@"D:\ubuntu.iso", UsbKeyLayout.Raw, UsbTestData.Key(size: 2 * Gigabyte)) with { Linux = Ubuntu }, LinuxIso)));
        Assert.Equal(UsbIssues.SourceNotFound, Code(Plan(UsbTestData.Request(@"D:\absent.iso", UsbKeyLayout.Raw), LinuxIso)));
    }

    [Fact]
    public void Persistence_follows_the_image()
    {
        var request = UsbTestData.Request(@"D:\ubuntu.iso") with { Linux = Ubuntu, Persistent = true };
        var plan = Plan(request, LinuxIso);
        Assert.Empty(plan.Issues);
        Assert.Contains("menu", Names(plan));
        Assert.Contains("$NtlPersistent = $true", Script(plan, "menu"));
        Assert.Contains("$NtlPersistent = $true", Script(plan, "source"));

        Assert.Equal(UsbIssues.NoPersistence, Code(Plan(request with { Layout = UsbKeyLayout.Raw }, LinuxIso), IssueSeverity.Warning));
        Assert.Equal(UsbIssues.NoPersistence, Code(Plan(request with { Linux = Ubuntu with { Kind = LinuxImageKind.Anaconda } }, LinuxIso), IssueSeverity.Warning));
        var persistent = Ubuntu with { Texts = new Dictionary<string, string> { ["boot/grub/grub.cfg"] = Ubuntu.Texts["boot/grub/grub.cfg"].Replace("---", "persistent ---", StringComparison.Ordinal) } };
        Assert.Empty(Plan(request with { Linux = persistent, Layout = UsbKeyLayout.Raw }, LinuxIso).Issues);
    }

    [Theory]
    [InlineData(@"D:\poste.qcow2", true)]
    [InlineData(@"D:\poste.VHDX", true)]
    [InlineData(@"D:\poste.raw", false)]
    public void A_virtual_disk_is_no_key(string source, bool isWarned)
    {
        var plan = Plan(UsbTestData.Request(source, UsbKeyLayout.Raw), new SizedFiles().Add(source, 1000));
        Assert.Equal(isWarned ? [(IssueSeverity.Warning, UsbIssues.VirtualDisk)] : [], plan.Issues.Select(i => (i.Severity, i.Code)));
    }

    [Theory]
    [InlineData("QFI\u00fb", 0, true)]
    [InlineData("vhdxfile", 0, true)]
    [InlineData("KDMV", 0, true)]
    [InlineData("conectix", 0, true)]
    [InlineData("conectix", 1536, false)]
    [InlineData("", 0, false)]
    public void A_virtual_disk_is_known_by_its_header(string signature, int offset, bool expected)
    {
        var file = Path.GetTempFileName();
        try
        {
            var data = new byte[2048];
            System.Text.Encoding.Latin1.GetBytes(signature).CopyTo(data, offset);
            File.WriteAllBytes(file, data);
            Assert.Equal(expected, UsbKeyPlanner.IsVirtualDisk(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Linux_folder_needs_no_boot_wim()
    {
        var files = new SizedFiles().Add(@"D:\Contenu\casper\vmlinuz", 1000).Add(@"D:\Contenu\EFI\boot\bootx64.efi", 1000);
        var plan = Plan(UsbTestData.Request(@"D:\Contenu"), files);

        Assert.Empty(plan.Issues);
        Assert.Contains("menu", Names(plan));
        Assert.Equal(
            @"casper\filesystem.squashfs dépasse 4 Go : choisissez la copie brute.",
            Assert.Single(Plan(UsbTestData.Request(@"D:\Contenu"), files.Add(@"D:\Contenu\casper\filesystem.squashfs", 5 * Gigabyte)).Issues).Message);
        Assert.DoesNotContain("menu", Names(Plan()));
    }

    [Fact]
    public void Disk_is_identified_in_the_plan()
    {
        var plan = Plan();
        var action = plan.Steps.Single(s => s.Id == "usb:disk").Actions[0];

        Assert.Equal("Effacer le disque 2, SanDisk Ultra, 30,0 Go, n° 4C530001, E:", action.Description);
        var script = ((PowerShellAction)action).Script;
        Assert.Contains("$NtlNumber = 2\r\n", script);
        Assert.Contains("$NtlSerial = '4C530001'\r\n", script);
        Assert.Contains("$NtlId = '305419896'\r\n", script);
        Assert.Contains(@"$NtlProtected = @('C:\NTLike\Media', 'C:\NTLike')", script);
        Assert.Contains("SanDisk Ultra", PlanTextRenderer.Render(plan));
    }

    [Fact]
    public void Exported_script_is_windows_powershell_51() => ScriptChecks.AssertPowerShell51(new PowerShellScriptExporter().Export(Plan()));

    [Theory]
    [InlineData(4 * Gigabyte - 1, false)]
    [InlineData(4 * Gigabyte, true)]
    public void Install_wim_is_split_above_4_GB(long size, bool split)
    {
        var plan = Plan(inputs: UsbTestData.Media(size));

        Assert.Empty(plan.Issues);
        Assert.Equal(split, Names(plan).Contains("split"));
        Assert.DoesNotContain("split", Names(Plan(UsbTestData.Request(layout: UsbKeyLayout.Fat32Ntfs), UsbTestData.Media(size))));
    }

    [Fact]
    public void Split_follows_the_size_of_an_iso_or_the_doubt()
    {
        var request = UsbTestData.Request(@"D:\Win11.iso");

        Assert.Contains("split", Names(Plan(request, new SizedFiles().Add(@"D:\Win11.iso", 6 * Gigabyte))));
        Assert.DoesNotContain("split", Names(Plan(request, new SizedFiles().Add(@"D:\Win11.iso", 700_000_000))));
        Assert.Contains("split", Names(Plan(request, NoPlanInputs.Instance)));
        Assert.Contains("/FileSize:{2}", Script(Plan(request, NoPlanInputs.Instance), "split"));
    }

    [Fact]
    public void Esd_above_4_GB_needs_ntfs()
    {
        var files = UsbTestData.Media(5 * Gigabyte, "install.esd");

        var refused = Plan(inputs: files);
        Assert.Equal(UsbIssues.FileTooLarge, Code(refused));
        Assert.Equal(@"sources\install.esd dépasse 4 Go : choisissez les partitions FAT32 et NTFS.", refused.Issues[0].Message);
        Assert.Empty(Plan(UsbTestData.Request(layout: UsbKeyLayout.Fat32Ntfs), files).Issues);

        // Un gros fichier n'est refusé que si le démarrage en a besoin : le reste ne va que sur NTFS.
        var twoPartitions = UsbTestData.Request(layout: UsbKeyLayout.Fat32Ntfs);
        Assert.Empty(Plan(twoPartitions, UsbTestData.Media(1).Add(@"C:\NTLike\Media\outils.vhdx", 5 * Gigabyte)).Issues);
        Assert.Equal(UsbIssues.FileTooLarge, Code(Plan(twoPartitions, UsbTestData.Media(1).Add(@"C:\NTLike\Media\boot\outils.wim", 5 * Gigabyte))));
        Assert.Equal(UsbIssues.FileTooLarge, Code(Plan(twoPartitions, UsbTestData.Media(1).Add(@"C:\NTLike\Media\sources\boot.wim", 5 * Gigabyte))));
    }

    [Theory]
    [InlineData(UsbKeyLayout.MbrFat32, 4, 3.8, true)]
    [InlineData(UsbKeyLayout.MbrFat32, 8, 3.8, false)]
    [InlineData(UsbKeyLayout.MbrFat32, 64, 40, true)]
    [InlineData(UsbKeyLayout.Fat32Ntfs, 64, 40, false)]
    public void Space_is_checked(UsbKeyLayout layout, int disk, double install, bool refused)
    {
        var plan = Plan(UsbTestData.Request(layout: layout, disk: UsbTestData.Key(size: disk * Gigabyte)), UsbTestData.Media((long)(install * Gigabyte)));

        Assert.Equal(refused ? [UsbIssues.NotEnoughSpace] : [], plan.Issues.Select(i => i.Code));
    }

    [Fact]
    public void Iso_bigger_than_the_disk_is_refused() =>
        Assert.Equal(UsbIssues.NotEnoughSpace, Code(Plan(UsbTestData.Request(@"D:\Win11.iso", disk: UsbTestData.Key(size: 4 * Gigabyte)), new SizedFiles().Add(@"D:\Win11.iso", 5 * Gigabyte))));

    [Fact]
    public void Forbidden_disks_are_refused()
    {
        Assert.Equal(UsbIssues.DiskRefused, Code(Plan(UsbTestData.Request(disk: UsbTestData.Key() with { IsSystem = true }))));

        var holdsImage = Plan(UsbTestData.Request(@"E:\Win11.iso"), new SizedFiles().Add(@"E:\Win11.iso", 1));
        Assert.Equal("Le disque 2 ne peut pas être effacé : contient l'image.", Assert.Single(holdsImage.Issues).Message);
    }

    [Fact]
    public void Workspace_inside_source_is_refused_before_listing_the_folder()
    {
        var request = UsbTestData.Request(@"C:\Depot\Media") with { WorkspaceRoot = @"C:\Depot\Temp\..\Media\NTLike" };
        var plan = Plan(request, UsbTestData.Media(1, root: request.Source));

        Assert.Equal(UsbIssues.SourceNotFound, Code(plan));
        Assert.Contains("espace de travail", Assert.Single(plan.Issues).Message);
    }

    [Theory]
    [InlineData(@"C:\NTLike")]
    [InlineData(@"C:\Temp\..\NTLike")]
    [InlineData(@"\\?\C:\NTLike")]
    public void Export_without_file_access_still_refuses_a_source_containing_the_workspace(string source)
    {
        var plan = Plan(UsbTestData.Request(source), NoPlanInputs.Instance);

        Assert.Equal(UsbIssues.SourceNotFound, Code(plan));
    }

    [Fact]
    public void Other_disks_are_only_a_warning() =>
        Assert.Equal(UsbIssues.NotRemovable, Code(Plan(UsbTestData.Request(disk: UsbTestData.Key() with { Bus = UsbDiskBus.Other })), IssueSeverity.Warning));

    [Theory]
    [InlineData("")]
    [InlineData("Media")]
    [InlineData(@"C:\Absent")]
    [InlineData(@"C:\Absent.iso")]
    public void Missing_source_is_refused(string source) => Assert.Equal(UsbIssues.SourceNotFound, Code(Plan(UsbTestData.Request(source))));

    [Fact]
    public void Folder_that_cannot_boot_is_a_warning() =>
        Assert.Equal(UsbIssues.NotBootable, Code(Plan(inputs: new SizedFiles().Add(@"C:\NTLike\Media\setup.exe", 1)), IssueSeverity.Warning));

    [Fact]
    public void Label_is_checked_and_completed()
    {
        Assert.Equal(UsbIssues.InvalidLabel, Code(Plan(UsbTestData.Request(label: "TROP LONGUE POUR FAT32"))));
        Assert.Contains("$NtlLabel = 'WINDOWS'\r\n", Script(Plan(UsbTestData.Request(label: " ")), "finish"));

        var accents = Script(Plan(UsbTestData.Request(label: "Été")), "finish");
        Assert.Contains("$NtlLabel = 'Été'\r\n$NtlAsciiLabel = 'Ete'\r\n", accents);
    }

    [Fact]
    public void Bootsect_of_the_kit_is_a_fallback()
    {
        var tools = new TestTools { WinPEAddonPath = @"C:\Kits\ADK\Windows Preinstallation Environment\" };
        var plan = UsbKeyPlanner.BuildPlan(UsbTestData.Request(), tools, UsbTestData.Media(1));

        Assert.Contains(@"'C:\Kits\ADK\Deployment Tools\amd64\BCDBoot\bootsect.exe'", Script(plan, "boot"));
    }
}
