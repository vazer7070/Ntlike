using Ntlike.Core.Execution;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Dism.Planning;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Media.Usb;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Updates;

namespace Ntlike.Core.Tests.Installed;

/// <summary>WinRE de l'ordinateur démarré : ce que le plan lui donne, puis le vrai script devant un faux reagentc.</summary>
public sealed class InstalledRecoveryTests : IDisposable
{
    private const string SafeOs = @"D:\MAJ\windows11.0-kb5069342-x64.cab";

    private readonly PowerShellHarness _ps = new();

    public void Dispose() => _ps.Dispose();

    private static Preset Preset(bool drivers = true)
    {
        var preset = new Preset { Name = "Poste", BootImage = new BootImageOptions { ServiceWinRE = true } };
        preset.Updates.Packages =
        [
            new UpdatePackage { Path = SafeOs, Kind = UpdateKind.SafeOS, Targets = ImageTargets.WinRE },
            new UpdatePackage { Path = @"D:\MAJ\windows11.0-kb5079999-x64.msu", Kind = UpdateKind.Cumulative, Targets = ImageTargets.Install | ImageTargets.WinRE },
        ];
        if (drivers)
        {
            preset.Drivers.Sources = [new DriverSource { Path = @"D:\Stockage", Targets = ImageTargets.WinRE }];
        }

        return preset;
    }

    private static BuildPlan Updates(Preset preset, InstalledWindows windows) => new PlanBuilder(DefaultToolLocator.Instance, NoPlanInputs.Instance).Build(preset, new BuildRequest
    {
        WorkspaceRoot = TestContexts.Workspace,
        Timestamp = TestContexts.FixedTime,
        Installed = new InstalledRequest { Windows = windows, UpdatesOnly = true },
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plan_PutsSafeOsAndDriversIntoTheWinREOfTheComputer(bool updatesOnly)
    {
        var plan = updatesOnly ? Updates(Preset(), InstalledPlanTests.Pc) : InstalledPlanTests.Build(Preset());

        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        Assert.DoesNotContain(plan.Issues, i => i.Code == InstalledIssueCodes.Ignored);
        var step = Assert.Single(plan.Steps, s => s.Title == "Environnement de récupération (WinRE)");
        Assert.Equal(FailurePolicy.Continue, step.OnFailure);
        var mount = new WorkspaceLayout(TestContexts.Workspace).MountDirectoryFor(ImageTargetKind.WinRE);
        var text = string.Join('\n', step.Actions.Select(a => a switch
        {
            PowerShellAction script => script.Script,
            RunProcessAction run => run.Arguments,
            _ => string.Empty,
        }));
        int At(string part)
        {
            var at = text.IndexOf(part, StringComparison.Ordinal);
            Assert.True(at >= 0, part);
            return at;
        }

        Assert.True(At("$NtlStage = 'open'") < At("kb5069342"));
        Assert.True(At("kb5069342") < At(@"/Add-Driver /Driver:""D:\Stockage"""));
        Assert.True(At(@"/Add-Driver /Driver:""D:\Stockage""") < At("$NtlStage = 'close'"));
        var close = Assert.IsType<PowerShellAction>(step.Actions[^1]);
        Assert.Contains($"$NtlCleanup = '/Image:\"{mount}\" /Cleanup-Image /StartComponentCleanup /ResetBase", close.Script, StringComparison.Ordinal);
        Assert.Equal(ProcessOutputKind.Dism, close.OutputKind);
        ScriptChecks.AssertPowerShell40(close.Script);

        // Seul le script sait si WinRE a changé.
        Assert.DoesNotContain(step.Report, e => e.Name.Contains("WinRE", StringComparison.Ordinal));
        Assert.Contains($"/Image:\"{mount}\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("/Online", text, StringComparison.Ordinal);

        // La mise à jour cumulative va à Windows, pas à WinRE ; l'étape finit par abandonner ce qui serait resté monté.
        Assert.DoesNotContain("kb5079999", text, StringComparison.Ordinal);
        Assert.Contains("$NtlStage = 'leave'", Assert.IsType<PowerShellAction>(Assert.Single(step.Finally)).Script, StringComparison.Ordinal);
    }

    [Fact]
    public void Plan_SaysWhenNothingGoesIntoWinRE()
    {
        var preset = new Preset { Name = "Poste", BootImage = new BootImageOptions { ServiceWinRE = true } };
        var plan = InstalledPlanTests.Build(preset);

        Assert.DoesNotContain(plan.Steps, s => s.Title.Contains("WinRE", StringComparison.Ordinal));
        Assert.Single(plan.Issues, i => i.Code == InstalledIssueCodes.NothingForRecovery);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plan_LeavesTheWinREOfAStoppedWindows(bool updatesOnly)
    {
        var stopped = InstalledPlanTests.Pc with { Root = @"E:\", Online = false };
        var plan = updatesOnly ? Updates(Preset(), stopped) : InstalledPlanTests.Build(Preset(), stopped);

        Assert.DoesNotContain(plan.Steps, s => s.Title.Contains("WinRE", StringComparison.Ordinal));
        Assert.Contains("WinRE", Assert.Single(plan.Issues, i => i.Code == InstalledIssueCodes.OnlineOnly).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Plan_WithoutTheOption_LeavesWinRE()
    {
        var preset = Preset();
        preset.BootImage.ServiceWinRE = false;

        Assert.DoesNotContain(InstalledPlanTests.Build(preset).Steps, s => s.Title.Contains("WinRE", StringComparison.Ordinal));
    }

    [UnixPowerShellFact]
    public void Script_MountsOnlyWhenThePartitionHasRoom()
    {
        var mounted = Run("open", free: 300);
        Assert.Equal(0, mounted.Code);
        Assert.Equal(["/info", "/mountre /path " + Mount], mounted.Calls);
        Assert.Contains("300 Mo libres sur 1024 Mo", mounted.Output, StringComparison.Ordinal);

        Reset();
        var small = Run("open", free: 249);
        Assert.Equal(1, small.Code);
        Assert.Equal("/info", Assert.Single(small.Calls));
        Assert.Contains("Partition de récupération : 249 Mo libres, 250 Mo nécessaires", small.Error, StringComparison.Ordinal);

        // Illisible : Windows décide, et l'avertissement le dit.
        var unknown = Run("open", free: null);
        Assert.Equal(0, unknown.Code);
        Assert.Contains("Place libre de la partition de récupération illisible (disque 0, partition 4)", unknown.Output, StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public void Script_StopsWhenWinREIsDisabledOrRefused()
    {
        var disabled = Run("open", info: "Windows RE status:         Disabled\nWindows RE location:\n");
        Assert.Equal(1, disabled.Code);
        Assert.Contains("WinRE désactivé sur cet ordinateur", disabled.Error, StringComparison.Ordinal);

        var refused = Run("open", failing: "/mountre");
        Assert.Equal(1, refused.Code);
        Assert.Contains("Montage de WinRE refusé (code 2)", refused.Error, StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public void Script_LeavesTheOldWinREWhenAnythingFails()
    {
        Run("open");
        Add("servicing/Packages/a.mum");
        var refused = Run("close", failing: "/commit");
        Assert.Equal(1, refused.Code);
        Assert.Contains("Enregistrement de WinRE refusé (code 2)", refused.Error, StringComparison.Ordinal);

        var left = Run("leave");
        Assert.Equal(["/unmountre /path " + Mount + " /discard"], left.Calls);
        Assert.False(Directory.Exists(Mount));

        // Rien n'est resté monté : rien à abandonner.
        Assert.Empty(Run("leave").Calls);
    }

    [UnixPowerShellFact]
    public void Script_DiscardsWhatAnInterruptedRunLeftMounted()
    {
        Run("open");
        Assert.Equal(["/info", "/unmountre /path " + Mount + " /discard", "/mountre /path " + Mount], Run("open").Calls);
    }

    /// <summary>Rien d'ajouté (mise à jour déjà là, pilote déjà connu) : WinRE n'est ni nettoyé, ni réécrit, ni annoncé comme changé.</summary>
    [UnixPowerShellFact]
    public void Script_LeavesAWinREThatHadEverything()
    {
        Run("open");
        var same = Run("close", encrypted: true);

        Assert.Equal(0, same.Code);
        Assert.Equal(["/unmountre /path " + Mount + " /discard"], same.Calls);
        Assert.False(File.Exists(_ps.PathOf("calls.txt")));
        Assert.Contains("Rien de nouveau pour WinRE", same.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(ReportEntry.LinePrefix, same.Output, StringComparison.Ordinal);

        Run("leave");
        Assert.False(File.Exists(Mount + ".txt"));
    }

    [UnixPowerShellTheory]
    [InlineData("servicing/Packages/Package_for_SafeOSDU~31bf3856ad364e35~amd64~~26100.7000.1.0.mum", 0)]
    [InlineData("System32/DriverStore/FileRepository/stockage.inf_amd64_1234/stockage.sys", 0)]
    [InlineData("servicing/Packages/Package_for_SafeOSDU~31bf3856ad364e35~amd64~~26100.7000.1.0.mum", 5)]
    public void Script_CleansAndSavesAWinREThatChanged(string added, int cleanup)
    {
        Run("open");
        Add(added);
        var changed = Run("close", cleanup: cleanup);

        Assert.True(changed.Code == 0, changed.Output + changed.Error);
        Assert.Equal(["/unmountre /path " + Mount + " /commit"], changed.Calls);
        Assert.Contains($"/Image:{Mount}\n/Cleanup-Image\n/StartComponentCleanup\n/ResetBase\n", File.ReadAllText(_ps.PathOf("calls.txt")), StringComparison.Ordinal);
        Assert.Single(changed.Output.Split('\n'), l => l.StartsWith(ReportEntry.LinePrefix, StringComparison.Ordinal) && l.Contains("WinRE de l'ordinateur", StringComparison.Ordinal));
        Assert.Equal(cleanup != 0, changed.Output.Contains(PowerShellAction.WarningPrefix + "Magasin de composants de WinRE non nettoyé", StringComparison.Ordinal));
    }

    [UnixPowerShellFact]
    public void Script_ReenablesWinREOnlyOnAnEncryptedDisk()
    {
        Run("open");
        Add("servicing/Packages/a.mum");
        Assert.Equal(["/unmountre /path " + Mount + " /commit"], Run("close").Calls);

        Run("open");
        Add("servicing/Packages/a.mum");
        Assert.Equal(["/unmountre /path " + Mount + " /commit", "/disable", "/enable"], Run("close", encrypted: true).Calls);

        Run("open");
        Add("servicing/Packages/a.mum");
        var off = Run("close", encrypted: true, failing: "/enable");
        Assert.Equal(1, off.Code);
        Assert.Equal(["/unmountre /path " + Mount + " /commit", "/disable", "/enable", "/enable"], off.Calls);
        Assert.Contains("WinRE reste désactivé (code 2) : reagentc /enable", off.Error, StringComparison.Ordinal);
    }

    private string Mount => _ps.PathOf("montage");

    private void Reset() => Directory.Delete(Mount, recursive: true);

    private void Add(string file)
    {
        var path = Path.Combine([Mount, "Windows", .. file.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Empty);
    }

    private (int Code, string Output, string Error, string[] Calls) Run(string stage, int? free = 300, bool encrypted = false, string failing = "", int cleanup = 0, string info = "Emplacement :  \\\\?\\GLOBALROOT\\device\\harddisk0\\partition4\\Recovery\\WindowsRE\n")
    {
        var calls = _ps.PathOf("reagentc.txt");
        File.Delete(calls);
        _ps.CreateFile(info, "info.txt");
        var program = _ps.CreateFile(
            """
            #!/bin/sh
            echo "$*" >> "$NTL_FAKE_DIR/reagentc.txt"
            case " $* " in *" $NTL_FAILING "*) exit 2 ;; esac
            case "$1" in
                /info) cat "$NTL_FAKE_DIR/info.txt" ;;
                /mountre) mkdir -p "$3/Windows/servicing/Packages" && : > "$3/Windows/servicing/Packages/base.mum" ;;
                /unmountre) rm -rf "$3/Windows" ;;
            esac
            """.Replace("\r\n", "\n", StringComparison.Ordinal),
            "Windows",
            "System32",
            "ReAgentc.exe");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        Directory.CreateDirectory(Mount);
        var action = stage == "close"
            ? InstalledRecovery.Close(new TestSupport.TestTools { DismPath = _ps.FakeDism }, new WorkspaceLayout(_ps.PathOf("espace")), Mount)
            : InstalledRecovery.Script(stage, Mount, "essai");
        var run = _ps.RunScript($$"""
            $env:SystemRoot = '{{_ps.PathOf("Windows")}}'
            $env:SystemDrive = 'C:'
            $env:NTL_FAILING = '{{failing}}'
            function Get-Partition { param($DiskNumber, $PartitionNumber) [pscustomobject]@{ AccessPaths = @("\\?\Volume{$DiskNumber-$PartitionNumber}\") } }
            function Get-CimInstance { param($ClassName, $Namespace, $Filter)
                if ($ClassName -eq 'Win32_Volume') { [pscustomobject]@{ DeviceID = '\\?\Volume{0-3}\'; FreeSpace = 1; Capacity = 1 }; [pscustomobject]@{ DeviceID = '\\?\Volume{0-4}\'; FreeSpace = {{(free is { } mb ? mb + "MB" : "$null")}}; Capacity = 1024MB } }
                else { [pscustomobject]@{ ProtectionStatus = {{(encrypted ? 1 : 0)}}; ConversionStatus = $null } } }
            {{ScriptWarnings.Wrap(action.Script)}}
            """, cleanup);
        return (run.ExitCode, run.Output, run.Error, File.Exists(calls) ? File.ReadAllLines(calls) : []);
    }
}
