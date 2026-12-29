using System.Text;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Execution;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Dism.Planning;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Installed;

/// <summary>Le vrai script de mise à niveau, avec un Setup et un registre simulés.</summary>
public sealed class InstalledUpgradeTests : IDisposable
{
    private static readonly InstalledWindows Windows = new() { Root = @"C:\", Online = true, Computer = "PC-12", Build = 26100, Revision = 4000, EditionId = "Professional" };

    private readonly PowerShellHarness _ps = new();

    private string Media => _ps.PathOf("support");

    public InstalledUpgradeTests()
    {
        _ps.CreateFile("x", "support", "setup.exe");
        _ps.CreateFile("x", "support", "sources", "install.wim");
        Directory.CreateDirectory(_ps.PathOf("Windows"));
    }

    public void Dispose() => _ps.Dispose();

    [UnixPowerShellFact]
    public void Check_FindsWhatSetupWouldRefuse()
    {
        var (code, entries, _, _) = Run("Check");
        Assert.True(code == 0, string.Join('\n', entries.Select(e => e.Name)));
        Assert.Empty(entries);

        (code, entries, _, _) = Run("Check", "$Global:Edition = 'Education'; $Global:Language = 'en-US (Default)'; $Global:Version = '10.0.22631.1'; $Global:Architecture = 12");
        Assert.Equal(10, code);
        Assert.Equal(["Support arm64, Windows x64", "Édition Professional absente du support", "Support en-US, Windows fr-FR", "Support plus ancien que Windows (22631 avant 26100)"], entries.Select(e => e.Name));
        Assert.All(entries, e => Assert.Equal(ReportStatus.Refused, e.Status));

        (code, entries, _, _) = Run("Check", "$Global:Version = '10.0.26100.1742'");
        Assert.Equal((0, "Mises à jour du support plus anciennes que celles de Windows"), (code, Assert.Single(entries).Name));
        Assert.Equal(7, Run("Check", "Remove-Item (Join-Path $NtlMedia 'setup.exe')").Code);
    }

    [UnixPowerShellFact]
    public void Scan_NamesWhatBlocks()
    {
        var (code, entries, _, trace) = Run("Scan", "$Global:SetupCode = -1047526896"); // 0xC1900210
        Assert.Equal((0, "Aucun obstacle trouvé par Setup"), (code, Assert.Single(entries).Name));
        Assert.Equal("/Auto Upgrade /Quiet /ShowOOBE None /DynamicUpdate Enable /BitLocker TryKeepActive /EULA accept /ImageIndex 2 /Compat ScanOnly", Assert.Single(trace));

        // Extrait de l'article de Microsoft sur les journaux de compatibilité.
        const string blocked = """
            $Global:SetupCode = -1047526904
            $Global:During = {
                $folder = Join-Path $script:NtlSetup 'Panther'
                $null = New-Item -ItemType Directory -Force -Path $folder
                [System.IO.File]::WriteAllText((Join-Path $folder 'CompatData_2026_12_29.xml'), '<CompatReport xmlns="urn:schemas-microsoft-com:compatreport.v1"><DriverPackages><DriverPackage Inf="oem471.inf" BlockMigration="False"/><DriverPackage Inf="oem12.inf" BlockMigration="True"/></DriverPackages><Programs><Program Name="Some Wallpaper Apps" Id="{3eb4353f}"><CompatibilityInfo BlockingType="Hard" StatusDetail="WarnUpgrade" Message="Your PC has an app"/></Program><Program Name="Autre"><CompatibilityInfo BlockingType="None"/></Program></Programs></CompatReport>')
            }
            """;
        (code, entries, _, _) = Run("Scan", blocked);
        Assert.Equal((10, "Une application ou un pilote bloque la mise à niveau (0xC1900208)"), (code, Assert.Single(entries).Name));
        Assert.StartsWith("Some Wallpaper Apps : Your PC has an app ; Pilote non repris : oem12.inf", entries[0].Detail, StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public void Upgrade_IsPrepared_ThenReadAfterTheRestart()
    {
        _ps.CreateFile("# preset", "Installed.ps1");
        Directory.CreateDirectory(_ps.PathOf("Windows", "Setup", "NTLike"));
        var options = new UpgradeOptions { Downloads = UpgradeDownloads.NoDriversNoLcu, BitLocker = UpgradeBitLocker.AlwaysSuspend, IgnoreWarnings = true, Arguments = "/Telemetry Disable" };
        var (code, entries, _, trace) = Run("Upgrade -Apply Installed.ps1", options: options);

        Assert.Equal(InstalledSandbox.Restart, code);
        Assert.Equal((ReportStatus.Changed, "Mise à niveau vers 26200.6584 prête : redémarrez"), (Assert.Single(entries).Status, entries[0].Name));
        Assert.Equal("/Auto Upgrade /Quiet /ShowOOBE None /DynamicUpdate NoDriversNoLCU /BitLocker AlwaysSuspend /Compat IgnoreWarning /Telemetry Disable /EULA accept /ImageIndex 2 /NoReboot /PostOOBE \"" + _ps.PathOf("ProgramData", "NTLike", "Upgrade", "setupcomplete.cmd") + "\"", Assert.Single(trace));
        var after = File.ReadAllText(_ps.PathOf("ProgramData", "NTLike", "Upgrade", "setupcomplete.cmd"));
        Assert.Contains(@"Windows.old\Windows\Setup\NTLike", after, StringComparison.Ordinal);
        Assert.Contains(@"\NTLike\Upgrade\Installed.ps1"" -Action Apply -Users", after, StringComparison.Ordinal);
        Assert.Equal("# preset", File.ReadAllText(_ps.PathOf("ProgramData", "NTLike", "Upgrade", "Installed.ps1")));

        // Avant le redémarrage, une seconde exécution (snapin relancé) n'appelle pas Setup.
        (code, entries, _, trace) = Run("Upgrade -Apply Installed.ps1");
        Assert.Equal((InstalledSandbox.Restart, 0), (code, trace.Count));
        Assert.Equal((0, ReportStatus.Info), (Run("Result").Code, Run("Result").Entries[0].Status));

        const string upgraded = "$Global:Installed = [DateTimeOffset]::Now.AddMinutes(40).ToUnixTimeSeconds(); $Global:Current = 26200; $Global:Ubr = 6584; $Global:Boot = (Get-Date).AddMinutes(30)";
        (code, entries, _, _) = Run("Result", upgraded);
        Assert.Equal((0, ReportStatus.Changed, "Windows est passé de 26100.4000 à 26200.6584"), (code, entries[0].Status, entries[0].Name));
        (code, entries, _, trace) = Run("Upgrade", upgraded);
        Assert.Equal((0, 0, "Windows est déjà en 26200.6584"), (code, trace.Count, entries[0].Name));

        // Une réparation refait la même version.
        Assert.Single(Run("Upgrade -Force", upgraded).Trace);
    }

    [UnixPowerShellFact]
    public void Result_ExplainsARollback()
    {
        Assert.Equal((0, ReportStatus.Info), (Run("Result").Code, Run("Result").Entries[0].Status));
        Run("Upgrade");

        const string rolledBack = """
            $Global:Boot = (Get-Date).AddMinutes(30)
            $folder = Join-Path $env:SystemRoot 'Panther/NewOS'
            $null = New-Item -ItemType Directory -Force -Path $folder
            [System.IO.File]::WriteAllText((Join-Path $folder 'setuperr.log'), "2026-12-29 10:00:00, Error                 SP     Operation failed: Migrate. Error: 0x8007042B[gle=0x000000b7]`r`n2026-12-29 10:00:01, Error                 MOUPG  Setup host: finalize reported error 0xC1900101 - 0x4000D`r`n")
            """;
        var (code, entries, _, _) = Run("Result", rolledBack);
        Assert.Equal((7, "Retour arrière causé par un pilote (0xC1900101 - 0x4000D) : second démarrage, migration des données"), (code, entries[0].Name));
        Assert.StartsWith("Mettez à jour les pilotes", entries[0].Detail, StringComparison.Ordinal);

        // SetupDiag, lancé par Setup, passe avant (extrait de l'article de Microsoft).
        const string diagnosed = """
            $Global:Boot = (Get-Date).AddMinutes(30)
            $folder = Join-Path $env:SystemRoot 'Logs/SetupDiag'
            $null = New-Item -ItemType Directory -Force -Path $folder
            [System.IO.File]::WriteAllText((Join-Path $folder 'SetupDiagResults.xml'), '<SetupDiag xmlns="https://learn.microsoft.com/windows/deployment/upgrade/setupdiag"><ProfileName>FindSPFatalError</ProfileName><FailureData>Error: SetupDiag reports downlevel failure, Operation: Finalize, Error: 0x8007001F - 0x50015</FailureData><FailureData>Refer to "https://learn.microsoft.com"</FailureData></SetupDiag>')
            """;
        (code, entries, var output, _) = Run("Result", diagnosed);
        Assert.Equal((7, "Migration arrêtée (0x8007001F - 0x50015) : désinstallation, création d'un fichier"), (code, entries[0].Name));
        Assert.Contains("FindSPFatalError", output, StringComparison.Ordinal);

        // Un refus immédiat de Setup garde son code.
        (code, entries, _, _) = Run("Upgrade -Force", "$Global:SetupCode = -1047526898\n$Global:Boot = (Get-Date).AddMinutes(30)");
        Assert.Equal((7, "Pas assez de place sur le disque de Windows (0xC190020E)"), (code, entries[^1].Name));
    }

    [Fact]
    public void Plan_WritesBothScripts_AndSaysWhatIsIgnored()
    {
        var preset = new Preset { Name = "Poste" };
        preset.Deployment.Upgrade.Media = @"\\nas\win11";
        preset.Domain.Mode = DomainJoinMode.Unattend;
        var plan = InstalledUpgrade.Plan(Windows, preset, new BuildRequest { WorkspaceRoot = @"D:\NTLike" }, new DefaultToolLocator(), force: true);

        Assert.Equal("PC-12 — Mise à niveau", plan.Title);
        var step = Assert.Single(plan.Steps, s => s.Title == "Mise à niveau sur place");
        Assert.EndsWith("-Action Upgrade -Force -Apply \"D:\\NTLike\\Temp\\Installed\\apres-mise-a-niveau.ps1\"", step.Actions.OfType<RunProcessAction>().Single().Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("jonction au domaine", Assert.Single(plan.Issues).Message, StringComparison.Ordinal);

        preset.Deployment.Upgrade.Media = null;
        preset.Deployment.Upgrade.Arguments = "/quiet";
        var refused = InstalledUpgrade.Plan(Windows, preset, new BuildRequest { WorkspaceRoot = @"D:\NTLike" }, new DefaultToolLocator());
        Assert.Equal([InstalledIssueCodes.NoMedia, InstalledIssueCodes.UpgradeArguments], refused.Issues.Where(i => i.Severity == IssueSeverity.Error).Select(i => i.Code));
        Assert.Contains(InstalledUpgrade.Plan(Windows with { Online = false }, preset, new BuildRequest { WorkspaceRoot = @"D:\NTLike" }, new DefaultToolLocator()).Issues, i => i.Code == InstalledIssueCodes.OnlineOnly);
    }

    [Fact]
    public void FogSnapin_CarriesTheScripts_AndIsNeverStartedByADeployment()
    {
        var preset = new Preset { Name = "Poste" };
        preset.Deployment.Upgrade.Enabled = true;
        Assert.Equal(["NTL-HOST-102", "NTL-HOST-105"], Codes(preset));
        preset.Deployment.Upgrade.Media = @"D:\Win11.iso";
        preset.Deployment.Upgrade.Arguments = "/auto clean";
        Assert.Equal(["NTL-HOST-103", "NTL-HOST-104", "NTL-HOST-105"], Codes(preset));
        preset.Deployment.Fog.Enabled = true;
        preset.Deployment.Upgrade.Media = @"\\nas\win11";
        preset.Deployment.Upgrade.Arguments = null;
        Assert.Empty(Codes(preset));

        var snapin = Assert.Single(FogInstalledSnapin.For(preset));
        Assert.Equal("NTLike - Mise à niveau - Poste", snapin.Name);
        Assert.False(snapin.RunsOnDeployment);
        Assert.Contains("3010=reboot", snapin.ToUpload().ReturnCodes, StringComparison.Ordinal);
        var files = snapin.GeneratedFiles(null);
        Assert.Equal(["MiseANiveau.ps1", "Installed.ps1"], files.Skip(1).Select(f => f.Name));
        Assert.Contains("MiseANiveau.ps1\" -Action Upgrade -Apply Installed.ps1", Encoding.ASCII.GetString(files[0].Content), StringComparison.Ordinal);
        Assert.Contains(@"$NtlMedia = '\\nas\win11'", Encoding.UTF8.GetString(files[1].Content), StringComparison.Ordinal);
    }

    private static List<string> Codes(Preset preset) =>
        [.. PresetValidator.Validate(preset).Where(i => i.Code.StartsWith("NTL-HOST", StringComparison.Ordinal)).Select(i => i.Code).Order(StringComparer.Ordinal)];

    private (int Code, IReadOnlyList<ReportEntry> Entries, string Output, IReadOnlyList<string> Trace) Run(string action, string setting = "", UpgradeOptions? options = null)
    {
        const string start = "$script:NtlCurrent = Get-NtlCurrent";
        var trace = _ps.PathOf("trace.txt");
        File.Delete(trace);
        var script = InstalledUpgrade.Script(Json(options, Media));
        Assert.Contains(start, script, StringComparison.Ordinal);
        var doubles = $$"""
            $env:SystemDrive = '{{_ps.PathOf()}}'
            $script:NtlSetup = Join-Path $env:SystemDrive 'BT'
            $Global:Edition = 'Professional'; $Global:Language = 'fr-FR (Default)'; $Global:Version = '10.0.26200.6584'; $Global:Architecture = 9; $Global:SetupCode = 0; $Global:During = {}
            $Global:Current = 26100; $Global:Ubr = 4000; $Global:Installed = 1700000000; $Global:Boot = (Get-Date).AddDays(-1)
            function Get-NtlValue { param($Key, $Name) switch ($Name) { 'InstallLanguage' { '040C' } 'CurrentBuildNumber' { [string]$Global:Current } 'UBR' { $Global:Ubr } 'EditionID' { 'Professional' } 'InstallDate' { $Global:Installed } 'PROCESSOR_ARCHITECTURE' { 'AMD64' } } }
            function Get-WindowsImage { param($ImagePath, $Index)
                $all = @([pscustomobject]@{ ImageIndex = 1; ImageName = 'Home'; EditionId = 'Core'; Version = '10.0.26200.6584'; Languages = @('fr-FR (Default)'); Architecture = 9 }, [pscustomobject]@{ ImageIndex = 2; ImageName = 'Pro'; EditionId = $Global:Edition; Version = $Global:Version; Languages = @($Global:Language); Architecture = $Global:Architecture })
                if ($Global:Edition -ne 'Professional') { $all = @($all[1]) }
                if ($Index) { $all | Where-Object { $_.ImageIndex -eq $Index } } else { $all } }
            function Get-CimInstance { param($ClassName, $Namespace, $Filter) if ($ClassName -eq 'Win32_OperatingSystem') { [pscustomobject]@{ LastBootUpTime = $Global:Boot } } }
            function Get-NtlFreeSpace { return 80 }
            function Get-Process { }
            function Start-NtlSetup { param($Arguments) [System.IO.File]::AppendAllText('{{trace}}', $Arguments + "`n"); & $Global:During; return $Global:SetupCode }
            {{setting}}
            """.ReplaceLineEndings("\r\n");
        File.WriteAllText(_ps.PathOf("MiseANiveau.ps1"), script.Replace(start, doubles + "\r\n" + start, StringComparison.Ordinal), new UTF8Encoding(true));
        var run = _ps.RunScript($"$env:SystemRoot = '{_ps.PathOf("Windows")}'\n$env:ProgramData = '{_ps.PathOf("ProgramData")}'\n$env:SystemDrive = '{_ps.PathOf()}'\n& '{_ps.PathOf("MiseANiveau.ps1")}' -Action {action}\nexit $LASTEXITCODE\n");
        return (run.ExitCode, InstalledSandbox.ReportOf(run), run.Output + run.Error, File.Exists(trace) ? File.ReadAllLines(trace) : []);
    }

    private static UpgradeOptions Json(UpgradeOptions? options, string media)
    {
        options ??= new UpgradeOptions();
        options.Media = media;
        return options;
    }
}
