using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Dism.Planning;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Installed;

/// <summary>Le vrai script des réparations, sur un Windows simulé dont chaque partie est saine ou abîmée.</summary>
public sealed class InstalledRepairTests : IDisposable
{
    private static readonly InstalledWindows Windows = new() { Root = @"C:\", Online = true, Computer = "PC-12", Build = 26200, Revision = 6584, EditionId = "Professional", InstallationType = "Client" };

    private readonly PowerShellHarness _ps = new();

    public void Dispose() => _ps.Dispose();

    [UnixPowerShellFact]
    public void Store_IsScanned_ThenRepairedFromTheSameEdition()
    {
        const string health = """
            $global:Health = 'Repairable'
            function Repair-WindowsImage { param([switch]$Online, [switch]$ScanHealth, [switch]$CheckHealth) [pscustomobject]@{ ImageHealthState = $global:Health } }
            function Get-WindowsImage { param($ImagePath, $Index)
                $all = @([pscustomobject]@{ ImageIndex = 1; EditionId = 'Core'; Version = '10.0.26100.1' }, [pscustomobject]@{ ImageIndex = 6; EditionId = 'Professional'; Version = '10.0.26100.1' })
                if ($Index) { $all | Where-Object { $_.ImageIndex -eq $Index } } else { $all } }
            function Invoke-NtlProgram { param([string]$File, [string[]]$Arguments, [switch]$Unicode, [int]$Minutes) Trace ($File + ' ' + ($Arguments -join ' ')); $global:Health = $env:NTL_AFTER; return @{ code = -2146498529; lines = @(); last = 'Les fichiers source sont introuvables.' } }
            """;
        var seen = Run("store", health, fix: false);
        Assert.Equal((10, "Magasin de composants endommagé, réparable"), (seen.Code, seen.Entry.Name));
        Assert.Empty(seen.Trace);

        var source = _ps.CreateFile("x", "install.wim");
        var repaired = Run("store", health, options: new RepairOptions { Source = source, LimitAccess = true }, after: "Healthy");
        Assert.Equal((0, "Magasin de composants réparé"), (repaired.Code, repaired.Entry.Name));
        Assert.Equal(ReportStatus.Changed, repaired.Entry.Status);
        Assert.Equal($"Dism.exe /English /Online /Cleanup-Image /RestoreHealth /NoRestart /Source:\"wim:{source}:6\" /LimitAccess", Assert.Single(repaired.Trace));

        var refused = Run("store", health, after: "Repairable");
        Assert.Equal((7, ReportStatus.Failed, "Magasin non réparé : fichiers absents de la source"), (refused.Code, refused.Entry.Status, refused.Entry.Name));
        Assert.Contains("source sont introuvables", refused.Entry.Detail, StringComparison.Ordinal);

        // Une mise à jour a déjà dit que le magasin est endommagé : il est réparé sans analyse, et le code de DISM décide.
        var known = Run("store", health + "\n$global:Health = 'Healthy'\n$NtlDamaged = $true\n", after: "Healthy");
        Assert.Equal((7, "Dism.exe /English /Online /Cleanup-Image /RestoreHealth /NoRestart"), (known.Code, Assert.Single(known.Trace)));
    }

    /// <summary>Lignes de l'article « Analyze the log file entries that the SFC program generates » de Microsoft, puis d'autres façons d'écrire le nom.</summary>
    private const string Sfc = """
        function Invoke-NtlProgram { param([string]$File, [string[]]$Arguments, [switch]$Unicode, [int]$Minutes)
            Trace ($File + ' ' + ($Arguments -join ' '))
            $now = (Get-Date).AddSeconds(1).ToString('yyyy-MM-dd HH:mm:ss')
            $lines = @(('2020-01-01 00:00:00, Info CSI 00000001 [SR] Cannot repair member file [l:9]"ancien.dll" of Ancien, Version = 1'), ($now + ', Info CSI 00000002 [SR] Verify complete')) + @($env:NTL_AFTER -split '\|' | Where-Object { $_ } | ForEach-Object { $now + ', Info CSI 00000003 [SR] ' + $_ })
            $path = if (($Arguments -join ' ') -match '/offlogfile="([^"]+)"') { $Matches[1] } else { Join-Path $script:NtlWindows 'Logs/CBS/CBS.log' }
            $null = New-Item -ItemType Directory -Force -Path (Split-Path $path)
            [System.IO.File]::WriteAllLines($path, [string[]]$lines)
            return @{ code = 0; lines = @(); last = '' } }
        """;

    [UnixPowerShellFact]
    public void Files_AreReadFromTheJournal_NotFromTheSentenceOfSfc()
    {
        var healthy = Run("files", Sfc);
        Assert.Equal((0, "Fichiers système intacts"), (healthy.Code, healthy.Entry.Name));
        Assert.Equal("sfc.exe /scannow", Assert.Single(healthy.Trace));

        var repaired = Run("files", Sfc, after: """Repairing corrupted file [ml:520{260},l:36{18}]"??\C:\Windows\inf"[l:18{9}]"netnb.inf" from store""");
        Assert.Equal((0, "1 fichier(s) système réparé(s)", "netnb.inf"), (repaired.Code, repaired.Entry.Name, repaired.Entry.Detail));

        var failed = Run("files", Sfc, after: """Cannot repair member file [l:14{7}]"url.dll" of Microsoft-Windows-IE-WinsockAutodialStub, Version = 6.0.5752.0""");
        Assert.Equal(7, failed.Code);
        Assert.Equal("Non réparé : url.dll (Microsoft-Windows-IE-WinsockAutodialStub)", failed.Entry.Detail);

        Assert.Equal("sfc.exe /verifyonly", Assert.Single(Run("files", Sfc, fix: false).Trace));
    }

    /// <summary>Un Windows éteint est nommé à SFC, qui écrit son journal dans le dossier temporaire ; ce chemin peut contenir des espaces.</summary>
    [UnixPowerShellFact]
    public void Files_OfAWindowsThatIsOff_AreCheckedFromOutside()
    {
        var run = Run("files", Sfc, after: """Cannot repair member file [l:14{7}]"url.dll" of Microsoft-Windows-IE, Version = 6.0""", online: false);

        var root = _ps.PathOf("disque");
        Assert.Equal($"sfc.exe /scannow /offbootdir={root} /offwindir={root}/Windows /offlogfile=\"{_ps.PathOf("scratch", "sfc.log")}\"", Assert.Single(run.Trace));
        Assert.Equal((7, "Non réparé : url.dll (Microsoft-Windows-IE)"), (run.Code, run.Entry.Detail));
    }

    /// <summary>Un fichier abîmé compte, quelle que soit la façon dont le journal écrit son nom.</summary>
    [UnixPowerShellFact]
    public void Files_AreNamed_HoweverTheJournalQuotesThem()
    {
        string[] fixedLines =
        [
            """Repairing corrupted file \??\C:\Windows\System32\winver.exe from store""",
            """Repairing file \??\C:\Windows\System32\winver.exe from store""",
            """Repairing corrupted file [l:23]'\??\C:\Windows\System32'[l:10]'winver.exe' from store""",
        ];
        foreach (var line in fixedLines)
        {
            var damaged = Run("files", Sfc, fix: false, after: line);
            Assert.Equal((10, "1 fichier(s) système abîmé(s)", "winver.exe"), (damaged.Code, damaged.Entry.Name, damaged.Entry.Detail));
        }

        var refused = Run("files", Sfc, after: """Cannot repair member file [l:10]'winver.exe' of Microsoft-Windows-winver, version 10.0.26100.1, arch amd64""");
        Assert.Equal((7, "Non réparé : winver.exe (Microsoft-Windows-winver)"), (refused.Code, refused.Entry.Detail));
        var unknown = Run("files", Sfc, fix: false, after: "Cannot repair member file, autre phrase");
        Assert.Equal((10, "Non réparé : Cannot repair member file, autre phrase"), (unknown.Code, unknown.Entry.Detail));
    }

    [UnixPowerShellFact]
    public void Update_SaysWhatFails_ThenRebuildsItsFolders()
    {
        const string update = """
            function Get-CimInstance { param($ClassName, $Filter) if ($Filter -match "'(.+)'") { [pscustomobject]@{ StartMode = $(if ($Matches[1] -eq $env:NTL_AFTER) { 'Disabled' } else { 'Manual' }) } } }
            function Get-ItemProperty { }
            function Get-NtlFailedUpdates { if ($env:NTL_AFTER) { 'KB5043080 (0x80073712)' } }
            function Set-Service { param($Name, $StartupType) Trace ('type ' + $Name + ' ' + $StartupType) }
            function Stop-Service { [CmdletBinding()] param($Name, [switch]$Force) Trace ('arrête ' + $Name) }
            function Start-Service { [CmdletBinding()] param($Name) Trace ('lance ' + $Name) }
            """;
        var seen = Run("update", update, fix: false, after: "bits");
        Assert.Equal((10, "Service bits désactivé ; KB5043080 (0x80073712)"), (seen.Code, seen.Entry.Detail));
        Assert.Empty(seen.Trace);
        Assert.Equal(0, Run("update", update, fix: false).Code);

        var cache = _ps.CreateFile("x", "disque", "Windows", "SoftwareDistribution", "DataStore", "DataStore.edb");
        var catalogs = _ps.CreateFile("x", "disque", "Windows", "System32", "catroot2", "edb.log");
        var repaired = Run("update", update, after: "bits");
        Assert.Equal((0, "Windows Update remis à neuf"), (repaired.Code, repaired.Entry.Name));
        Assert.False(File.Exists(cache) || File.Exists(catalogs));
        Assert.Contains("type bits Manual", repaired.Trace);
        Assert.Equal("lance wuauserv", repaired.Trace[^1]);

        // Tout réparer laisse un Windows Update sain tel quel ; l'étape choisie le refait toujours.
        cache = _ps.CreateFile("x", "disque", "Windows", "SoftwareDistribution", "DataStore", "DataStore.edb");
        var healthy = Run("update", update, options: new RepairOptions { IfNeeded = true });
        Assert.Equal((0, "Windows Update : aucun échec récent", 0, true), (healthy.Code, healthy.Entry.Name, healthy.Trace.Count, File.Exists(cache)));
        var broken = Run("update", update, after: "bits", options: new RepairOptions { IfNeeded = true });
        Assert.Equal(("Windows Update remis à neuf", "Service bits désactivé ; KB5043080 (0x80073712)", false), (broken.Entry.Name, broken.Entry.Detail, File.Exists(cache)));
        _ps.CreateFile("x", "disque", "Windows", "SoftwareDistribution", "DataStore", "DataStore.edb");
        Assert.Equal("Windows Update remis à neuf", Run("update", update).Entry.Name);
    }

    /// <summary>Un agent qui ne répond pas est une raison de réparer Windows Update : son historique illisible n'arrête rien.</summary>
    [UnixPowerShellFact]
    public void Update_IsRepaired_EvenIfItsHistoryCannotBeRead()
    {
        const string update = """
            function Get-CimInstance { param($ClassName, $Filter) [pscustomobject]@{ StartMode = $(if ($env:NTL_AFTER -and $Filter.Contains($env:NTL_AFTER)) { 'Disabled' } else { 'Manual' }) } }
            function Get-ItemProperty { }
            function New-Object { param($TypeName, $ArgumentList, $ComObject)
                [pscustomobject]@{} | Add-Member ScriptMethod CreateUpdateSearcher { [pscustomobject]@{} | Add-Member ScriptMethod GetTotalHistoryCount { throw 'service arrêté (0x80070422)' } -PassThru } -PassThru }
            function Set-Service { param($Name, $StartupType) Trace ('type ' + $Name + ' ' + $StartupType) }
            function Stop-Service { [CmdletBinding()] param($Name, [switch]$Force) }
            function Start-Service { [CmdletBinding()] param($Name) }
            """;
        var disabled = Run("update", update, fix: false, after: "wuauserv");
        Assert.Equal((10, "Windows Update a des échecs ou des services arrêtés"), (disabled.Code, disabled.Entry.Name));
        Assert.Equal("Service wuauserv désactivé ; Agent Windows Update : service arrêté (0x80070422)", disabled.Entry.Detail);
        var repaired = Run("update", update, after: "wuauserv");
        Assert.Equal((0, "Windows Update remis à neuf"), (repaired.Code, repaired.Entry.Name));
        Assert.Equal(["type wuauserv Manual"], repaired.Trace);

        // Rien lu : ce n'est pas « aucun échec ».
        var silent = Run("update", update, fix: false);
        Assert.Equal((10, "L'agent Windows Update ne répond pas"), (silent.Code, silent.Entry.Name));
    }

    [UnixPowerShellFact]
    public void Apps_RegisterThoseOfTheAccount_AndOfWindows()
    {
        foreach (var name in new[] { "Calc", "Shell", "Bing" })
        {
            _ps.CreateFile("x", "disque", name, "AppxManifest.xml");
        }

        var apps = $$"""
            function Get-AppxPackage { param([switch]$AllUsers)
                $calc = [pscustomobject]@{ Name = 'Calc'; PackageFullName = 'Calc_1'; Status = $(if ($env:NTL_AFTER) { 'Modified' } else { 'Ok' }); SignatureKind = 'Store'; IsResourcePackage = $false; InstallLocation = '{{_ps.PathOf("disque", "Calc")}}' }
                if (-not $AllUsers) { return $calc }
                $calc
                [pscustomobject]@{ Name = 'Shell'; PackageFullName = 'Shell_1'; Status = 'Ok'; SignatureKind = 'System'; IsResourcePackage = $false; InstallLocation = '{{_ps.PathOf("disque", "Shell")}}' }
                [pscustomobject]@{ Name = 'Bing'; PackageFullName = 'Bing_1'; Status = 'Ok'; SignatureKind = 'Store'; IsResourcePackage = $false; InstallLocation = '{{_ps.PathOf("disque", "Bing")}}' } }
            function Add-AppxPackage { [CmdletBinding()] param([switch]$DisableDevelopmentMode, $Register) Trace (Split-Path (Split-Path $Register) -Leaf); if ($Register -match 'Shell') { throw $env:NTL_REFUS } }
            """;
        Assert.Equal((10, "Calc : Modified"), (Run("apps", apps, fix: false, after: "x").Code, Run("apps", apps, fix: false, after: "x").Entry.Detail));

        // Une application ouverte est déjà enregistrée ; Bing, retirée du compte, ne revient pas.
        var opened = Run("apps", apps, after: "x", refusal: "ouverte (0x80073D02)");
        Assert.Equal((0, "2 application(s) enregistrée(s)"), (opened.Code, opened.Entry.Name));
        Assert.Equal(["Calc", "Shell"], opened.Trace);
        Assert.Equal((7, "1 application(s) non enregistrée(s) sur 2"), (Run("apps", apps, refusal: "manifeste invalide").Code, Run("apps", apps, refusal: "manifeste invalide").Entry.Name));
    }

    [UnixPowerShellFact]
    public void Recovery_ReadsReAgent_AndTakesWinreFromTheImage()
    {
        const string recovery = """
            function Set-State { param($Value) $path = Join-Path $script:NtlWindows 'System32/Recovery/ReAgent.xml'; $null = New-Item -ItemType Directory -Force -Path (Split-Path $path); [System.IO.File]::WriteAllText($path, '<?xml version="1.0" encoding="utf-8"?><WindowsRE version="2.0"><WinreLocation path="" id="0"/><InstallState state="' + $Value + '"/></WindowsRE>') }
            if ($env:NTL_AFTER) { Set-State $env:NTL_AFTER }
            function Invoke-NtlProgram { param([string]$File, [string[]]$Arguments, [switch]$Unicode, [int]$Minutes) Trace ($File + ' ' + ($Arguments -join ' ')); Set-State 1; return @{ code = 0; lines = @(); last = '' } }
            function Get-WindowsImage { [pscustomobject]@{ ImageIndex = 1; EditionId = 'Professional'; Version = '10.0.26200.1' } }
            function Mount-WindowsImage { param($ImagePath, $Index, $Path, [switch]$ReadOnly) $target = Join-Path $Path 'Windows/System32/Recovery/Winre.wim'; $null = New-Item -ItemType Directory -Force -Path (Split-Path $target); [System.IO.File]::WriteAllText($target, 'winre') }
            function Dismount-WindowsImage { param($Path, [switch]$Discard) Trace 'démonte'; Get-ChildItem -LiteralPath $Path | Remove-Item -Recurse -Force }
            """;
        Assert.Equal((0, "Récupération activée"), (Run("recovery", recovery, after: "1").Code, Run("recovery", recovery, after: "1").Entry.Name));
        Assert.Equal((10, "Winre.wim absent de Windows"), (Run("recovery", recovery, fix: false, after: "0").Code, Run("recovery", recovery, fix: false, after: "0").Entry.Detail));
        Assert.Equal((7, "Winre.wim absent : donnez l'image d'origine"), (Run("recovery", recovery, after: "0").Code, Run("recovery", recovery, after: "0").Entry.Name));

        var repaired = Run("recovery", recovery, after: "0", options: new RepairOptions { Source = _ps.CreateFile("x", "install.wim") });
        Assert.Equal(["démonte", "ReAgentc.exe /enable"], repaired.Trace);
        Assert.Equal((0, ReportStatus.Changed), (repaired.Code, repaired.Entry.Status));
        Assert.Equal("winre", File.ReadAllText(_ps.PathOf("disque", "Windows", "System32", "Recovery", "Winre.wim")));
    }

    [UnixPowerShellFact]
    public void Boot_UsesTheSystemPartition_AndGivesItsLetterBack()
    {
        var boot = $$"""
            $global:Letter = $null
            function New-Part { [pscustomobject]@{ DiskNumber = 1; PartitionNumber = 1; GptType = '{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}'; DriveLetter = $global:Letter; IsActive = $false; IsSystem = $false } }
            function Get-Partition { param($DriveLetter, $DiskNumber, $PartitionNumber) if ($DriveLetter -or $PartitionNumber) { return New-Part }; New-Part }
            function Add-PartitionAccessPath { param([Parameter(ValueFromPipeline = $true)]$InputObject, [switch]$AssignDriveLetter) process { $global:Letter = 'S'; Trace 'lettre' } }
            function Remove-PartitionAccessPath { param([Parameter(ValueFromPipeline = $true)]$InputObject, $AccessPath) process { Trace ('retire ' + $AccessPath) } }
            function Test-NtlFile { param($Path) return [bool]$global:Ready }
            $global:Ready = [bool]$env:NTL_AFTER
            function Invoke-NtlProgram { param([string]$File, [string[]]$Arguments, [switch]$Unicode, [int]$Minutes) Trace ($File + ' ' + ($Arguments -join ' ')); $global:Ready = $true; return @{ code = 0; lines = @(); last = '' } }
            """;
        var seen = Run("boot", boot, fix: false);
        Assert.Equal((10, "Fichiers de démarrage absents"), (seen.Code, seen.Entry.Name));
        Assert.Equal(["lettre", @"retire S:\"], seen.Trace);
        Assert.Equal((0, "Fichiers de démarrage présents (UEFI)"), (Run("boot", boot, fix: false, after: "x").Code, Run("boot", boot, fix: false, after: "x").Entry.Name));

        var repaired = Run("boot", boot);
        Assert.Equal((0, "Fichiers de démarrage réécrits (UEFI)"), (repaired.Code, repaired.Entry.Name));
        Assert.Equal($"bcdboot.exe \"{_ps.PathOf("disque", "Windows")}\" /s S: /f UEFI", repaired.Trace[1]);

        // Tout réparer ne touche pas à un démarrage sain, qui resterait sinon à ce Windows.
        Assert.Equal(["lettre", @"retire S:\"], Run("boot", boot, after: "x", options: new RepairOptions { IfNeeded = true }).Trace);
        Assert.Equal(3, Run("boot", boot, after: "x").Trace.Count);
    }

    /// <summary>La lettre donnée à la partition EFI n'est parfois connue qu'un instant après : l'ignorer ferait dire « absents » de fichiers présents.</summary>
    [UnixPowerShellFact]
    public void Boot_WaitsForTheLetterItAskedFor()
    {
        const string boot = """
            $global:Reads = 0
            function Get-Partition { param($DriveLetter, $DiskNumber, $PartitionNumber)
                if ($PartitionNumber) { $global:Reads++ }
                [pscustomobject]@{ DiskNumber = 1; PartitionNumber = 1; GptType = '{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}'; DriveLetter = $(if ($global:Reads -gt [int]$env:NTL_AFTER) { [char]'S' } else { [char]0 }); IsActive = $false; IsSystem = $false } }
            function Add-PartitionAccessPath { param([Parameter(ValueFromPipeline = $true)]$InputObject, [switch]$AssignDriveLetter) process { } }
            function Remove-PartitionAccessPath { param([Parameter(ValueFromPipeline = $true)]$InputObject, $AccessPath) process { Trace ('retire ' + $AccessPath) } }
            function Test-NtlFile { param($Path) return $Path.StartsWith('S:') }
            """;
        var late = Run("boot", boot, fix: false, after: "2");
        Assert.Equal((0, "Fichiers de démarrage présents (UEFI)"), (late.Code, late.Entry.Name));
        Assert.Equal([@"retire S:\"], late.Trace);

        // Sans lettre, rien n'a été lu : ce n'est pas « absents ».
        var never = Run("boot", boot, fix: false, after: "999");
        Assert.Equal((7, "Partition de démarrage sans lettre de lecteur"), (never.Code, never.Entry.Name));
        Assert.Empty(never.Trace);
    }

    /// <summary>Deux disques, une partition EFI chacun : celle qui a démarré l'ordinateur compte, pas celle du disque de Windows.</summary>
    [UnixPowerShellFact]
    public void Boot_OfAStartedWindows_IsThePartitionThatStartedIt()
    {
        const string boot = """
            $efi = '{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}'
            $global:Parts = @(
                [pscustomobject]@{ DiskNumber = 0; PartitionNumber = 1; GptType = $efi; DriveLetter = 'S'; IsActive = $false; IsSystem = $true }
                [pscustomobject]@{ DiskNumber = 1; PartitionNumber = 1; GptType = $efi; DriveLetter = 'T'; IsActive = $false; IsSystem = $false }
                [pscustomobject]@{ DiskNumber = 1; PartitionNumber = 2; GptType = 'x'; DriveLetter = 'C'; IsActive = $false; IsSystem = $false })
            function Get-Partition { param($DriveLetter, $DiskNumber) $global:Parts | Where-Object { ($null -eq $DriveLetter -or $_.DriveLetter -eq 'C') -and ($null -eq $DiskNumber -or $_.DiskNumber -eq $DiskNumber) } }
            function Test-NtlFile { param($Path) return $Path.StartsWith($env:NTL_AFTER) }
            function Invoke-NtlProgram { param([string]$File, [string[]]$Arguments, [switch]$Unicode, [int]$Minutes) Trace ($Arguments -join ' '); return @{ code = 0; lines = @(); last = '' } }
            """;
        Assert.Equal((0, "Fichiers de démarrage présents (UEFI)"), (Run("boot", boot, fix: false, after: "S").Code, Run("boot", boot, fix: false, after: "S").Entry.Name));
        Assert.EndsWith("/s S: /f UEFI", Assert.Single(Run("boot", boot, after: "S").Trace), StringComparison.Ordinal);
        Assert.EndsWith("/s T: /f UEFI", Assert.Single(Run("boot", boot, after: "T", online: false).Trace), StringComparison.Ordinal);
    }

    /// <summary>Un point d'une correction précédente ne prouve pas que celui-ci existe.</summary>
    [Ntlike.Core.Tests.Media.Usb.UnixPowerShellTheory]
    [InlineData("", 1)]
    [InlineData("$global:Points += [pscustomobject]@{ Description = 'NTLike'; SequenceNumber = 7 }", 0)]
    public void RestorePoint_MustBeNew(string created, int code)
    {
        var run = _ps.RunScript($$"""
            $global:Points = @([pscustomobject]@{ Description = 'NTLike'; SequenceNumber = 4 }, [pscustomobject]@{ Description = 'Autre'; SequenceNumber = 6 })
            function Get-ComputerRestorePoint { $global:Points }
            function Get-ItemProperty { [CmdletBinding()] param($LiteralPath, $Name) }
            function Set-ItemProperty { param($LiteralPath, $Name, $Value, $Type) }
            function Remove-ItemProperty { [CmdletBinding()] param($LiteralPath, $Name) }
            function Enable-ComputerRestore { param($Drive) }
            function Checkpoint-Computer { param($Description, $RestorePointType) {{created}} }
            """ + "\n" + InstalledScript.Template("RestorePoint").TrimStart('\uFEFF'));
        Assert.Equal(code, run.ExitCode);
        Assert.Equal(code == 0, run.Output.Contains("Point de restauration créé.", StringComparison.Ordinal));
    }

    [UnixPowerShellFact]
    public void Wmi_IsSalvaged_NeverReset()
    {
        const string wmi = """
            $global:Bad = 1
            function Invoke-NtlProgram { param([string]$File, [string[]]$Arguments, [switch]$Unicode, [int]$Minutes) Trace ($Arguments -join ' '); if ($Arguments[0] -eq '/salvagerepository' -and $env:NTL_AFTER) { $global:Bad = 0 }; return @{ code = $global:Bad; lines = @(); last = 'incohérent' } }
            """;
        Assert.Equal(["/verifyrepository"], Run("wmi", wmi, fix: false).Trace);
        var repaired = Run("wmi", wmi, after: "x");
        Assert.Equal((0, "Référentiel WMI reconstruit"), (repaired.Code, repaired.Entry.Name));
        Assert.Equal(["/verifyrepository", "/salvagerepository", "/verifyrepository"], repaired.Trace);
        Assert.Equal(7, Run("wmi", wmi).Code);
    }

    [Fact]
    public void Plan_KeepsTheOrder_AndNamesTheComputer()
    {
        var plan = InstalledRepair.Plan(Windows, [RepairKind.Wmi, RepairKind.Store, RepairKind.Store], new RepairOptions(), new BuildRequest { WorkspaceRoot = @"D:\NTLike" }, new DefaultToolLocator());

        Assert.Equal("PC-12 — Réparation", plan.Title);
        Assert.Equal(["Préparation de PC-12", "Magasin de composants", "WMI", "Nettoyage"], plan.Steps.Select(s => s.Title));
        Assert.True(plan.Contents!.Installed);
        Assert.Empty(plan.Issues);
        Assert.EndsWith("-Repair store -Fix", Assert.IsType<RunProcessAction>(Assert.Single(plan.Steps[1].Actions)).Arguments, StringComparison.Ordinal);

        var all = InstalledRepair.Plan(Windows, InstalledRepair.All, new RepairOptions { IfNeeded = true }, new BuildRequest { WorkspaceRoot = @"D:\NTLike" }, new DefaultToolLocator());
        Assert.Equal(["update", "boot"], all.Steps.SelectMany(s => s.Actions).OfType<RunProcessAction>().Where(a => a.Arguments.EndsWith(" -IfNeeded", StringComparison.Ordinal)).Select(a => a.Arguments.Split(' ')[^3]));

        // Un Windows éteint : ce qui demande un Windows démarré est dit une fois.
        var offline = InstalledRepair.Plan(Windows with { Online = false, Root = @"E:\" }, InstalledRepair.All, new RepairOptions(), new BuildRequest { WorkspaceRoot = @"D:\NTLike" }, new DefaultToolLocator());
        Assert.Equal(6, offline.Steps.Count);
        Assert.Equal("Windows éteint, sans effet : Applications, Environnement de récupération, WMI.", Assert.Single(offline.Issues, i => i.Code == InstalledIssueCodes.OnlineOnly).Message);
        Assert.Equal(IssueSeverity.Info, offline.Issues[0].Severity);
    }

    private (int Code, ReportEntry Entry, IReadOnlyList<string> Trace) Run(string kind, string doubles, bool fix = true, RepairOptions? options = null, string after = "", string refusal = "", bool online = true)
    {
        const string start = "$NtlFix = [bool]$Fix";
        var trace = _ps.PathOf("trace.txt");
        File.Delete(trace);
        var script = InstalledRepair.Script(Windows with { Root = Directory.CreateDirectory(_ps.PathOf("disque")).FullName, Online = online }, options ?? new RepairOptions(), Directory.CreateDirectory(_ps.PathOf("scratch")).FullName);
        Assert.Contains(start, script, StringComparison.Ordinal);
        script = script.Replace(start, $"function Trace {{ param($Text) [System.IO.File]::AppendAllText('{trace}', $Text + \"`n\") }}\r\nfunction Start-Sleep {{ }}\r\n{doubles.ReplaceLineEndings("\r\n")}\r\n{start}", StringComparison.Ordinal);
        File.WriteAllText(_ps.PathOf("reparation.ps1"), script, new UTF8Encoding(true));
        var run = _ps.RunScript($"$env:SystemRoot = '{_ps.PathOf("disque")}'\n$env:NTL_AFTER = '{after.Replace("'", "''", StringComparison.Ordinal)}'\n$env:NTL_REFUS = '{refusal}'\n& '{_ps.PathOf("reparation.ps1")}' -Repair {kind} {(fix ? "-Fix" : string.Empty)}{(options is { IfNeeded: true } ? " -IfNeeded" : string.Empty)}\nexit $LASTEXITCODE\n");
        var entry = Assert.Single(InstalledSandbox.ReportOf(run));
        Assert.Equal(ReportSections.Repair, entry.Section);
        return (run.ExitCode, entry, File.Exists(trace) ? File.ReadAllLines(trace) : []);
    }
}
