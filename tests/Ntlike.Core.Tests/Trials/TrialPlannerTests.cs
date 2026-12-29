using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Trials;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Trials;

/// <summary>Ce qu'un essai prévoit, et ce qu'il dit avant de commencer.</summary>
public sealed class TrialPlannerTests
{
    private const string Iso = @"D:\Images\poste.iso";

    private static readonly WorkspaceLayout Layout = new(@"D:\NTLike");

    [Fact]
    public void OwnImage_NeedsNothingMore()
    {
        var plan = Plan(TrialRunnerTests.Preset(), build: "20261229-100000-ABCDEF");
        Assert.Empty(plan.Issues);
        Assert.Equal(TrialAnswer.None, plan.Answer);
        var machine = Assert.Single(plan.Scenarios).Machine;
        Assert.Equal($@"D:\NTLike\Essais\{plan.Id}\1\systeme.vhdx", machine.SystemDisk);
        Assert.Equal($"NTLike-Essai-{plan.Id}-1", machine.Name);
        Assert.Equal((4096, 2, 80, TrialSecureBoot.Windows, true, string.Empty), (plan.Hardware.MemoryMb, plan.Hardware.Processors, plan.Hardware.DiskSizeGb, plan.Hardware.SecureBoot, plan.Hardware.Tpm, plan.Hardware.Switch));
        Assert.True(plan.Isolated);
    }

    [Theory]
    [InlineData(@"D:\a.iso", TrialMediaKind.Iso)]
    [InlineData(@"D:\a.ESD", TrialMediaKind.Wim)]
    [InlineData(@"D:\a.qcow2", TrialMediaKind.Disk)]
    [InlineData("", TrialMediaKind.Network)]
    [InlineData(@"D:\a.txt", null)]
    public void Kind_ComesFromTheExtension(string image, TrialMediaKind? kind) => Assert.Equal(kind, TrialPlanner.KindOf(image));

    [Fact]
    public void ErrorsAreOnlyWhatCannotStart()
    {
        Assert.Contains(Plan(new Preset(), image: @"D:\note.txt").Issues, i => i is { Code: TrialIssues.Image, Severity: IssueSeverity.Error });
        Assert.Contains(TrialPlanner.Create(Request(new Preset(), Iso), new InMemoryPlanInputs()).Issues, i => i.Code == TrialIssues.Image && i.Message.Contains("introuvable", StringComparison.Ordinal));
        Assert.Contains(Plan(new Preset(), image: string.Empty).Issues, i => i is { Code: TrialIssues.Network, Severity: IssueSeverity.Error });
        Assert.Contains(TrialPlanner.Create(Request(new Preset(), Iso) with { Engine = TrialEngine.Qemu }, Inputs()).Issues, i => i is { Code: TrialIssues.Engine, Severity: IssueSeverity.Error });
    }

    [Fact]
    public void RisksAreSaid_AndNeverStopTheTrial()
    {
        var preset = TrialRunnerTests.Preset();
        preset.Trial = new TrialOptions { MemoryMb = 1024, DiskSizeGb = 20, Tpm = false, Scenarios = [TrialScenario.Maintenance, TrialScenario.Normal] };
        preset.Domain = new DomainJoinOptions { Mode = DomainJoinMode.Unattend, Domain = "exemple.lan", Username = "join", Password = SecretValue.FromPlain("x") };
        preset.PostSetup.Software.Add(new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Winget });
        preset.Unattend.TargetDisk = new TargetDiskOptions { Choice = TargetDiskChoice.NvmeThenSsd };
        var plan = Plan(preset);
        Assert.False(plan.HasErrors);
        Assert.Equal(
            [TrialIssues.Hardware, TrialIssues.Hardware, TrialIssues.Requirements, TrialIssues.Isolated, TrialIssues.Disk, TrialIssues.Maintenance],
            plan.Issues.Select(i => i.Code));
        Assert.All(plan.Issues, i => Assert.True(i.Message.Length <= 120, i.Message));
        Assert.Equal(TrialScenario.Normal, Assert.Single(plan.Scenarios).Scenario);

        preset.Trial.Scenarios = [TrialScenario.Maintenance];
        Assert.Contains(Plan(preset).Issues, i => i is { Code: TrialIssues.Scenario, Severity: IssueSeverity.Error });
    }

    [Theory]
    [InlineData(TargetDiskChoice.Smallest, 0, 120, true)]
    [InlineData(TargetDiskChoice.Largest, 0, 40, true)]
    [InlineData(TargetDiskChoice.Number, 1, 120, true)]
    [InlineData(TargetDiskChoice.Number, 0, 120, false)]
    public void SecondDisk_IsPlacedSoThatTheRuleMustChoose(TargetDiskChoice choice, int number, int size, bool first)
    {
        var preset = TrialRunnerTests.Preset(TrialScenario.TwoDisks);
        (preset.Unattend.TargetDisk.Choice, preset.Unattend.DiskId) = (choice, number);
        Assert.Equal(new TrialDataDisk(size, first), Assert.Single(Plan(preset).Scenarios).Machine.DataDisk);
    }

    [Fact]
    public void Scenarios_ThatMakeNoSense_AreLeftOut()
    {
        var preset = TrialRunnerTests.Preset(TrialScenario.TwoDisks, TrialScenario.Reinstall, TrialScenario.PowerCut);
        var plan = Plan(preset, image: @"D:\Images\poste.vhdx");
        Assert.Equal(TrialScenario.PowerCut, Assert.Single(plan.Scenarios).Scenario);
        Assert.Equal(2, plan.Issues.Count(i => i.Code == TrialIssues.Scenario));

        preset.Unattend.TargetDisk.Choice = TargetDiskChoice.Only;
        Assert.Contains(Plan(preset).Issues, i => i.Code == TrialIssues.Disk);

        var linux = new Preset { System = PresetSystem.Linux, Trial = new TrialOptions { Scenarios = [TrialScenario.Normal, TrialScenario.Reinstall] } };
        plan = Plan(linux);
        Assert.Equal(TrialSecureBoot.MicrosoftUefiCa, plan.Hardware.SecureBoot);
        Assert.Equal([TrialIssues.Unanswered, TrialIssues.Scenario], plan.Issues.Select(i => i.Code));
    }

    [Fact]
    public void QemuHasNoTpm_AndMaintenanceNeedsItsFiles()
    {
        var linux = new Preset { System = PresetSystem.Linux };
        Assert.False(TrialPlanner.Create(Request(linux, Iso) with { Engine = TrialEngine.Qemu }, Inputs()).Hardware.Tpm);

        // Un fichier absent retire le scénario ; à côté du preset, son chemin est relatif.
        var preset = TrialRunnerTests.Preset(TrialScenario.Normal, TrialScenario.Maintenance);
        preset.Trial.Update = @"maj\kb.msu";
        var request = Request(preset, Iso) with { PresetDirectory = @"D:\Presets" };
        var plan = TrialPlanner.Create(request, Inputs());
        Assert.Contains(plan.Issues, i => i.Code == TrialIssues.Maintenance && i.Message.Contains("introuvable", StringComparison.Ordinal));
        Assert.Equal(TrialScenario.Normal, Assert.Single(plan.Scenarios).Scenario);
        plan = TrialPlanner.Create(request, Inputs().AddFile(@"D:\Presets\maj\kb.msu", 1));
        Assert.Equal(2, plan.Scenarios.Count);
    }

    [Fact]
    public void Secrets_AreReadOnlyWhenTheTrialStarts_AndNeverShown()
    {
        var preset = TrialRunnerTests.Preset();
        preset.Unattend.WriteToMedia = false;
        var plan = Plan(preset);
        Assert.Equal(TrialAnswer.Preset, plan.Answer);
        var secrets = plan.Resolve(SecretResolver.Basic);
        Assert.Equal("admin", Assert.Single(secrets.Accounts).ToString());
        Assert.Contains("Secret-9876", secrets.Searched.Values);
        Assert.Contains("<Name>admin</Name>", secrets.Answer, StringComparison.Ordinal);
        Assert.Equal("(secrets)", secrets.ToString());

        // Un compte donné sert aussi au fichier de réponses minimal, et une machine gardée le demande.
        var foreign = new Preset { Trial = new TrialOptions { KeepMachine = true } };
        Assert.Contains(Plan(foreign).Issues, i => i.Code == TrialIssues.NoAccount);
        plan = TrialPlanner.Create(Request(foreign, Iso) with { User = "moi", Password = SecretValue.FromPlain("Choisi-123") }, Inputs());
        Assert.DoesNotContain(plan.Issues, i => i.Code == TrialIssues.NoAccount);
        secrets = plan.Resolve(SecretResolver.Basic);
        Assert.Equal(("moi", "Choisi-123"), (Assert.Single(secrets.Accounts).User, secrets.Accounts[0].Password));
        Assert.Contains("<Name>moi</Name>", secrets.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public void ImageWithoutPowerShellDirect_IsSaid()
    {
        var preset = TrialRunnerTests.Preset();
        preset.Services.Changes.Add(new ServiceChange { Name = "vmicvmsession", StartMode = ServiceStartMode.Disabled });
        Assert.Contains("vmicvmsession", Assert.Single(Plan(preset).Issues, i => i.Code == TrialIssues.NoAccount).Message, StringComparison.Ordinal);
        preset.Services = new ServiceOptions { Remove = ["vmic*"] };
        Assert.Contains(Plan(preset).Issues, i => i.Code == TrialIssues.NoAccount);
        preset.Services.Remove = ["vmic*", "!vmicvmsession"];
        Assert.DoesNotContain(Plan(preset).Issues, i => i.Code == TrialIssues.NoAccount);
    }

    [Fact]
    public void KeysAreSent_UnlessTheIsoStartsWithoutOne()
    {
        // L'ISO d'une construction attend une touche, sauf avec output.isoNoPrompt ; un fichier de réponses n'y change rien.
        Assert.True(Plan(TrialRunnerTests.Preset(), build: "20261229-100000-ABCDEF").Scenarios[0].Machine.AsksForKey);
        Assert.True(Plan(new Preset()).Scenarios[0].Machine.AsksForKey);
        var plan = TrialPlanner.Create(Request(new Preset(), Iso), Inputs().AddImage(Iso, "autounattend.xml"));
        Assert.Equal((TrialAnswer.None, true), (plan.Answer, plan.Scenarios[0].Machine.AsksForKey));
        Assert.False(TrialPlanner.Create(Request(new Preset(), Iso), Inputs().SetPrompt(Iso, false)).Scenarios[0].Machine.AsksForKey);
    }

    [Theory]
    [InlineData("efisys.bin", true)]
    [InlineData("efisys_noprompt.bin", false)]
    [InlineData("efisys_noprompt_EX.bin", false)]
    [InlineData("autre.img", null)]
    [InlineData(null, null)]
    public void Prompt_IsReadInTheIso(string? boot, bool? waits)
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-iso-");
        try
        {
            const string Folder = "efi/microsoft/boot/";
            var iso = new TestIso("ESSAI") { UefiBoot = boot is null ? null : Folder + boot }.File("sources/install.wim", "image");
            foreach (var name in new[] { "efisys.bin", "efisys_noprompt.bin", "efisys_noprompt_EX.bin", "autre.img" })
            {
                iso.File(Folder + name, new string(name[^5], 3000) + name);
            }

            Assert.Equal(waits, PhysicalPlanInputs.Instance.WaitsForKey(iso.Save(Path.Combine(folder.FullName, "essai.iso"))));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static TrialPlan Plan(Preset preset, string image = Iso, string build = "") => TrialPlanner.Create(Request(preset, image) with { BuildId = build }, Inputs());

    private static TrialRequest Request(Preset preset, string image) => new() { Image = image, Preset = preset, Layout = Layout, Date = new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero) };

    private static InMemoryPlanInputs Inputs() => new InMemoryPlanInputs().AddFile(Iso, 5L << 30).AddFile(@"D:\Images\poste.vhdx", 5L << 30).AddFile(@"D:\note.txt", 1);
}
