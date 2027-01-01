using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Dism.Planning;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Media.Usb;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Installed;

/// <summary>Mise à jour refusée par un magasin de composants endommagé : réparé une fois, puis mise à jour refaite une fois.</summary>
public sealed class UpdateStoreRepairTests
{
    private const int Damaged = unchecked((int)0x80073712);
    private readonly FakeProcessRunner _runner = new();

    private static Preset Updates(FeatureOptions? features = null) => new()
    {
        Name = "Poste",
        Updates = new UpdateOptions
        {
            Packages =
            [
                new UpdatePackage { Path = @"D:\MAJ\windows11.0-kb5079999-x64.msu", Kind = UpdateKind.Cumulative },
                new UpdatePackage { Path = @"D:\MAJ\windows11.0-kb5071111-x64.msu", Kind = UpdateKind.Other },
            ],
        },
        Features = features ?? new FeatureOptions(),
    };

    private static BuildPlan Plan(Preset preset, bool updatesOnly = false, InstalledWindows? windows = null) =>
        new PlanBuilder(DefaultToolLocator.Instance, NoPlanInputs.Instance).Build(preset, new BuildRequest
        {
            WorkspaceRoot = TestContexts.Workspace,
            Timestamp = TestContexts.FixedTime,
            Installed = new InstalledRequest { Windows = windows ?? InstalledPlanTests.Pc, UpdatesOnly = updatesOnly },
        });

    private static PowerShellAction? Repair(BuildPlan plan) =>
        plan.Steps.SelectMany(s => s.Actions).Select(a => a.Guard).OfType<UpdatePackageGuard>().Where(g => !g.IsPreparation).Select(g => g.RepairFor(unchecked((uint)Damaged))).Distinct().Single() as PowerShellAction;

    [Fact]
    public void Repair_TakesTheSourceOfThePreset_ElseWindowsUpdate()
    {
        var online = Repair(Plan(Updates()))!;
        Assert.Equal("Répare le magasin de composants (Windows Update)", online.Description);
        Assert.Contains("$Repair, $Fix, $IfNeeded = 'store', $true, $false\r\n", online.Script, StringComparison.Ordinal);
        Assert.Contains("$NtlSource = $null\r\n$NtlLimit = $false", online.Script, StringComparison.Ordinal);
        Assert.Contains("$NtlDamaged = $true\r\n", online.Script, StringComparison.Ordinal);
        ScriptChecks.AssertPowerShell51(online.Script);

        // Seules les mises à jour : la source reste celle du preset.
        var source = Repair(Plan(Updates(new FeatureOptions { FeatureSource = @"D:\Win11.iso" }), updatesOnly: true))!;
        Assert.Equal(@"Répare le magasin de composants (D:\Win11.iso)", source.Description);
        Assert.Contains("$NtlSource = 'D:\\Win11.iso'\r\n$NtlLimit = $true", source.Script, StringComparison.Ordinal);

        // Un dossier de fonctionnalités n'est pas une image de Windows.
        Assert.Null(Repair(Plan(Updates(new FeatureOptions { FeatureSource = @"D:\sxs" }))));
        Assert.Contains("(Windows Update)", Repair(Plan(Updates(new FeatureOptions { FeatureSource = @"D:\sxs", LimitAccess = false })))!.Description, StringComparison.Ordinal);
    }

    /// <summary>La réparation part telle que l'exécution l'écrit : dans un bloc, sans argument.</summary>
    [UnixPowerShellTheory]
    [InlineData(0, "Healthy", 0)]
    [InlineData(0x0F, "Repairable", 7)]
    public void Repair_RunsAsTheBuildPlaysIt(int dismCode, string healthAfter, int expected)
    {
        using var ps = new PowerShellHarness();
        var dism = ps.CreateFile("#!/bin/sh\necho \"$*\" >> \"$NTL_FAKE_DIR/dism.txt\"\nexit $NTL_FAKE_EXIT\n", "Windows", "System32", "Dism.exe");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(dism, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        // PowerShell ne connaît pas de lecteur « C: » hors de Windows.
        const string Root = @"$NtlRoot = 'C:\'";
        var script = Repair(Plan(Updates()))!.Script;
        Assert.Contains(Root, script, StringComparison.Ordinal);

        var run = ps.RunScript(
            $$"""
            $env:SystemRoot = '{{ps.PathOf("Windows")}}'
            function Repair-WindowsImage { param([switch]$Online, [string]$Path, [switch]$ScanHealth, [switch]$CheckHealth) [pscustomobject]@{ ImageHealthState = '{{healthAfter}}' } }
            {{ScriptWarnings.Wrap(script.Replace(Root, $"$NtlRoot = '{ps.Root}'", StringComparison.Ordinal))}}
            """,
            dismCode);

        Assert.True(run.ExitCode == expected, $"{run.ExitCode}\n{run.Output}\n{run.Error}");
        Assert.Equal("/English /Online /Cleanup-Image /RestoreHealth /NoRestart", File.ReadAllText(ps.PathOf("dism.txt")).Trim());
        Assert.Contains(expected == 0 ? "Magasin de composants réparé" : "Magasin non réparé (code 0x0000000F)", run.Output, StringComparison.Ordinal);
        Assert.Contains("##ntlike report ", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Repair_IsOnlyForADamagedStore_AndNotForAnImage()
    {
        var guard = Plan(Updates()).Steps.SelectMany(s => s.Actions).Select(a => a.Guard).OfType<UpdatePackageGuard>().First(g => !g.IsPreparation);
        Assert.NotNull(guard.RepairFor(0x8007371B));
        Assert.NotNull(guard.RepairFor(14098));
        Assert.Null(guard.RepairFor(0x800F081F));
        Assert.Null(guard.RepairFor(0x800F0831));

        var image = new PlanBuilder(DefaultToolLocator.Instance, NoPlanInputs.Instance).Build(Updates(), TestContexts.IsoRequest(1));
        Assert.All(image.Steps.SelectMany(s => s.Actions).Select(a => a.Guard).OfType<UpdatePackageGuard>(), g => Assert.Null(g.RepairFor(14098)));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(7, false)]
    public async Task Update_IsAddedAgainOnce_AfterTheRepair(int repairCode, bool success)
    {
        var source = Plan(Updates());
        var steps = source.Steps.Where(s => s.Actions.Any(a => a.Guard is UpdatePackageGuard { IsPreparation: false })).ToList();
        _runner.On("kb5079999", FakeProcessRunner.Exit(Damaged, "Error: 14098"), FakeProcessRunner.Ok());
        _runner.On("kb5071111", FakeProcessRunner.Exit(Damaged, "Error: 14098"));
        _runner.On(r => r.Arguments.Contains(".ps1", StringComparison.Ordinal), FakeProcessRunner.Exit(repairCode));

        var result = await new PlanExecutor(_runner, new InMemoryFileSystem(), new FakeDismService()).ExecuteAsync(
            TestPlans.Plan([.. steps.Select(s => new PlanStep { Id = s.Id, Title = s.Title, Actions = [.. s.Actions.Where(a => a.Guard is UpdatePackageGuard { IsPreparation: false })], OnFailure = FailurePolicy.Continue })]),
            new ExecutionOptions());

        // Une seule réparation par plan : la seconde mise à jour échoue directement.
        Assert.Single(_runner.CommandLines, c => c.Contains(".ps1", StringComparison.Ordinal));
        Assert.Equal(success ? 2 : 1, _runner.CommandLines.Count(c => c.Contains("kb5079999", StringComparison.Ordinal)));
        Assert.Single(_runner.CommandLines, c => c.Contains("kb5071111", StringComparison.Ordinal));
        var report = result.Steps.SelectMany(s => s.Report).Where(e => e.Name.Contains("KB5079999", StringComparison.Ordinal)).ToList();
        Assert.Equal(success ? Ntlike.Core.Reports.ReportStatus.Added : Ntlike.Core.Reports.ReportStatus.Refused, Assert.Single(report).Status);
        Assert.Contains(result.Steps.SelectMany(s => s.Warnings), w => w.StartsWith("Répare le magasin de composants (Windows Update), puis nouvel essai : ", StringComparison.Ordinal));
        Assert.False(result.Steps[^1].Outcome is StepOutcome.Succeeded);
    }
}
