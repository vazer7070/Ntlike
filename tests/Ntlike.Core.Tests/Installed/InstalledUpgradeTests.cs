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
        Assert.Equal(["Support arm64, Windows x64", "Support Education, Windows Professional", "Support en-US, Windows fr-FR", "Support plus ancien que Windows (22631 avant 26100)"], entries.Select(e => e.Name));
        Assert.Equal([ReportStatus.Refused, ReportStatus.Info, ReportStatus.Refused, ReportStatus.Refused], entries.Select(e => e.Status));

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

    /// <summary>Setup décide : l'autre édition est annoncée, jamais refusée par NTLike.</summary>
    [Ntlike.Core.Tests.Media.Usb.UnixPowerShellTheory]
    [InlineData("Core,Enterprise,Education", "Education", "Windows peut changer d'édition")]
    [InlineData("ProfessionalN,EnterpriseS,Core", "Core", "Windows peut changer d'édition")]
    [InlineData("Core,CoreSingleLanguage", "Core", "Windows peut changer d'édition")]
    [InlineData("EducationN,EnterpriseS", "EducationN", "ne pas garder les applications")]
    public void AnotherEdition_IsTheNearestOfTheFamily_AndIsOnlyAWarning(string editions, string chosen, string detail)
    {
        var images = string.Join(", ", editions.Split(',').Select((e, i) => $"[pscustomobject]@{{ ImageIndex = {i + 1}; ImageName = '{e}'; EditionId = '{e}'; Version = '10.0.26200.6584'; Languages = @('fr-FR'); Architecture = 9 }}"));
        var media = $"function Get-WindowsImage {{ param($ImagePath, $Index) $all = @({images}); if ($Index) {{ $all | Where-Object {{ $_.ImageIndex -eq $Index }} }} else {{ $all }} }}";

        var (code, entries, _, _) = Run("Check", media);
        Assert.Equal((0, ReportStatus.Info, $"Support {chosen}, Windows Professional"), (code, Assert.Single(entries).Status, entries[0].Name));
        Assert.Contains(detail, entries[0].Detail, StringComparison.Ordinal);

        (code, _, _, var trace) = Run("Upgrade", media);
        Assert.Equal(InstalledSandbox.Restart, code);
        Assert.Contains($"/ImageIndex {Array.IndexOf(editions.Split(','), chosen) + 1} ", Assert.Single(trace), StringComparison.Ordinal);
    }

    /// <summary>Un contrôle ne laisse pas montée l'ISO qu'il a ouverte ; Setup, lui, la lit jusqu'au redémarrage.</summary>
    [Ntlike.Core.Tests.Media.Usb.UnixPowerShellTheory]
    [InlineData("Check", 0, 0, "monte démonte")]
    [InlineData("Scan", -1047526896, 0, "monte démonte")]
    [InlineData("Upgrade", 0, 3010, "monte")]
    [InlineData("Upgrade", -1047526898, 7, "monte démonte")]
    public void AnIso_StaysMountedOnlyForSetup(string action, int setupCode, int code, string expected)
    {
        var iso = _ps.CreateFile("x", "Win11.iso");
        string Script(UpgradeOptions options)
        {
            options.Media = iso;
            return InstalledUpgrade.Script(options);
        }

        var run = Run(action, Disc(attached: false) + $"\n$Global:SetupCode = {setupCode}", script: Script);
        Assert.True(run.Code == (code == 3010 ? InstalledSandbox.Restart : code), run.Output);
        Assert.Equal(expected, Mounts(run.Output));

        // Celle que l'utilisateur a ouverte reste à lui.
        Assert.Empty(Mounts(Run(action, Disc(attached: true) + $"\n$Global:SetupCode = {setupCode}", script: Script).Output));

        // Même chose pour la page et la commande, qui contrôlent sans le script exporté.
        if (action != "Upgrade")
        {
            var check = Run("Check", Disc(attached: false) + $"\n$Global:SetupCode = {setupCode}", script: o =>
            {
                o.Media = iso;
                return "param($Action)\r\n" + InstalledHost.Compose("Upgrade", InstalledUpgrade.Variables(o), InstalledUpgrade.CheckTail(action == "Scan"));
            });
            Assert.True(check.Code == 0, check.Output);
            Assert.Equal((expected, action == "Scan" ? 1 : 0), (Mounts(check.Output), InstalledHost.ParseResult<UpgradeCheck>(check.Output)!.Findings.Count));
        }
    }

    private string Disc(bool attached) => $$"""
        $null = New-PSDrive -Name X -PSProvider FileSystem -Root '{{Media}}' -Scope Global
        $Global:Attached = ${{(attached ? "true" : "false")}}
        function Get-DiskImage { param($ImagePath) [pscustomobject]@{ Attached = $Global:Attached } }
        function Get-Volume { param([Parameter(ValueFromPipeline = $true)]$InputObject) process { [pscustomobject]@{ DriveLetter = $(if ($Global:Attached) { 'X' }) } } }
        function Mount-DiskImage { param($ImagePath, $StorageType, $Access) $Global:Attached = $true; Write-NtlLine 'ISO : monte' }
        function Dismount-DiskImage { param($ImagePath) $Global:Attached = $false; Write-NtlLine 'ISO : démonte' }
        """;

    private static string Mounts(string output) =>
        string.Join(' ', output.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("ISO : ", StringComparison.Ordinal)).Select(l => l[6..]));

    /// <summary>L'analyse accepte le matériel le temps de Setup, puis remet le registre comme il était.</summary>
    [UnixPowerShellFact]
    public void Scan_LeavesTheRegistryAsItWas()
    {
        const string registry = """
            $Global:SetupCode = -1047526896
            $Global:Keys = @{ 'HKLM:\SYSTEM\Setup\MoSetup' = @{ Autre = 5 }; ($NtlAppCompat + '\CompatMarkers') = @{ Ancien = 1 } }
            $Global:Files = @{}
            function Test-Path { param($Path, $LiteralPath, $PathType) $p = $(if ($LiteralPath) { $LiteralPath } else { $Path }); if ($p -like 'HKLM:*') { return $Global:Keys.ContainsKey($p) } ; if ($PathType) { return (Microsoft.PowerShell.Management\Test-Path -LiteralPath $p -PathType $PathType) } ; return (Microsoft.PowerShell.Management\Test-Path -LiteralPath $p) }
            function New-Item { param($Path, $ItemType, [switch]$Force) if ($Path -like 'HKLM:*') { $Global:Keys[$Path] = @{} } else { Microsoft.PowerShell.Management\New-Item -Path $Path -ItemType $ItemType -Force:$Force } }
            function Remove-Item { [CmdletBinding()] param($LiteralPath, [switch]$Recurse, [switch]$Force) if ($LiteralPath -like 'HKLM:*') { $Global:Keys.Remove($LiteralPath) } else { Microsoft.PowerShell.Management\Remove-Item -LiteralPath $LiteralPath -Recurse:$Recurse -Force:$Force -ErrorAction SilentlyContinue } }
            function Set-ItemProperty { param($LiteralPath, $Name, $Type, $Value) $Global:Keys[$LiteralPath][$Name] = $Value }
            function Remove-ItemProperty { [CmdletBinding()] param($LiteralPath, $Name) $Global:Keys[$LiteralPath].Remove($Name) }
            function Get-ChildItem { [CmdletBinding()] param($LiteralPath, $Path, $Filter, [switch]$Force) if ($LiteralPath -like 'HKLM:*') { return @() } }
            function Get-Item { [CmdletBinding()] param($LiteralPath, [switch]$Force) if ($LiteralPath -like 'HKLM:*') { return [pscustomobject]@{ Property = @($Global:Keys[$LiteralPath].Keys) } } }
            $old = ${function:Get-NtlValue}
            function Get-NtlValue { param($Key, $Name) if ($Global:Keys.ContainsKey($Key)) { return $Global:Keys[$Key][$Name] } ; return (& $old $Key $Name) }
            function Invoke-NtlReg { param([string[]]$Arguments) if ($Arguments[0] -eq 'export') { $Global:Files[$Arguments[2]] = @{ key = $Arguments[1] -replace '^HKLM', 'HKLM:'; data = $Global:Keys[($Arguments[1] -replace '^HKLM', 'HKLM:')].Clone() } } else { $f = $Global:Files[$Arguments[1]]; $Global:Keys[$f.key] = $f.data } }
            function Show { param($When) Write-NtlLine ($When + ' ' + (@($Global:Keys.Keys | Sort-Object | ForEach-Object { $k = $_; (Split-Path -Path ($k -replace '\\', '/') -Leaf) + '(' + (@($Global:Keys[$k].Keys | Sort-Object) -join ',') + ')' }) -join ' ')) }
            $Global:During = { Show 'PENDANT'; $Global:Keys[($NtlAppCompat + '\CompatMarkers')] = @{ Nouveau = 1 } }
            Show 'AVANT'
            $write = ${function:Get-NtlSetupMeaning}
            function Get-NtlSetupMeaning { param([string]$Code) Show 'APRES'; & $write $Code }
            """;

        var (code, entries, output, _) = Run("Scan", registry, new UpgradeOptions { AllowUnsupportedHardware = true });

        Assert.True(code == 0, output);
        Assert.Equal("Aucun obstacle trouvé par Setup", Assert.Single(entries).Name);
        const string before = "CompatMarkers(Ancien) MoSetup(Autre)";
        Assert.Contains("AVANT " + before, output, StringComparison.Ordinal);
        Assert.Contains("PENDANT HwReqChk(HwReqChkVars) MoSetup(AllowUpgradesWithUnsupportedTPMOrCPU,Autre)", output, StringComparison.Ordinal);
        Assert.Contains("APRES " + before, output, StringComparison.Ordinal);
    }

    /// <summary>Le script exporté applique le preset comme le bouton : celui du preset est à côté de lui.</summary>
    [UnixPowerShellFact]
    public void Export_CarriesThePreset_ForTheAccountsAsked()
    {
        var preset = new Preset { Name = "Poste", Components = { RemoveAppx = ["Clipchamp.Clipchamp"] } };
        preset.Deployment.Upgrade.Media = Media;
        var files = InstalledUpgrade.Export(preset, Path.Combine("/partage", "MiseANiveau.ps1"));
        Assert.Equal(["MiseANiveau.ps1", "MiseANiveau.preset.ps1"], files.Select(f => Path.GetFileName(f.Path)));
        Assert.Contains("Clipchamp", files[1].Content, StringComparison.Ordinal);

        // Sans le script du preset, rien n'est lancé à moitié.
        var (code, entries, _, trace) = Run("Upgrade", options: new UpgradeOptions(), script: o => InstalledUpgrade.Script(o, "MiseANiveau.preset.ps1"));
        Assert.Equal((7, 0), (code, trace.Count));
        Assert.StartsWith("Script du preset introuvable", entries[^1].Name, StringComparison.Ordinal);

        _ps.CreateFile("# preset", "MiseANiveau.preset.ps1");
        Assert.Equal(InstalledSandbox.Restart, Run("Upgrade", options: new UpgradeOptions(), script: o => InstalledUpgrade.Script(o, "MiseANiveau.preset.ps1")).Code);
        var after = _ps.PathOf("ProgramData", "NTLike", "Upgrade", "setupcomplete.cmd");
        Assert.Contains("Installed.ps1\" -Action Apply\r\n", File.ReadAllText(after), StringComparison.Ordinal);

        preset.Deployment.Upgrade.ApplyPreset = false;
        Assert.Single(InstalledUpgrade.Export(preset, "MiseANiveau.ps1"));
    }

    [UnixPowerShellFact]
    public void Upgrade_IsPrepared_ThenReadAfterTheRestart()
    {
        _ps.CreateFile("# preset", "Installed.ps1");
        Directory.CreateDirectory(_ps.PathOf("Windows", "Setup", "NTLike"));
        var options = new UpgradeOptions { Downloads = UpgradeDownloads.NoDriversNoLcu, BitLocker = UpgradeBitLocker.AlwaysSuspend, IgnoreWarnings = true, Arguments = "/Telemetry Disable", ApplyToUsers = true };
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
        preset.PostSetup.Software = [new SoftwareItem { Name = "Outil" }];
        preset.Updates.Packages = [new UpdatePackage { Path = @"D:\maj.msu" }];
        preset.Features.AddAppx = [new AppxProvisioning { PackagePath = @"D:\outil.msix" }];
        var plan = InstalledUpgrade.Plan(Windows, preset, new BuildRequest { WorkspaceRoot = @"D:\NTLike" }, new DefaultToolLocator(), force: true);

        Assert.Equal("PC-12 — Mise à niveau", plan.Title);
        var step = Assert.Single(plan.Steps, s => s.Title == "Mise à niveau sur place");
        Assert.EndsWith("-Action Upgrade -Force -Apply \"D:\\NTLike\\Temp\\Installed\\apres-mise-a-niveau.ps1\"", step.Actions.OfType<RunProcessAction>().Single().Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Non fait par la mise à niveau : jonction au domaine, logiciels, mises à jour, applications ajoutées.", Assert.Single(plan.Issues).Message);

        preset.Deployment.Upgrade.Media = null;
        preset.Deployment.Upgrade.Arguments = "/quiet";
        var refused = InstalledUpgrade.Plan(Windows, preset, new BuildRequest { WorkspaceRoot = @"D:\NTLike" }, new DefaultToolLocator());
        Assert.Equal([InstalledIssueCodes.NoMedia, InstalledIssueCodes.UpgradeArguments], refused.Issues.Where(i => i.Severity == IssueSeverity.Error).Select(i => i.Code));
        Assert.Contains(InstalledUpgrade.Plan(Windows with { Online = false }, preset, new BuildRequest { WorkspaceRoot = @"D:\NTLike" }, new DefaultToolLocator()).Issues, i => i.Code == InstalledIssueCodes.OnlineOnly);
    }

    /// <summary>Le preset appliqué au nouveau Windows change aussi son édition : la confirmation et le snapin la nomment.</summary>
    [Fact]
    public void ThePresetAppliedAfterwards_ChangesTheEdition_AndItIsTold()
    {
        const string organization = "ABCDE-FGHJK-MNPQR-TVWXY-23467";
        var preset = new Preset { Name = "Poste" };
        preset.Deployment.Upgrade.Media = @"\\nas\win11";
        preset.Deployment.Upgrade.Enabled = true;
        preset.Deployment.Fog.Enabled = true;
        preset.Settings.Edition = "Education";
        BuildPlan Plan(InstalledWindows windows) => InstalledUpgrade.Plan(windows, preset, new BuildRequest { WorkspaceRoot = @"D:\NTLike" }, new DefaultToolLocator());
        string? Snapin() => Assert.Single(FogInstalledSnapin.For(preset)).ToUpload("Généré par NTLike (Poste)").Description;

        Assert.Equal("PC-12 passe de Windows 11 Professionnel à Windows 11 Éducation : Windows redémarre seul dans les deux heures.", InstalledConfirmation.EditionChange(Plan(Windows)));
        Assert.Equal("Généré par NTLike (Poste) ; édition : Éducation", Snapin());

        // Le script n'a pas la clé d'une organisation, et un serveur est laissé à l'administrateur.
        preset.Settings.ProductKey = organization;
        Assert.Null(InstalledConfirmation.EditionChange(Plan(Windows)));
        Assert.Equal("Généré par NTLike (Poste)", Snapin());
        (preset.Settings.Edition, preset.Settings.ProductKey) = ("ServerDatacenter", null);
        var server = Plan(Windows with { InstallationType = "Server", EditionId = "ServerStandard", Build = 26100 });
        Assert.Null(InstalledConfirmation.EditionChange(server));
        Assert.Contains(server.Issues, i => i.Code == InstalledIssueCodes.EditionByHand);

        // Sans le preset après la mise à niveau, rien ne change.
        preset.Settings.Edition = "Education";
        preset.Deployment.Upgrade.ApplyPreset = false;
        Assert.Empty(Plan(Windows).Issues);
        Assert.Equal("Généré par NTLike (Poste)", Snapin());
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

    private (int Code, IReadOnlyList<ReportEntry> Entries, string Output, IReadOnlyList<string> Trace) Run(string action, string setting = "", UpgradeOptions? options = null, Func<UpgradeOptions, string>? script = null)
    {
        const string start = "$script:NtlCurrent = Get-NtlCurrent";
        var trace = _ps.PathOf("trace.txt");
        File.Delete(trace);
        var text = (script ?? (o => InstalledUpgrade.Script(o)))(Json(options, Media));
        Assert.Contains(start, text, StringComparison.Ordinal);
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
        File.WriteAllText(_ps.PathOf("MiseANiveau.ps1"), text.Replace(start, doubles + "\r\n" + start, StringComparison.Ordinal), new UTF8Encoding(true));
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
