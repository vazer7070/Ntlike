using System.Text.RegularExpressions;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Deployment;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Media;

/// <summary>Disque virtuel amorçable : plan, script et, sur un Windows de CI, vrai partitionnement.</summary>
public sealed class VirtualDiskPlannerTests
{
    private static List<PlanStep> Plan(Action<Preset> configure, out PlanContext context)
    {
        var preset = Deploy.Preset(p => p.Output.VirtualDisk.Enabled = true);
        configure(preset);
        context = Deploy.Global(preset);
        return VirtualDiskPlanner.Create(context).ToList();
    }

    private static string Script(List<PlanStep> steps) => steps.ActionsOf<PowerShellAction>().Single(a => a.OutputKind == ProcessOutputKind.Dism).Script;

    [Fact]
    public void Nothing_without_the_option() => Assert.Empty(VirtualDiskPlanner.Create(Deploy.Global(Deploy.Preset())));

    [Fact]
    public void Disk_is_built_from_the_final_image()
    {
        var steps = Plan(_ => { }, out var context);

        PlanAssert.WellFormed(steps, context.Issues);
        Assert.Empty(context.Issues);
        var script = Script(steps);
        Deploy.AssertCrlf(script);
        Assert.Equal(@"'C:\NTLike\Output\Poste NTLike.vhdx'", MediaTestData.Variable(script, "NtlDiskPath"));
        Assert.Equal(@"'C:\NTLike\Output\Poste NTLike.ntlike.vhdx'", MediaTestData.Variable(script, "NtlWorkPath"));
        Assert.Equal("65536", MediaTestData.Variable(script, "NtlSizeMb"));
        Assert.Equal(@"'C:\NTLike\Media\sources\install.wim'", MediaTestData.Variable(script, "NtlImage"));
        Assert.Equal("$null", MediaTestData.Variable(script, "NtlSwmPattern"));
        Assert.Equal("1024", MediaTestData.Variable(script, "NtlRecoveryMb"));
        Assert.Contains("Dismount-DiskImage", Assert.IsType<PowerShellAction>(Assert.Single(steps).Finally[0]).Script);
        Deploy.AssertPowerShell51(("création", script), ("nettoyage", ((PowerShellAction)steps[0].Finally[0]).Script));
    }

    [Theory]
    [InlineData(@"D:\VM\poste.vhdx", @"D:\VM\poste.vhdx")]
    [InlineData(@"D:\VM\poste", @"D:\VM\poste.vhdx")]
    [InlineData(@"D:\VM\poste.vhd", @"D:\VM\poste.vhd")]
    [InlineData(@"D:\VM\", @"D:\VM\Poste NTLike.vhdx")]
    [InlineData(@"disques\a.vhdx", @"C:\NTLike\Output\disques\a.vhdx")]
    [InlineData(@"{output}\a.vhdx", @"C:\NTLike\Output\a.vhdx")]
    public void Path_is_completed(string value, string expected) =>
        Assert.Equal(($"'{expected}'", expected), (MediaTestData.Variable(Script(Plan(p => p.Output.VirtualDisk.Path = value, out var context)), "NtlDiskPath"), VirtualDiskPlanner.ResolveDiskPath(context)));

    [Theory]
    [InlineData(@"D:\VM\po?ste.vhdx")]
    [InlineData(@"D:\VM\con.vhdx")]
    [InlineData(@"{mount}\a.vhdx")]
    public void Impossible_path_is_an_error(string value)
    {
        Assert.Empty(Plan(p => p.Output.VirtualDisk.Path = value, out var context));
        Assert.Equal(["NTL-VHD-002"], context.Codes(IssueSeverity.Error));
        Assert.Null(VirtualDiskPlanner.ResolveDiskPath(context));
    }

    [Fact]
    public void Options_reach_the_script()
    {
        var script = Script(Plan(
            p =>
            {
                p.Output.VirtualDisk.FixedSize = true;
                p.Output.VirtualDisk.RecoveryPartition = false;
                p.Output.VirtualDisk.SizeGb = 127;
                p.Output.SplitImage = true;
            },
            out _));
        Assert.Equal("$true", MediaTestData.Variable(script, "NtlFixed"));
        Assert.Equal("0", MediaTestData.Variable(script, "NtlRecoveryMb"));
        Assert.Equal("130048", MediaTestData.Variable(script, "NtlSizeMb"));
        Assert.Equal(@"'C:\NTLike\Media\sources\install*.swm'", MediaTestData.Variable(script, "NtlSwmPattern"));
    }

    [Fact]
    public void Answer_file_goes_to_panther_and_its_copy_is_removed()
    {
        var steps = Plan(p => p.Unattend.Enabled = true, out _);
        var answer = Assert.Single(steps.ActionsOf<WriteTextFileAction>());
        Assert.Contains("<unattend", answer.Content);
        Assert.Equal($"'{answer.Path}'", MediaTestData.Variable(Script(steps), "NtlAnswerFile"));
        Assert.Equal(answer.Path, Assert.Single(steps[0].Finally.OfType<DeletePathAction>()).Path);

        Assert.Empty(Plan(p => { p.Unattend.Enabled = true; p.Unattend.EmbedInImage = true; }, out _).ActionsOf<WriteTextFileAction>());
    }

    [Fact]
    public void Real_disk_is_partitioned_on_windows_ci()
    {
        if (!OperatingSystem.IsWindows() || !Environment.IsPrivilegedProcess || Environment.GetEnvironmentVariable("CI") != "true")
        {
            return;
        }

        var directory = Directory.CreateTempSubdirectory("ntlike-vhd-é-");
        try
        {
            var path = Path.Combine(directory.FullName, "essai.vhdx");
            var steps = Plan(p => { p.Output.VirtualDisk.Path = path; p.Output.VirtualDisk.SizeGb = 8; }, out _);
            var script = Script(steps);

            // Sans image : le script s'arrête après le partitionnement et montre les partitions.
            var cut = script.IndexOf("$NtlArguments = ", StringComparison.Ordinal);
            var result = PwshRunner.Run(
                script[..cut] + "Get-Partition -DiskNumber $NtlNumber | ForEach-Object { 'PART ' + $_.GptType + ' ' + $_.Size }\r\n(Get-Volume -DriveLetter $NtlLetters[1]).FileSystemType\r\n",
                executable: "powershell.exe");
            var cleaned = PwshRunner.Run(((PowerShellAction)steps[0].Finally[0]).Script, executable: "powershell.exe");

            Assert.True(result.Succeeded, result.Output);
            Assert.Equal(
                ["c12a7328-f81f-11d2-ba4b-00a0c93ec93b", "e3c9e316-0b5c-4db8-817d-f92df00215ae", "ebd0a0a2-b9e5-4433-87c0-68b6b72699c7", "de94bba4-06d1-4d40-a16a-bfd50179d6ac"],
                Regex.Matches(result.Output, @"PART \{(.+?)\}").Select(m => m.Groups[1].Value));
            Assert.Contains("NTFS", result.Output);
            Assert.True(cleaned.Succeeded, cleaned.Output);
            Assert.Empty(directory.EnumerateFiles());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
