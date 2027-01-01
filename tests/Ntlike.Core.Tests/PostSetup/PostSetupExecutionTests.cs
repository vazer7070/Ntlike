using System.Text;
using System.Text.Json.Nodes;
using Ntlike.Core.Catalog;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.PostSetup.PostSetupTestHelpers;

namespace Ntlike.Core.Tests.PostSetup;

/// <summary>
/// Exécute les scripts générés avec de faux installateurs (scripts PowerShell lancés dans de vrais processus) : codes de
/// sortie, délai, conditions, détection, arguments secrets, dossier de travail et redémarrages intermédiaires.
/// </summary>
public class PostSetupExecutionTests
{
    /// <summary>Faux installateur : ajoute son nom et ses arguments à calls.txt, puis renvoie un code.</summary>
    private const string Record = "[System.IO.File]::AppendAllText((Join-Path $env:ProgramData 'calls.txt'), ('{0}|{1}|{2}' -f (Split-Path -Leaf $PSCommandPath), ($args -join ' '), (Split-Path -Leaf (Get-Location).Path)) + \"`n\")\r\n";

    /// <summary>Arrêt brutal du poste, vu d'un installateur : le processus de PostSetup.ps1 (<see cref="CrashTarget"/>) est arrêté.</summary>
    private const string Crash = "Stop-Process -Id ([int][System.IO.File]::ReadAllText((Join-Path $env:ProgramData 'pid.txt'))) -Force\r\nStart-Sleep -Milliseconds 200";

    private const string CrashTarget = "$null = New-Item -ItemType Directory -Path $env:ProgramData -Force\n[System.IO.File]::WriteAllText((Join-Path $env:ProgramData 'pid.txt'), [string]$PID)";

    /// <summary>Ordinateur simulé : portable Lenovo sous Windows 11 Professionnel ; valeurs de registre dans $TestValues.</summary>
    private const string Computer = """
        $TestValues = @{
            'HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion|EditionID' = 'Professional'
            'HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion|CurrentBuildNumber' = '26200'
        }
        $env:COMPUTERNAME = 'PC-ATELIER-01'
        $env:PROCESSOR_ARCHITECTURE = 'AMD64'
        $env:PROCESSOR_ARCHITEW6432 = ''
        function Get-NtlikeRegistryValue {
            param([string]$Key, $Name, [int]$View = 64)
            $entry = '{0}|{1}' -f $Key, $Name
            if ($TestValues.ContainsKey($entry)) { return @{ Exists = $true; Data = $TestValues[$entry] } }
            return $null
        }
        function Get-CimInstance {
            [CmdletBinding()]
            param([string]$ClassName)
            switch ($ClassName) {
                'Win32_ComputerSystem' { return [pscustomobject]@{ Manufacturer = 'LENOVO'; Model = '21CBCTO1WW'; SystemFamily = 'ThinkPad X1 Carbon Gen 10'; SystemSKUNumber = 'LENOVO_MT_21CB'; PCSystemType = 2 } }
                'Win32_ComputerSystemProduct' { return [pscustomobject]@{ Name = '21CBCTO1WW'; Version = 'ThinkPad X1 Carbon Gen 10' } }
                'Win32_SystemEnclosure' { return [pscustomobject]@{ ChassisTypes = @(10) } }
            }
        }
        """;

    [Fact]
    public void Installers_SuccessFailureCustomCodesTimeoutAndWorkingDirectory()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            p =>
            {
                p.PostSetup.Software.Add(With(Installer("Réussi"), i => i.Arguments = "/mode silencieux"));
                p.PostSetup.Software.Add(Installer("Raté"));
                p.PostSetup.Software.Add(With(Installer("Particulier"), i => i.SuccessExitCodes = [0, 42]));
                p.PostSetup.Software.Add(With(Installer("Dossier"), i => i.WorkingDirectory = "sous-dossier"));
                p.PostSetup.Software.Add(With(Installer("Dossier absent"), i => i.WorkingDirectory = "absent"));
                p.PostSetup.Scripts.Add(new ScriptItem { Name = "Code 3010", Content = "exit 3010" });
            },
            [("reussi", Record), ("rate", Record + "exit 5"), ("particulier", Record + "exit 42"), ("dossier", Record), ("dossier-absent", Record)]);
        Directory.CreateDirectory(sandbox.Payload("Software", "04-dossier", "sous-dossier"));

        var run = sandbox.Run();

        Assert.True(run.ExitCode == 1, run.StandardOutput + run.StandardError);
        Assert.Equal(
            [
                ("Logiciel 01 : Réussi", "Succeeded"),
                ("Logiciel 02 : Raté", "Failed"),
                ("Logiciel 03 : Particulier", "Succeeded"),
                ("Logiciel 04 : Dossier", "Succeeded"),
                ("Logiciel 05 : Dossier absent", "Failed"),
                ("Script 01 : Code 3010", "Succeeded"),
            ],
            sandbox.Steps().Take(6));
        Assert.Equal(
            ["reussi.ps1|/mode silencieux|01-reussi", "rate.ps1||02-rate", "particulier.ps1||03-particulier", "dossier.ps1||sous-dossier"],
            Calls(sandbox));
        Assert.Contains("Dossier de travail introuvable", sandbox.Log());
        Assert.True(sandbox.Result().GetProperty("rebootRequested").GetBoolean());
        Assert.Equal(0, sandbox.Restarts);
        Assert.False(sandbox.ResumeRegistered());
    }

    [Fact]
    public void Installer_StoppedAfterItsTimeout()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            p =>
            {
                p.PostSetup.Software.Add(With(Installer("Bloqué"), i => i.TimeoutMinutes = 7));
                p.PostSetup.Software.Add(Installer("Suivant"));
            },
            [("bloque", Record + "Start-Sleep -Seconds 100"), ("suivant", Record)],
            // Une minute est l'unité du délai : la doublure remplace 7 minutes par quatre secondes.
            """
            $original = (Get-Command Invoke-NtlikeProcess).ScriptBlock.ToString()
            Set-Item -Path function:Invoke-NtlikeProcess -Value ([ScriptBlock]::Create($original.Replace('$TimeoutMinutes * 60000', '$(if ($TimeoutMinutes -eq 7) { 4000 } else { 60000 })')))
            """);

        var run = sandbox.Run();

        Assert.True(run.ExitCode == 1, run.StandardOutput + run.StandardError);
        Assert.Equal([("Logiciel 01 : Bloqué", "Failed"), ("Logiciel 02 : Suivant", "Succeeded")], sandbox.Steps().Take(2));
        Assert.Contains("7 min", sandbox.Log());
    }

    [Fact]
    public void Conditions_AreEvaluatedOnTheComputer()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        (string Name, DeploymentConditions Conditions, bool Met)[] cases =
        [
            ("Architecture oui", new() { Architectures = [ImageArchitecture.Amd64] }, true),
            ("Architecture non", new() { Architectures = [ImageArchitecture.Arm64] }, false),
            ("Edition oui", new() { Editions = ["Enterprise*", "professional"] }, true),
            ("Edition non", new() { Editions = ["Core*"] }, false),
            ("Build oui", new() { MinimumBuild = 22000, MaximumBuild = 26200 }, true),
            ("Build trop ancien", new() { MinimumBuild = 26201 }, false),
            ("Build trop recent", new() { MaximumBuild = 19045 }, false),
            ("Fabricant et modele", new() { Manufacturers = ["Dell*", "Lenovo"], Models = ["thinkpad x1*"] }, true),
            ("Modele type", new() { Models = ["21CB??????"] }, true),
            ("Modele non", new() { Manufacturers = ["Lenovo"], Models = ["ThinkPad"] }, false),
            ("Portable", new() { ComputerKinds = [ComputerKind.Laptop] }, true),
            ("Fixe ou machine virtuelle", new() { ComputerKinds = [ComputerKind.Desktop, ComputerKind.VirtualMachine] }, false),
            ("Nom oui", new() { ComputerNames = ["PC-ATELIER-*"] }, true),
            ("Nom non", new() { ComputerNames = ["PC-COMPTA-*"] }, false),
        ];
        using var sandbox = Create(
            p =>
            {
                foreach (var (name, conditions, _) in cases)
                {
                    p.PostSetup.Scripts.Add(new ScriptItem { Name = name, Content = "Write-Output ok", Conditions = conditions });
                }

                p.PostSetup.Software.Add(With(Installer("Reserve"), i => i.Conditions = new DeploymentConditions { Models = ["OptiPlex*"] }));
            },
            [("reserve", Record)],
            Computer);

        var run = sandbox.Run();

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        var expected = cases.Select((c, i) => ($"Script {i + 1:00} : {c.Name}", c.Met ? "Succeeded" : "Skipped")).Prepend(("Logiciel 01 : Reserve", "Skipped"));
        Assert.Equal(expected, sandbox.Steps().Take(cases.Length + 1));
        Assert.Empty(Calls(sandbox));
        Assert.Contains("Ignoré, condition non remplie : modèle 21CBCTO1WW / ThinkPad X1 Carbon Gen 10", sandbox.Log());
        Assert.Contains("Ignoré, condition non remplie : build 26200.", sandbox.Log());
    }

    [Theory]
    [InlineData("VMware, Inc.", "VMware7,1", 1, "VirtualMachine")]
    [InlineData("Microsoft Corporation", "Virtual Machine", 3, "VirtualMachine")]
    [InlineData("Microsoft Corporation", "Surface Laptop 5", 9, "Laptop")]
    [InlineData("QEMU", "Standard PC (Q35 + ICH9, 2009)", 1, "VirtualMachine")]
    [InlineData("Dell Inc.", "OptiPlex 7010", 3, "Desktop")]
    public void ComputerKind_IsDeducedFromTheFirmware(string manufacturer, string model, int chassis, string expected)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var doubles = Computer
            .Replace("'LENOVO'", "'" + manufacturer + "'", StringComparison.Ordinal)
            .Replace("Model = '21CBCTO1WW'; SystemFamily = 'ThinkPad X1 Carbon Gen 10'", "Model = '" + model + "'; SystemFamily = $null", StringComparison.Ordinal)
            .Replace("@(10)", "@(" + chassis + ")", StringComparison.Ordinal);
        using var sandbox = Create(
            p => p.PostSetup.Scripts.Add(new ScriptItem { Name = "Type", Content = "Write-Output ok", Conditions = new DeploymentConditions { ComputerKinds = [Enum.Parse<ComputerKind>(expected)] } }),
            [],
            doubles);

        sandbox.Run();

        Assert.Equal(("Script 01 : Type", "Succeeded"), sandbox.Steps()[0]);
    }

    [Fact]
    public void Detection_SkipsWhatIsPresentAndFailsWhatIsStillMissing()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        const string code = "{11111111-2222-3333-4444-555555555555}";
        const string uninstall = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + code;
        using var sandbox = Create(
            p =>
            {
                p.PostSetup.Software.Add(Detected("Msi present", new() { Kind = DetectionKind.Msi, ProductCode = code, MinimumVersion = "24.7" }));
                p.PostSetup.Software.Add(Detected("Msi trop ancien", new() { Kind = DetectionKind.Msi, ProductCode = code, MinimumVersion = "24.10" }));
                p.PostSetup.Software.Add(Detected("Fichier cree", new() { Kind = DetectionKind.File, Path = @"%ProgramData%/cree.txt" }));
                p.PostSetup.Software.Add(Detected("Registre present", new() { Kind = DetectionKind.Registry, RegistryKey = @"HKLM\SOFTWARE\Contoso", ValueName = "Canal", ValueData = "stable" }));
                p.PostSetup.Software.Add(Detected("Registre autre", new() { Kind = DetectionKind.Registry, RegistryKey = @"HKLM\SOFTWARE\Contoso", ValueName = "Canal", ValueData = "beta" }));
                p.PostSetup.Software.Add(Detected("Script present", new() { Kind = DetectionKind.Script, Script = "'trouvé'\nexit 0" }));
                p.PostSetup.Software.Add(Detected("Script faux", new() { Kind = DetectionKind.Script, Script = "Test-Path -LiteralPath (Join-Path $env:ProgramData 'jamais')" }));
                p.PostSetup.Software.Add(Detected("Script en echec", new() { Kind = DetectionKind.Script, Script = "'trouvé'; exit 1" }));
            },
            [
                ("msi-present", Record), ("msi-trop-ancien", Record), ("fichier-cree", Record + "[System.IO.File]::WriteAllText((Join-Path $env:ProgramData 'cree.txt'), 'x')"),
                ("registre-present", Record), ("registre-autre", Record), ("script-present", Record), ("script-faux", Record), ("script-en-echec", Record),
            ],
            Computer + "\r\n$TestValues['" + uninstall + "|DisplayVersion'] = '24.08.00.0'\r\n$TestValues['HKLM\\SOFTWARE\\Contoso|Canal'] = 'stable'");

        var run = sandbox.Run();

        Assert.True(run.ExitCode == 1, run.StandardOutput + run.StandardError);
        Assert.Equal(
            ["Skipped", "Failed", "Succeeded", "Skipped", "Failed", "Skipped", "Failed", "Failed"],
            sandbox.Steps().Take(8).Select(s => s.Status));
        Assert.Equal(
            ["msi-trop-ancien.ps1", "fichier-cree.ps1", "registre-autre.ps1", "script-faux.ps1", "script-en-echec.ps1"],
            Calls(sandbox).Select(c => c.Split('|')[0]));
        Assert.Contains("Ignoré : le logiciel est déjà présent.", sandbox.Log());
        Assert.Contains("Installation terminée, mais le logiciel n'est pas détecté.", sandbox.Log());
    }

    [Fact]
    public void SecretArguments_ReachTheInstallerAndLeaveNoTrace()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        // Le faux installateur ne conserve qu'une empreinte : le secret ne doit rester dans aucun fichier.
        const string hash = "$bytes = [System.Text.Encoding]::UTF8.GetBytes($args -join ' ')\r\n"
            + "$text = [BitConverter]::ToString([System.Security.Cryptography.SHA256]::Create().ComputeHash($bytes)).Replace('-', '')\r\n"
            + "[System.IO.File]::AppendAllText((Join-Path $env:ProgramData 'calls.txt'), $text + \"`n\")\r\n"
            + "Write-Output ('reçu : ' + ($args -join ' '))\r\n";
        using var sandbox = Create(
            p =>
            {
                p.PostSetup.DeletePayloadWhenDone = false;
                p.PostSetup.Software.Add(With(Installer("Antivirus"), i => (i.Arguments, i.SecretArguments) = ("/cle={secret} /s", SecretValue.FromPlain(Secret))));
                p.PostSetup.Software.Add(With(Installer("Raté"), i => (i.Arguments, i.SecretArguments) = ("/s", SecretValue.FromPlain(Secret))));
                p.PostSetup.Software.Add(With(Installer("Exclu"), i => (i.SecretArguments, i.Conditions) = (SecretValue.FromPlain(Secret), new DeploymentConditions { ComputerNames = ["AUTRE"] })));
                p.PostSetup.Scripts.Add(new ScriptItem { Name = "Script", Content = hash, SecretArguments = SecretValue.FromPlain(Secret) });
            },
            [("antivirus", hash), ("rate", hash + "exit 9"), ("exclu", hash)],
            Computer);
        Assert.Equal(4, sandbox.FilesContaining(Secret).Count);

        var run = sandbox.Run();

        Assert.True(run.ExitCode == 1, run.StandardOutput + run.StandardError);
        Assert.Equal(["Succeeded", "Failed", "Skipped", "Succeeded"], sandbox.Steps().Take(4).Select(s => s.Status));
        Assert.Equal([Sha("/cle=" + Secret + " /s"), Sha("/s " + Secret), Sha(Secret)], Calls(sandbox));
        Assert.Empty(sandbox.FilesContaining(Secret));
        Assert.DoesNotContain(Secret, run.StandardOutput + run.StandardError);
        Assert.False(Directory.Exists(sandbox.Payload("Scripts", "Secrets")));
    }

    [Fact]
    public void SecretArguments_MsiHasNoWindowsInstallerLogAndMasksTheCommandLine()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            p =>
            {
                p.PostSetup.Software.Add(new SoftwareItem { Name = "Secret", Kind = SoftwareKind.Msi, Source = @"D:\Installers\app.msi", Arguments = "SERVER=srv", SecretArguments = SecretValue.FromPlain("TOKEN=" + Secret) });
                p.PostSetup.Software.Add(new SoftwareItem { Name = "Clair", Kind = SoftwareKind.Msi, Source = @"D:\Installers\app.msi", Arguments = "SERVER=srv" });
                p.PostSetup.Software.Add(new SoftwareItem { Name = "Reglages", Kind = SoftwareKind.Registry, Source = @"D:\Installers\r.reg", RegistryView = RegistryBitness.Bits32 });
                p.PostSetup.Scripts.Add(new ScriptItem { Name = "Cles", Kind = ScriptKind.Registry, Content = "[HKEY_LOCAL_MACHINE\\SOFTWARE\\Contoso]\n\"A\"=\"é\"" });
            },
            [],
            """
            function Invoke-NtlikeProcess {
                param($FilePath, $ArgumentList, $WorkingDirectory, $SuccessExitCodes, $RetryExitCodes, $TimeoutMinutes, [switch]$NoThrow, [switch]$SensitiveArguments)
                $line = ('{0} {1}' -f ($FilePath -split '[\\/]')[-1], $ArgumentList).Replace($TestRoot, 'R').Replace('\', '/')
                Write-NtlikeLog -Message ('PROCESSUS masqué={0} secret={1} {2}' -f [bool]$SensitiveArguments, $line.Contains('TOKEN='), ($line -replace 'TOKEN=\S+', '***'))
                return 0
            }
            """);
        sandbox.Write(@"Software\01-secret\app.msi", "x");
        sandbox.Write(@"Software\02-clair\app.msi", "x");
        sandbox.Write(@"Software\03-reglages\r.reg", "x");
        Assert.Equal([0xFF, 0xFE], File.ReadAllBytes(sandbox.Payload("Scripts", "Custom", "01-cles.reg")).Take(2));
        Assert.StartsWith("Windows Registry Editor Version 5.00\r\n\r\n[HKEY_LOCAL_MACHINE\\SOFTWARE\\Contoso]\r\n", File.ReadAllText(sandbox.Payload("Scripts", "Custom", "01-cles.reg")), StringComparison.Ordinal);

        sandbox.Run();

        var calls = sandbox.Log().Split("\r\n").Where(l => l.Contains("PROCESSUS", StringComparison.Ordinal)).Select(l => l[(l.IndexOf("PROCESSUS", StringComparison.Ordinal) + 10)..]).ToList();
        Assert.Equal(
            [
                "masqué=True secret=True msiexec.exe /i \"R/payload/Software/01-secret/app.msi\" /qn /norestart ALLUSERS=1 SERVER=srv ***",
                "masqué=False secret=False msiexec.exe /i \"R/payload/Software/02-clair/app.msi\" /qn /norestart /l*v \"R/logs/msi-02-clair.log\" ALLUSERS=1 SERVER=srv",
                "masqué=False secret=False reg.exe import \"R/payload/Software/03-reglages/r.reg\" /reg:32",
                "masqué=False secret=False reg.exe import \"R/payload/Scripts/Custom/01-cles.reg\" /reg:64",
            ],
            calls);
        Assert.All(sandbox.Steps(), s => Assert.Equal("Succeeded", s.Status));
        Assert.Empty(sandbox.FilesContaining(Secret));
    }

    [Fact]
    public void EmbeddedPackage_RunsWithoutWingetAndFallsBackWhenAbsent()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            p =>
            {
                p.PostSetup.Software.Add(With(Winget("App", "Contoso.App"), i => (i.Embed, i.SecretArguments) = (true, SecretValue.FromPlain("KEY=" + Secret))));
                p.PostSetup.Software.Add(With(Winget("Absent", "Contoso.Absent"), i => i.Embed = true));
            },
            [],
            """
            function Install-NtlikeWingetPackage { param($Item) Write-NtlikeLog -Message ('WINGET ' + $Item.PackageId) }
            function Invoke-NtlikeProcess {
                param($FilePath, $ArgumentList, $WorkingDirectory, $SuccessExitCodes, $RetryExitCodes, $TimeoutMinutes, [switch]$NoThrow, [switch]$SensitiveArguments)
                $line = ('{0} {1}' -f ($FilePath -split '[\\/]')[-1], $ArgumentList).Replace($TestRoot, 'R').Replace('\', '/')
                Write-NtlikeLog -Message ('PROCESSUS {0} [{1}] masqué={2}' -f ($line -replace 'KEY=\S+', '***'), ($SuccessExitCodes -join ','), [bool]$SensitiveArguments)
                if ($FilePath -like '*app.exe') { return 77 }
                return 0
            }
            """);
        sandbox.Write(@"Software\01-app\Dependencies\vc.msi", "x");
        sandbox.Write(@"Software\01-app\app.exe", "app");
        sandbox.Write(
            @"Software\01-app\ntlike-package.json",
            """{"id":"Contoso.App","version":"2.1","installers":[{"file":"Dependencies\\vc.msi","kind":"Msi","arguments":"A=1","successExitCodes":[],"rebootExitCodes":[],"sha256":null,"main":false},{"file":"app.exe","kind":"Exe","arguments":"/S","successExitCodes":[12],"rebootExitCodes":[77],"sha256":"""
                + "\"" + Sha("app") + "\",\"main\":true}]}");

        var run = sandbox.Run();

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        var log = sandbox.Log();
        Assert.Contains("PROCESSUS msiexec.exe /i \"R/payload/Software/01-app/Dependencies/vc.msi\" /qn /norestart /l*v \"R/logs/msi-01-app-vc.log\" ALLUSERS=1 A=1 [0,3010,1641] masqué=False", log);
        Assert.Contains("PROCESSUS app.exe /S *** [0,3010,1641,12,77] masqué=True", log);
        Assert.Contains("Redémarrage demandé : App a renvoyé 77", log);
        Assert.Contains("WINGET Contoso.Absent", log);
        Assert.DoesNotContain("WINGET Contoso.App", log);
        Assert.Empty(sandbox.FilesContaining(Secret));
    }

    [Theory]
    [InlineData("missing", "Installateur introuvable")]
    [InlineData("empty", "Installateur vide")]
    [InlineData("changed", "Empreinte SHA-256 incorrecte")]
    [InlineData("dependency-only", "installateur principal")]
    [InlineData("other-package", "Contoso.Other")]
    [InlineData("unknown-type", "Type d'installateur")]
    [InlineData("invalid-path", "Chemin d'installateur")]
    public void EmbeddedPackage_ChecksAllFilesBeforeRunningAnyDependency(string problem, string expected)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            p => p.PostSetup.Software.Add(With(Winget("App", "Contoso.App"), i => i.Embed = true)),
            [],
            """
            function Install-NtlikeWingetPackage { Write-NtlikeLog -Message 'APPEL WINGET' }
            function Invoke-NtlikeProcess { Write-NtlikeLog -Message 'APPEL INSTALLATEUR'; return 0 }
            """);
        sandbox.Write(@"Software\01-app\dep.exe", "dep");
        if (problem != "missing")
        {
            sandbox.Write(@"Software\01-app\app.exe", problem == "empty" ? "" : "app");
        }

        var id = problem == "other-package" ? "Contoso.Other" : "Contoso.App";
        var kind = problem == "unknown-type" ? "Other" : "Exe";
        var file = problem == "invalid-path" ? "../01-app/app.exe" : "app.exe";
        var hash = Sha(problem == "changed" ? "previous" : "app");
        var main = problem == "dependency-only" ? "false" : "true";
        sandbox.Write(
            @"Software\01-app\ntlike-package.json",
            $$"""
            {"id":"{{id}}","version":"1","installers":[
                {"file":"dep.exe","kind":"Exe","arguments":"","successExitCodes":[],"rebootExitCodes":[],"main":false},
                {"file":"{{file}}","kind":"{{kind}}","arguments":"","successExitCodes":[],"rebootExitCodes":[],"sha256":"{{hash}}","main":{{main}}}
            ]}
            """);

        var run = sandbox.Run();

        Assert.True(run.ExitCode == 1, run.StandardOutput + run.StandardError);
        Assert.Equal("Failed", sandbox.Steps()[0].Status);
        var log = sandbox.Log();
        Assert.DoesNotContain("APPEL INSTALLATEUR", log);
        Assert.DoesNotContain("APPEL WINGET", log);
        Assert.Contains(expected, log);
    }

    [Fact]
    public void DeferredItem_KeepsItsSecretUntilItIsInstalled()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            p =>
            {
                p.PostSetup.Software.Add(With(Winget("App", "Contoso.App"), i => i.SecretArguments = SecretValue.FromPlain(Secret)));
                p.PostSetup.Software.Add(With(Winget("Présent", "Contoso.Present"), i => i.Detection = new SoftwareDetection { Kind = DetectionKind.File, Path = "%ProgramData%/present.txt" }));
                p.PostSetup.Scripts.Add(new ScriptItem { Name = "Autre", Content = "exit 0", SecretArguments = SecretValue.FromPlain("autre-" + Secret) });
            },
            [],
            """
            function Register-NtlikeDeferredTask { }
            function Unregister-NtlikeDeferredTask { Write-NtlikeLog -Message 'TACHE SUPPRIMEE' }
            function Test-NtlikeLogonSince { return $true }
            function Wait-NtlikeNetwork { return $true }
            function Install-NtlikeWingetPackage {
                param($Item)
                if ($script:NtlikeContext -eq 'System') { Request-NtlikeDeferral -Item $Item -Reason 'winget absent'; return }
                Write-NtlikeLog -Message ('REÇU {0}' -f (Get-NtlikeItemArguments -Item $Item).Length)
            }
            """);

        sandbox.Run();

        Assert.Equal(["Deferred", "Deferred", "Succeeded"], sandbox.Steps().Take(3).Select(s => s.Status));
        Assert.EndsWith("Software-01-app.txt", Assert.Single(sandbox.FilesContaining(Secret)), StringComparison.Ordinal);

        Directory.CreateDirectory(Path.Combine(sandbox.Root, "programdata"));
        File.WriteAllText(Path.Combine(sandbox.Root, "programdata", "present.txt"), "x");
        var run = sandbox.Run(PostSetupPaths.DeferredScriptName);

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        var log = sandbox.Log("Deferred");
        Assert.Contains("REÇU " + Secret.Length, log);
        Assert.Contains("Ignoré : le logiciel est déjà présent.", log);
        Assert.Contains("TACHE SUPPRIMEE", log);
        Assert.Empty(sandbox.FilesContaining(Secret));
        Assert.False(Directory.Exists(sandbox.Payload("Scripts", "Secrets")));
    }

    [Fact]
    public void RestartAfter_ResumesInOrderWithTheSameLogAndCleansUpOnlyAtTheEnd()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            p =>
            {
                p.PostSetup.Software.Add(Installer("Premier"));
                p.PostSetup.Software.Add(With(Installer("Pilote"), i => i.RestartAfter = RestartBehavior.Always));
                p.PostSetup.Software.Add(With(Installer("Correctif"), i => i.RestartAfter = RestartBehavior.WhenRequested));
                p.PostSetup.Software.Add(With(Installer("Sans demande"), i => i.RestartAfter = RestartBehavior.WhenRequested));
                p.PostSetup.Software.Add(With(Installer("Dernier"), i => i.SecretArguments = SecretValue.FromPlain(Secret)));
                p.PostSetup.Scripts.Add(new ScriptItem { Name = "Réglages", Content = "exit 1641", RestartAfter = RestartBehavior.WhenRequested });
                p.PostSetup.Scripts.Add(new ScriptItem { Name = "Fin", Content = "Write-Output 'marqueur-fin'" });
            },
            [("premier", Record), ("pilote", Record), ("correctif", Record + "exit 3010"), ("sans-demande", Record), ("dernier", "if ($args.Count -ne 1) { exit 6 }")]);

        var first = sandbox.Run();

        Assert.True(first.ExitCode == 0, first.StandardOutput + first.StandardError);
        Assert.Equal(1, sandbox.Restarts);
        Assert.True(sandbox.ResumeRegistered());
        Assert.True(sandbox.Result().GetProperty("restartPending").GetBoolean());
        Assert.Equal(2, sandbox.Steps().Count);
        Assert.True(File.Exists(sandbox.Payload("State", "PostSetup.resume.json")));
        Assert.True(File.Exists(sandbox.Payload("Scripts", "PostSetup.ps1")));
        Assert.Single(sandbox.FilesContaining(Secret));

        sandbox.Run(resume: true);
        Assert.Equal(2, sandbox.Restarts);
        sandbox.Run(resume: true);
        Assert.Equal(3, sandbox.Restarts);
        var last = sandbox.Run(resume: true);

        Assert.True(last.ExitCode == 0, last.StandardOutput + last.StandardError);
        Assert.Equal(3, sandbox.Restarts);
        Assert.Equal(["premier.ps1", "pilote.ps1", "correctif.ps1", "sans-demande.ps1"], Calls(sandbox).Select(c => c.Split('|')[0]));
        Assert.Equal(
            [
                "Logiciel 01 : Premier", "Logiciel 02 : Pilote", "Logiciel 03 : Correctif", "Logiciel 04 : Sans demande", "Logiciel 05 : Dernier",
                "Script 01 : Réglages", "Script 02 : Fin", "Suppression de la charge utile", "Redémarrage",
            ],
            sandbox.Steps().Select(s => s.Name));
        Assert.All(sandbox.Steps(), s => Assert.Equal("Succeeded", s.Status));
        var result = sandbox.Result();
        Assert.False(result.GetProperty("restartPending").GetBoolean());
        Assert.Equal(3, result.GetProperty("restarts").GetInt32());
        // Les redémarrages demandés ont eu lieu : plus rien à demander à la fin.
        Assert.False(result.GetProperty("rebootRequested").GetBoolean());
        Assert.Contains("Reprise après redémarrage (3 sur 10) : 6 étape(s) déjà terminée(s).", sandbox.Log());
        Assert.True(IndexOf(sandbox.Log(), "Redémarrage intermédiaire 1 sur 10 après « Logiciel 02 : Pilote »") < IndexOf(sandbox.Log(), ">>> Logiciel 03 : Correctif"));
        Assert.False(sandbox.ResumeRegistered());
        Assert.False(File.Exists(sandbox.Payload("State", "PostSetup.resume.json")));
        Assert.False(File.Exists(sandbox.Payload("Scripts", "PostSetup.ps1")));
        Assert.Empty(sandbox.FilesContaining(Secret));
    }

    [Fact]
    public void RestartAfter_StopsAtTheMaximumAndRestartsAtTheEnd()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            p =>
            {
                p.PostSetup.MaximumRestarts = 2;
                foreach (var name in new[] { "un", "deux", "trois", "quatre" })
                {
                    p.PostSetup.Software.Add(With(Installer(name), i => i.RestartAfter = RestartBehavior.WhenRequested));
                }
            },
            [("un", Record + "exit 3010"), ("deux", Record + "exit 3010"), ("trois", Record + "exit 3010"), ("quatre", Record + "exit 1641")]);

        var runs = sandbox.RunWithRestarts();

        Assert.Equal(3, runs.Count);
        Assert.Equal(4, Calls(sandbox).Count);
        Assert.All(sandbox.Steps(), s => Assert.Equal("Succeeded", s.Status));
        Assert.True(sandbox.Result().GetProperty("rebootRequested").GetBoolean());
        Assert.Equal(1, Occurrences(sandbox.Log(), "Nombre maximal de redémarrages atteint (2)"));
        Assert.False(sandbox.ResumeRegistered());
    }

    [Fact]
    public void RestartAfter_FailedOrSkippedItemDoesNotRestart()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            p =>
            {
                p.PostSetup.Software.Add(With(Installer("Raté"), i => i.RestartAfter = RestartBehavior.Always));
                p.PostSetup.Software.Add(With(Installer("Exclu"), i => (i.RestartAfter, i.Conditions) = (RestartBehavior.Always, new DeploymentConditions { MinimumBuild = 30000 })));
                p.PostSetup.Software.Add(Installer("Suivant"));
            },
            [("rate", "exit 5"), ("exclu", Record), ("suivant", Record)],
            Computer);

        sandbox.Run();

        Assert.Equal(["Failed", "Skipped", "Succeeded"], sandbox.Steps().Take(3).Select(s => s.Status));
        Assert.Equal(0, sandbox.Restarts);
        Assert.False(sandbox.ResumeRegistered());
        Assert.False(File.Exists(sandbox.Payload("State", "PostSetup.resume.json")));
    }

    [Theory]
    [InlineData("attendu", "Succeeded", "elle est considérée comme terminée")]
    [InlineData("detecte", "Succeeded", "le logiciel est détecté")]
    [InlineData("non-detecte", "Failed", "interrompue par un redémarrage, et logiciel non détecté")]
    [InlineData("inattendu", "Failed", "interrompue par un redémarrage de l'ordinateur")]
    public void InstallerThatRestartsByItself_IsNotRunAgain(string scenario, string expected, string message)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        const string crash = Record + "[System.IO.File]::WriteAllText((Join-Path $env:ProgramData 'brutal.txt'), 'x')\r\n" + Crash;
        var item = Installer("Brutal");
        item.RestartAfter = scenario == "inattendu" ? RestartBehavior.AtEnd : RestartBehavior.WhenRequested;
        if (scenario is "detecte" or "non-detecte")
        {
            item.Detection = new SoftwareDetection { Kind = DetectionKind.File, Path = scenario == "detecte" ? "%ProgramData%/brutal.txt" : "%ProgramData%/absent.txt" };
        }

        using var sandbox = Create(
            p =>
            {
                p.PostSetup.Software.Add(Installer("Premier"));
                p.PostSetup.Software.Add(item);
                p.PostSetup.Software.Add(Installer("Suivant"));
            },
            [("premier", Record), ("brutal", crash), ("suivant", Record)],
            CrashTarget);
        sandbox.Run();
        Assert.False(File.Exists(Path.Combine(sandbox.Logs, "PostSetup.result.json")));
        Assert.True(sandbox.ResumeRegistered());

        var run = sandbox.Run(resume: true);

        Assert.Equal(["Succeeded", expected, "Succeeded"], sandbox.Steps().Take(3).Select(s => s.Status));
        Assert.Equal(["premier.ps1", "brutal.ps1", "suivant.ps1"], Calls(sandbox).Select(c => c.Split('|')[0]));
        Assert.Contains(message, sandbox.Log());
        Assert.Equal(1, sandbox.Result().GetProperty("restarts").GetInt32());
        Assert.False(sandbox.ResumeRegistered());
        Assert.True(run.ExitCode == (expected == "Failed" ? 1 : 0), run.StandardOutput + run.StandardError);
    }

    /// <summary>
    /// Une coupure de courant, ou un redémarrage venu d'ailleurs, pendant un installateur ordinaire : il recommence une fois, et rien
    /// de la suite n'est perdu.
    /// </summary>
    [Theory]
    [InlineData("Test-NtlikePowerLost", 1, "Succeeded")]
    [InlineData("Test-NtlikePowerLost", 2, "Failed")]
    [InlineData("Test-NtlikeOtherRestart", 1, "Succeeded")]
    [InlineData("Test-NtlikeOtherRestart", 2, "Failed")]
    public void PowerCut_StartsTheStepAgainOnceAndFinishesThePhase(string cause, int cuts, string expected)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var cut = Record + "if (@([System.IO.File]::ReadAllLines((Join-Path $env:ProgramData 'calls.txt')) -like 'coupe.ps1*').Count -le " + cuts + ") {\r\n" + Crash + "\r\n}";
        using var sandbox = Create(
            p =>
            {
                p.PostSetup.MaximumRestarts = 0;
                p.PostSetup.Software.Add(Installer("Premier"));
                p.PostSetup.Software.Add(Installer("Coupe"));
                p.PostSetup.Software.Add(With(Installer("Secret"), i => i.SecretArguments = SecretValue.FromPlain(Secret)));
            },
            [("premier", Record), ("coupe", cut), ("secret", "if ($args.Count -ne 1) { exit 6 }")],
            CrashTarget + "\nfunction " + cause + " { param([datetime]$Since) return $true }");
        for (var i = 0; i < cuts; i++)
        {
            sandbox.Run(resume: i > 0);
            Assert.True(sandbox.ResumeRegistered());
            Assert.Single(sandbox.FilesContaining(Secret));
        }

        var last = sandbox.Run(resume: true);

        Assert.Equal(["Succeeded", expected, "Succeeded"], sandbox.Steps().Take(3).Select(s => s.Status));
        Assert.Equal(["premier.ps1", "coupe.ps1", "coupe.ps1"], Calls(sandbox).Select(c => c.Split('|')[0]));
        Assert.True(last.ExitCode == (expected == "Failed" ? 1 : 0), last.StandardOutput + last.StandardError);
        Assert.False(sandbox.ResumeRegistered());
        Assert.False(File.Exists(sandbox.Payload("State", "PostSetup.resume.json")));
        Assert.Empty(sandbox.FilesContaining(Secret));
    }

    /// <summary>
    /// <c>Move-Item -Force</c> efface l'avancement précédent, puis renomme le nouveau : une coupure entre les deux ne laisse que le nouveau,
    /// déjà entier, et la phase reprend là où elle était.
    /// </summary>
    [Fact]
    public void PowerCut_WhileTheProgressIsReplacedLosesNothing()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var cut = Record + "if (@([System.IO.File]::ReadAllLines((Join-Path $env:ProgramData 'calls.txt')) -like 'coupe.ps1*').Count -eq 1) {\r\n" + Crash + "\r\n}";
        using var sandbox = Create(
            p =>
            {
                p.PostSetup.Software.Add(Installer("Premier"));
                p.PostSetup.Software.Add(Installer("Coupe"));
                p.PostSetup.Software.Add(Installer("Suivant"));
            },
            [("premier", Record), ("coupe", cut), ("suivant", Record)],
            CrashTarget + "\nfunction Test-NtlikePowerLost { param([datetime]$Since) return $true }");
        sandbox.Run();
        var progress = sandbox.Payload("State", "PostSetup.resume.json");
        File.Move(progress, progress + ".new");

        sandbox.Run(resume: true);

        Assert.Equal(["Succeeded", "Succeeded", "Succeeded"], sandbox.Steps().Take(3).Select(s => s.Status));
        Assert.Equal(["premier.ps1", "coupe.ps1", "coupe.ps1", "suivant.ps1"], Calls(sandbox).Select(c => c.Split('|')[0]));
        Assert.False(sandbox.ResumeRegistered());
        Assert.False(File.Exists(progress) || File.Exists(progress + ".new"));
    }

    /// <summary>
    /// Une coupure dans les secondes qui suivent un enregistrement peut annuler le renommage : le précédent et le nouveau restent côte à côte.
    /// Le nouveau est suivi s'il est entier, et l'étape qu'il dit finie n'est pas refaite ; sinon, le précédent.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PowerCut_JustAfterARecordKeepsTheNewestWholeOne(bool whole)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var cut = Record + "if (@([System.IO.File]::ReadAllLines((Join-Path $env:ProgramData 'calls.txt')) -like 'coupe.ps1*').Count -eq 1) {\r\n" + Crash + "\r\n}";
        using var sandbox = Create(
            p =>
            {
                p.PostSetup.Software.Add(Installer("Premier"));
                p.PostSetup.Software.Add(Installer("Coupe"));
                p.PostSetup.Software.Add(Installer("Suivant"));
            },
            [("premier", Record), ("coupe", cut), ("suivant", Record)],
            CrashTarget + "\nfunction Test-NtlikePowerLost { param([datetime]$Since) return $true }");
        sandbox.Run();
        var progress = sandbox.Payload("State", "PostSetup.resume.json");
        var latest = File.ReadAllText(progress);
        if (whole)
        {
            // L'enregistrement précédent : la première étape y est encore en cours.
            var previous = JsonNode.Parse(latest)!;
            previous["Running"] = 1;
            previous["Steps"] = new JsonArray();
            File.WriteAllText(progress, previous.ToJsonString());
        }

        File.WriteAllText(progress + ".new", whole ? latest : latest[..(latest.Length / 2)]);

        sandbox.Run(resume: true);

        Assert.Equal(["premier.ps1", "coupe.ps1", "coupe.ps1", "suivant.ps1"], Calls(sandbox).Select(c => c.Split('|')[0]));
        Assert.Equal(["Succeeded", "Succeeded", "Succeeded"], sandbox.Steps().Take(3).Select(s => s.Status));
        Assert.False(File.Exists(progress) || File.Exists(progress + ".new"));
    }

    /// <summary>Une coupure pendant le tout premier enregistrement : rien n'avait commencé, la phase part du début.</summary>
    [Fact]
    public void PowerCut_DuringTheFirstRecordStartsFromTheBeginning()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(p => p.PostSetup.Software.Add(Installer("Premier")), [("premier", Record)]);
        var progress = sandbox.Payload("State", "PostSetup.resume.json");
        Directory.CreateDirectory(Path.GetDirectoryName(progress)!);
        File.WriteAllText(progress + ".new", "{ \"Build\":");

        sandbox.Run();

        Assert.Equal("Succeeded", sandbox.Steps()[0].Status);
        Assert.Single(Calls(sandbox));
        Assert.False(File.Exists(progress) || File.Exists(progress + ".new"));
    }

    /// <summary>Une étape de NTLike coupée par un redémarrage recommence, même sans arrêt brutal constaté par Windows.</summary>
    [Fact]
    public void InterruptedHook_StartsAgain()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var context = Context(NewPreset(p =>
        {
            p.PostSetup.WaitForNetwork = false;
            p.PostSetup.CleanupAnswerFiles = false;
            p.PostSetup.RebootWhenDone = false;
            p.PostSetup.Software.Add(Installer("Suivant"));
        }));
        context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
        {
            Label = "Jonction au domaine",
            Stage = PostSetupHookStage.Early,
            ContainsSecret = true,
            PowerShell = "$jeton = '" + Secret + "'\n$trace = Join-Path $env:ProgramData 'jonction.txt'\n$premier = -not (Test-Path -LiteralPath $trace)\n[System.IO.File]::AppendAllText($trace, \"essai`n\")\nif ($premier) { [Environment]::Exit(9) }",
        });
        using var sandbox = new PostSetupSandbox(context, CrashTarget);
        sandbox.Write(@"Software\01-suivant\suivant.ps1", Record, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        Assert.Equal(9, sandbox.Run().ExitCode);
        Assert.True(sandbox.ResumeRegistered());
        var last = sandbox.Run(resume: true);

        Assert.True(last.ExitCode == 0, last.StandardOutput + last.StandardError);
        Assert.Equal(2, File.ReadAllLines(Path.Combine(sandbox.Root, "programdata", "jonction.txt")).Length);
        Assert.Equal(["Succeeded", "Succeeded"], sandbox.Steps().Take(2).Select(s => s.Status));
        Assert.Contains("Jonction au domaine » : l'étape recommence.", sandbox.Log());
        Assert.Single(Calls(sandbox));
        Assert.Empty(sandbox.FilesContaining(Secret));
    }

    /// <summary>Tant que PostSetup.ps1 travaille, la tâche de report ne touche ni aux secrets, ni à elle-même.</summary>
    [Theory]
    [InlineData("reprise")]
    [InlineData("verrou")]
    [InlineData("redemarrage")]
    public void DeferredTask_LeavesUntilPostSetupIsFinished(string sign)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            p =>
            {
                p.PostSetup.Software.Add(Winget("App", "Contoso.App"));
                p.PostSetup.Software.Add(With(Installer("Agent"), i => i.SecretArguments = SecretValue.FromPlain(Secret)));
            },
            [("agent", Record)],
            sign == "verrou"
                ? "function Test-NtlikeMutexInUse { param([string]$Name) return ($Name -eq 'NTLike-PostSetup') }\nfunction Unregister-NtlikeDeferredTask { Write-NtlikeLog -Message 'TACHE SUPPRIMEE' }"
                : "function Unregister-NtlikeDeferredTask { Write-NtlikeLog -Message 'TACHE SUPPRIMEE' }");
        Directory.CreateDirectory(sandbox.Payload("State"));
        if (sign != "verrou")
        {
            File.WriteAllText(sign == "reprise" ? sandbox.Payload("State", "PostSetup.resume.json") : Path.Combine(sandbox.Root, "final-mark"), sign == "reprise" ? "{}" : "0");
        }

        var run = sandbox.Run(PostSetupPaths.DeferredScriptName);

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        Assert.Contains("La phase SetupComplete n'est pas terminée", sandbox.Log("Deferred"));
        Assert.DoesNotContain("TACHE SUPPRIMEE", sandbox.Log("Deferred"));
        Assert.Single(sandbox.FilesContaining(Secret));
        Assert.False(File.Exists(sandbox.Payload("State", "Deferred.json")));
    }

    /// <summary>
    /// Un script lancé une seconde fois pendant qu'il travaille (SetupComplete.cmd et la tâche de reprise, RunOnce et la tâche de reprise)
    /// quitte aussitôt : ni secrets, ni ouverture automatique, ni résultat touchés.
    /// </summary>
    [Theory]
    [InlineData(PostSetupPhase.SetupComplete)]
    [InlineData(PostSetupPhase.FirstLogon)]
    public void SecondInstance_LeavesTheFirstAlone(PostSetupPhase phase)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var script = phase == PostSetupPhase.FirstLogon ? PostSetupPaths.FirstLogonScriptName : PostSetupPaths.PostSetupScriptName;
        var name = Path.GetFileNameWithoutExtension(script);
        var twice = $$"""
            $root = Split-Path -Parent $env:ProgramData
            $script = Join-Path $root 'payload/Scripts/{{script}}'
            & (Get-Process -Id $PID).Path -NoLogo -NoProfile -File $script | Out-Null
            & (Get-Process -Id $PID).Path -NoLogo -NoProfile -File $script -Resume | Out-Null
            Copy-Item -LiteralPath (Join-Path $root 'winlogon') -Destination (Join-Path $root 'winlogon-vu') -Recurse
            [System.IO.File]::WriteAllText((Join-Path $root 'resultat-vu'), (Test-Path -LiteralPath (Join-Path $root 'logs/{{name}}.result.json')))

            """;
        using var sandbox = Create(
            p =>
            {
                p.PostSetup.Software.Add(With(Installer("Un"), i => (i.Phase, i.RestartAfter) = (phase, RestartBehavior.Always)));
                p.PostSetup.Software.Add(With(Installer("Deux"), i => (i.Phase, i.SecretArguments) = (phase, SecretValue.FromPlain(Secret))));
            },
            [("un", twice + Record), ("deux", Record)],
            """
            function Test-NtlikeElevated { return $true }
            function Get-NtlikeCurrentUser { return 'PC-01\Testeur' }
            """);
        sandbox.SetWinlogon("AutoAdminLogon", "1");
        sandbox.SetWinlogon("DefaultUserName", "Testeur");
        sandbox.SetWinlogon("DefaultPassword", "mot de passe");
        sandbox.SetWinlogon("AutoLogonCount", "0");

        var runs = sandbox.RunWithRestarts(script);

        Assert.Equal(2, runs.Count);
        Assert.True(runs[^1].ExitCode == 0, runs[^1].StandardOutput + runs[^1].StandardError);
        Assert.Equal(2, sandbox.Log(name).Split(script + " est déjà en cours : rien à faire.").Length - 1);
        Assert.Equal(["un.ps1", "deux.ps1"], Calls(sandbox).Select(c => c.Split('|')[0]));
        Assert.Contains(Secret, Calls(sandbox)[1]);
        Assert.Equal("False", File.ReadAllText(Path.Combine(sandbox.Root, "resultat-vu")));
        string Seen(string value) => File.ReadAllText(Path.Combine(sandbox.Root, "winlogon-vu", value));
        Assert.Equal(("1", "mot de passe"), (Seen("AutoAdminLogon"), Seen("DefaultPassword")));
        Assert.All(sandbox.Steps(name), s => Assert.Equal("Succeeded", s.Status));
    }

    [Fact]
    public void Resume_WithoutProgressDoesNothing()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(p => p.PostSetup.Software.Add(With(Installer("Un"), i => i.RestartAfter = RestartBehavior.Always)), [("un", Record)]);

        var run = sandbox.Run(resume: true);

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        Assert.Empty(Calls(sandbox));
        Assert.Contains("aucun avancement n'est enregistré", sandbox.Log());
        Assert.False(File.Exists(Path.Combine(sandbox.Logs, "PostSetup.result.json")));
    }

    [Fact]
    public void FirstLogon_WaitsForPostSetupAndResumesAfterItsOwnRestarts()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            p =>
            {
                p.PostSetup.Software.Add(With(Installer("Machine"), i => i.RestartAfter = RestartBehavior.Always));
                p.PostSetup.Software.Add(With(Installer("Session"), i => (i.Phase, i.RestartAfter) = (PostSetupPhase.FirstLogon, RestartBehavior.Always)));
                p.PostSetup.Software.Add(With(Installer("Apres"), i => (i.Phase, i.SecretArguments) = (PostSetupPhase.FirstLogon, SecretValue.FromPlain(Secret))));
            },
            [("machine", Record), ("session", Record), ("apres", "exit 0")],
            """
            function Test-NtlikeElevated { return $true }
            function Start-Sleep {
                param($Seconds, $Milliseconds)
                # PostSetup.ps1 se termine pendant l'attente.
                if ($script:NtlikeScriptName -eq 'FirstLogon') { Remove-Item -LiteralPath (Get-NtlikeProgressPath -Name 'PostSetup') -ErrorAction SilentlyContinue }
            }
            """);
        sandbox.Run();
        Assert.Equal(1, sandbox.Restarts);

        var runs = sandbox.RunWithRestarts(PostSetupPaths.FirstLogonScriptName);

        Assert.Equal(2, runs.Count);
        Assert.True(runs[^1].ExitCode == 0, runs[^1].StandardOutput + runs[^1].StandardError);
        Assert.Equal(["machine.ps1", "session.ps1"], Calls(sandbox).Select(c => c.Split('|')[0]));
        var log = sandbox.Log("FirstLogon");
        Assert.True(IndexOf(log, "La phase SetupComplete est terminée.") < IndexOf(log, ">>> Logiciel 02 : Session"));
        Assert.All(sandbox.Steps("FirstLogon"), s => Assert.Equal("Succeeded", s.Status));
        Assert.False(sandbox.ResumeRegistered("FirstLogon"));
        Assert.Single(Directory.EnumerateFiles(sandbox.Root, "*FirstLogon.done", SearchOption.AllDirectories));
        Assert.Empty(sandbox.FilesContaining(Secret));

        // Une fois, à la fin de la phase, verrou rendu : la tâche supprime aussitôt les copies du fichier de réponses.
        Assert.Equal([false], sandbox.DeferredStarts);
    }

    /// <summary>
    /// Le premier lancement confie la phase à sa tâche planifiée et rend la main : Windows peut exécuter les autres commandes de la
    /// première session, que le redémarrage de la phase ferait perdre. Un second lancement pendant la phase ne recommence rien.
    /// </summary>
    [Fact]
    public void FirstLogon_IsHandedOverToItsScheduledTask()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        // L'installateur attend le départ du lanceur : sans relais, le lanceur attendrait l'installateur.
        const string waits = "$lanceur = [int][System.IO.File]::ReadAllText((Join-Path (Split-Path -Parent $env:ProgramData) 'lanceur.txt'))\r\n"
            + "for ($i = 0; ($i -lt 600) -and (Get-Process -Id $lanceur -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 100 }\r\n"
            + "if (Get-Process -Id $lanceur -ErrorAction SilentlyContinue) { exit 7 }\r\n";
        // Le suivant attend la fin du second lancement.
        const string waitsForTest = "$suite = Join-Path (Split-Path -Parent $env:ProgramData) 'suite.txt'\r\n"
            + "for ($i = 0; ($i -lt 600) -and -not [System.IO.File]::Exists($suite); $i++) { Start-Sleep -Milliseconds 100 }\r\n";
        using var sandbox = Create(
            p =>
            {
                p.PostSetup.Software.Add(With(Installer("Session"), i => i.Phase = PostSetupPhase.FirstLogon));
                p.PostSetup.Software.Add(With(Installer("Ensuite"), i => i.Phase = PostSetupPhase.FirstLogon));
            },
            [("session", waits + Record), ("ensuite", waitsForTest + Record)],
            HandOver + """

            function Start-ScheduledTask {
                [CmdletBinding()] param($TaskName, $TaskPath)
                [System.IO.File]::AppendAllText((Join-Path $TestRoot 'taches.txt'), $TaskPath + $TaskName + "`n")
                [System.IO.File]::WriteAllText((Join-Path $TestRoot 'lanceur.txt'), [string]$PID)
                $pwsh = (Get-Process -Id $PID).Path
                $script = Join-Path $NtlikeRoot 'Scripts/FirstLogon.ps1'
                # Sortie détachée de celle du lanceur, comme pour une vraie tâche.
                if ($env:OS -eq 'Windows_NT') { Start-Process -FilePath $pwsh -ArgumentList @('-NoLogo', '-NoProfile', '-File', ('"{0}"' -f $script), '-Resume') -WindowStyle Hidden }
                else { & /bin/sh -c ('"{0}" -NoLogo -NoProfile -File "{1}" -Resume >/dev/null 2>&1 &' -f $pwsh, $script) }
            }
            """);

        var first = sandbox.Run(PostSetupPaths.FirstLogonScriptName);
        Assert.True(first.ExitCode == 0, first.StandardOutput + first.StandardError);
        var second = sandbox.Run(PostSetupPaths.FirstLogonScriptName);
        Assert.True(second.ExitCode == 0, second.StandardOutput + second.StandardError);
        File.WriteAllText(Path.Combine(sandbox.Root, "suite.txt"), string.Empty);
        Assert.True(SpinWait.SpinUntil(() => sandbox.DeferredStarts.Count > 0, TimeSpan.FromSeconds(90)), sandbox.Log("FirstLogon"));

        Assert.Equal([@"\NTLike\FirstLogonResume"], File.ReadAllLines(Path.Combine(sandbox.Root, "taches.txt")));
        Assert.Equal(["session.ps1", "ensuite.ps1"], Calls(sandbox).Select(c => c.Split('|')[0]));
        Assert.All(sandbox.Steps("FirstLogon"), s => Assert.Equal("Succeeded", s.Status));
        var log = sandbox.Log("FirstLogon");
        Assert.True(IndexOf(log, "La tâche planifiée exécute la suite.") < IndexOf(log, ">>> Logiciel 02 : Ensuite"));
        Assert.True(IndexOf(log, "FirstLogon.ps1 est déjà en cours : rien à faire.") < IndexOf(log, "<<< Logiciel 02 : Ensuite"));
        Assert.DoesNotContain("Reprise après redémarrage (", log);
        Assert.DoesNotContain("[AVERTISSEMENT]", log);
        Assert.Equal([false], sandbox.DeferredStarts);
        Assert.False(sandbox.ResumeRegistered("FirstLogon"));
    }

    /// <summary>Sans relais possible (tâche refusée ou qui ne démarre pas, utilisateur standard), la phase s'exécute dans le script lancé par Windows.</summary>
    [Theory]
    [InlineData("throw 'refus'", true, "Tâche planifiée non démarrée (refus) : la phase continue sans elle.")]
    [InlineData("", true, "La tâche planifiée n'a pas démarré : la phase continue sans elle.")]
    [InlineData("", false, null)]
    public void FirstLogon_GoesOnWithoutItsScheduledTask(string start, bool elevated, string? warning)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            p => p.PostSetup.Software.Add(With(Installer("Session"), i => i.Phase = PostSetupPhase.FirstLogon)),
            [("session", Record)],
            HandOver.Replace("return $true }", elevated ? "return $true }" : "return $false }", StringComparison.Ordinal) + $$"""

            function Start-Sleep { param($Seconds, $Milliseconds) }
            function Start-ScheduledTask {
                [CmdletBinding()] param($TaskName, $TaskPath)
                [System.IO.File]::AppendAllText((Join-Path $TestRoot 'taches.txt'), "x`n")
                {{start}}
            }
            """);

        var run = sandbox.Run(PostSetupPaths.FirstLogonScriptName);

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        Assert.Equal(["session.ps1"], Calls(sandbox).Select(c => c.Split('|')[0]));
        Assert.Equal(elevated, File.Exists(Path.Combine(sandbox.Root, "taches.txt")));
        Assert.Equal(elevated ? [false] : [], sandbox.DeferredStarts);
        Assert.False(sandbox.ResumeRegistered("FirstLogon"));
        var warnings = sandbox.Log("FirstLogon").Split('\n').Where(l => l.Contains("[AVERTISSEMENT] ", StringComparison.Ordinal) && l.Contains("âche planifiée", StringComparison.Ordinal));
        Assert.Equal(warning is null ? [] : [warning], warnings.Select(l => l[(l.IndexOf("] ", StringComparison.Ordinal) + 2)..].TrimEnd()));
    }

    /// <summary>Vrai relais de FirstLogon.ps1 vers sa tâche (remplacé dans <see cref="PostSetupSandbox"/>), pour un administrateur.</summary>
    private static string HandOver
    {
        get
        {
            var restart = EmbeddedTemplates.ReadText("PostSetup/Restart.ps1");
            var start = restart.IndexOf("function Start-NtlikeResumeTask", StringComparison.Ordinal);
            return "function Test-NtlikeElevated { return $true }\r\n" + restart[start..restart.IndexOf("function Unregister-NtlikeResume", StringComparison.Ordinal)];
        }
    }

    /// <summary>
    /// Personne n'est devant le poste : malgré les redémarrages des deux phases, la session s'ouvre toute seule jusqu'à la fin de la
    /// première, puis le nombre d'ouvertures choisi est rendu. Le poste est renommé pendant l'installation.
    /// </summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(3, false)]
    public void AutoLogon_LastsUntilTheEndOfTheFirstSession(int logons, bool sessionOpensDuringPostSetup)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            p =>
            {
                p.Unattend.Enabled = true;
                p.Unattend.LocalAccounts.Add(new LocalAccount { Name = "Testeur", IsAdministrator = true, Password = SecretValue.FromPlain(Secret) });
                p.Unattend.AutoLogon = new AutoLogonOptions { Enabled = true, Username = "testeur", LogonCount = logons };
                p.PostSetup.Software.Add(With(Installer("Machine"), i => i.RestartAfter = RestartBehavior.Always));
                p.PostSetup.Software.Add(With(Installer("Encore"), i => i.RestartAfter = RestartBehavior.Always));
                p.PostSetup.Software.Add(With(Installer("Session"), i => (i.Phase, i.RestartAfter) = (PostSetupPhase.FirstLogon, RestartBehavior.Always)));
                p.PostSetup.Software.Add(With(Installer("Ensuite"), i => (i.Phase, i.RestartAfter) = (PostSetupPhase.FirstLogon, RestartBehavior.Always)));
                p.PostSetup.Software.Add(With(Installer("Fin"), i => i.Phase = PostSetupPhase.FirstLogon));
            },
            [("machine", Record), ("encore", Record), ("session", Record), ("ensuite", Record), ("fin", Record)],
            """
            $env:COMPUTERNAME = 'WIN-7Q2KD81LP0A'
            function Test-NtlikeElevated { return $true }
            function Get-NtlikeCurrentUser { if ($script:NtlikeContext -eq 'System') { return 'AUTORITE NT\Système' } return 'PC-01\Testeur' }
            function Get-NtlikeRegistryValue {
                param([string]$Key, $Name, [int]$View = 64)
                if ($Key -like '*\Control\ComputerName\ComputerName') { return @{ Exists = $true; Data = 'PC-01' } }
                return $null
            }
            """);

        // Pendant l'OOBE, Windows ouvre la session d'un compte à lui.
        sandbox.SetWinlogon("AutoAdminLogon", "1");
        sandbox.SetWinlogon("DefaultUserName", "defaultuser0");
        sandbox.Run();
        Assert.Equal((1, "defaultuser0", null), (sandbox.Restarts, sandbox.Winlogon("DefaultUserName"), sandbox.Winlogon("DefaultDomainName")));

        // À la fin de l'OOBE, Windows applique le fichier de réponses, avec une ouverture de plus que LogonCount.
        sandbox.SetWinlogon("DefaultUserName", "Testeur");
        sandbox.SetWinlogon("DefaultDomainName", "WIN-7Q2KD81LP0A");
        sandbox.SetWinlogon("DefaultPassword", Secret);
        sandbox.SetWinlogon("AutoLogonCount", (Math.Max(1, logons - 1) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (sessionOpensDuringPostSetup)
        {
            Assert.True(sandbox.OpenSession("WIN-7Q2KD81LP0A"));
            FirstCommand();
        }

        sandbox.Run(resume: true);
        Assert.Equal(2, sandbox.Restarts);
        Assert.True(sandbox.OpenSession("PC-01"));
        FirstCommand();
        sandbox.Run(resume: true);
        for (var restart = 3; restart <= 4; restart++)
        {
            sandbox.Run(PostSetupPaths.FirstLogonScriptName, resume: restart > 3);
            Assert.Equal(restart, sandbox.Restarts);
            Assert.True(sandbox.OpenSession("PC-01"), $"Session fermée après le redémarrage {restart}.");
        }

        var last = sandbox.Run(PostSetupPaths.FirstLogonScriptName, resume: true);

        Assert.True(last.ExitCode == 0, last.StandardOutput + last.StandardError);
        Assert.Equal(["machine.ps1", "encore.ps1", "session.ps1", "ensuite.ps1", "fin.ps1"], Calls(sandbox).Select(c => c.Split('|')[0]));
        Assert.Equal((logons - 1).ToString(System.Globalization.CultureInfo.InvariantCulture), sandbox.Winlogon("AutoLogonCount"));
        Assert.Null(sandbox.Winlogon(PostSetupPaths.AutoLogonValueName));
        Assert.Equal(logons > 1, sandbox.OpenSession("PC-01"));
        Assert.DoesNotContain("[AVERTISSEMENT]", string.Join('\n', sandbox.AllLogs()));
        Assert.All(sandbox.AllLogs(), log => Assert.DoesNotContain(Secret, log));
        if (logons == 1)
        {
            Assert.Null(sandbox.Winlogon("DefaultPassword"));
        }

        // Première commande de session du fichier de réponses, pour une seule ouverture.
        void FirstCommand()
        {
            if (logons == 1 && sandbox.Winlogon(PostSetupPaths.AutoLogonValueName) is null)
            {
                sandbox.SetWinlogon("AutoLogonCount", "0");
            }
        }
    }

    /// <summary>La première session s'ouvre pendant les 30 secondes du redémarrage final : rien n'y est commencé, tout est repris ensuite.</summary>
    [Theory]
    [InlineData(10)]
    [InlineData(0)]
    public void FirstLogon_LetsTheFinalRestartOfPostSetupHappenFirst(int maximumRestarts)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var maintenance = EmbeddedTemplates.ReadText("PostSetup/Maintenance.ps1");
        using var sandbox = Create(
            p =>
            {
                p.PostSetup.MaximumRestarts = maximumRestarts;
                p.PostSetup.Software.Add(Installer("Machine"));
                p.PostSetup.Software.Add(With(Installer("Session"), i => i.Phase = PostSetupPhase.FirstLogon));
            },
            [("machine", Record + "exit 3010"), ("session", Record)],
            maintenance[maintenance.IndexOf("function Invoke-NtlikeRestart", StringComparison.Ordinal)..]
                + """

                function Test-NtlikeElevated { return $true }
                function Start-Sleep { param($Seconds, $Milliseconds) if ($script:NtlikeScriptName -eq 'FirstLogon') { [Environment]::Exit(9) } }
                """);
        sandbox.Run();
        Assert.Equal(1, sandbox.Restarts);
        Assert.False(File.Exists(sandbox.Payload("State", "PostSetup.resume.json")));

        // L'horloge est remise à l'heure, puis l'ordinateur s'arrête pendant l'attente.
        File.SetLastWriteTimeUtc(sandbox.Payload("State", "PostSetup.restart"), DateTime.UtcNow.AddHours(-7));
        var interrupted = sandbox.Run(PostSetupPaths.FirstLogonScriptName);
        Assert.True(interrupted.ExitCode == 9, interrupted.StandardOutput + interrupted.StandardError);
        Assert.True(sandbox.ResumeRegistered("FirstLogon"));
        Assert.Equal(["machine.ps1"], Calls(sandbox).Select(c => c.Split('|')[0]));

        File.SetLastWriteTimeUtc(sandbox.Payload("State", "PostSetup.restart"), DateTime.UtcNow);
        sandbox.RestartWindows();
        var resumed = sandbox.Run(PostSetupPaths.FirstLogonScriptName, resume: true);

        Assert.True(resumed.ExitCode == 0, resumed.StandardOutput + resumed.StandardError);
        Assert.Equal(["machine.ps1", "session.ps1"], Calls(sandbox).Select(c => c.Split('|')[0]));
        Assert.All(sandbox.Steps("FirstLogon"), s => Assert.Equal("Succeeded", s.Status));
        Assert.False(sandbox.ResumeRegistered("FirstLogon"));
    }

    /// <summary>PostSetup.ps1 efface son avancement un instant avant de programmer son redémarrage final : son verrou, encore tenu, retient la première session.</summary>
    [Fact]
    public void FirstLogon_WaitsWhilePostSetupStillHoldsItsLock()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            p => p.PostSetup.Software.Add(With(Installer("Session"), i => i.Phase = PostSetupPhase.FirstLogon)),
            [("session", Record)],
            """
            function Test-NtlikeElevated { return $true }
            $script:TestWaits = 0
            function Test-NtlikeMutexInUse { param([string]$Name) return (($Name -eq 'NTLike-PostSetup') -and ($script:TestWaits -lt 2)) }
            function Start-Sleep {
                param($Seconds, $Milliseconds)
                $script:TestWaits++
                if ($script:TestWaits -eq 2) { Set-NtlikeRestartMark -Final }
                if ($script:TestWaits -eq 4) { [Environment]::Exit(9) }
            }
            """);
        Directory.CreateDirectory(sandbox.Payload("State"));

        var run = sandbox.Run(PostSetupPaths.FirstLogonScriptName);

        Assert.True(run.ExitCode == 9, run.StandardOutput + run.StandardError);
        Assert.Contains("Redémarrage final programmé", sandbox.Log("FirstLogon"));
        Assert.Empty(Calls(sandbox));
    }

    /// <summary>Un second lancement de FirstLogon.ps1, reprise comprise, dans les 30 secondes avant un redémarrage n'entame pas la suite.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FirstLogon_StartedAgainBeforeTheRestart_DoesNothing(bool resume)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            p =>
            {
                p.PostSetup.Software.Add(With(Installer("Un"), i => (i.Phase, i.RestartAfter) = (PostSetupPhase.FirstLogon, RestartBehavior.Always)));
                p.PostSetup.Software.Add(With(Installer("Deux"), i => i.Phase = PostSetupPhase.FirstLogon));
            },
            [("un", Record), ("deux", Record)],
            "function Test-NtlikeElevated { return $true }\nfunction Get-NtlikeUptime { return [Environment]::TickCount }");
        sandbox.Run(PostSetupPaths.FirstLogonScriptName);
        Assert.Equal(1, sandbox.Restarts);

        sandbox.Run(PostSetupPaths.FirstLogonScriptName, resume);

        Assert.Equal(["un.ps1"], Calls(sandbox).Select(c => c.Split('|')[0]));
        Assert.Contains("Redémarrage en cours", sandbox.Log("FirstLogon"));
        Assert.True(sandbox.ResumeRegistered("FirstLogon"));

        // L'ordinateur a redémarré : la clé volatile a disparu.
        sandbox.RestartWindows();
        sandbox.Run(PostSetupPaths.FirstLogonScriptName, resume: true);

        Assert.Equal(["un.ps1", "deux.ps1"], Calls(sandbox).Select(c => c.Split('|')[0]));
        Assert.False(sandbox.ResumeRegistered("FirstLogon"));
    }

    /// <summary>La phase SetupComplete, arrêtée sans redémarrage, ne reprend qu'au prochain démarrage : la première session ne l'attend pas des heures.</summary>
    [Fact]
    public void FirstLogon_DoesNotWaitForHoursWhenPostSetupIsStopped()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            p => p.PostSetup.Software.Add(With(Installer("Session"), i => i.Phase = PostSetupPhase.FirstLogon)),
            [("session", Record)],
            "function Test-NtlikeElevated { return $true }\nfunction Start-Sleep { param($Seconds, $Milliseconds) }");
        Directory.CreateDirectory(sandbox.Payload("State"));
        File.WriteAllText(sandbox.Payload("State", "PostSetup.resume.json"), "{}");

        var run = sandbox.Run(PostSetupPaths.FirstLogonScriptName);

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        Assert.Contains("La phase SetupComplete est arrêtée", sandbox.Log("FirstLogon"));
        Assert.Single(Calls(sandbox));
    }

    private static PostSetupSandbox Create(Action<Preset> configure, IReadOnlyList<(string Slug, string Code)> installers, string doubles = "")
    {
        var preset = NewPreset(p =>
        {
            p.PostSetup.WaitForNetwork = false;
            p.PostSetup.CleanupAnswerFiles = false;
            p.PostSetup.RebootWhenDone = false;
            configure(p);
        });
        var sandbox = new PostSetupSandbox(Context(preset), doubles);
        for (var i = 0; i < installers.Count; i++)
        {
            sandbox.Write($@"Software\{i + 1:00}-{installers[i].Slug}\{installers[i].Slug}.ps1", installers[i].Code, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }

        return sandbox;
    }

    private static SoftwareItem Installer(string name) =>
        new() { Name = name, Kind = SoftwareKind.PowerShell, Source = @"D:\Installers\" + PostSetupNames.Slug(name, "x") + ".ps1" };

    private static SoftwareItem Detected(string name, SoftwareDetection detection) => With(Installer(name), i => i.Detection = detection);

    private static SoftwareItem With(SoftwareItem item, Action<SoftwareItem> change)
    {
        change(item);
        return item;
    }

    private static List<string> Calls(PostSetupSandbox sandbox)
    {
        var path = Path.Combine(sandbox.Root, "programdata", "calls.txt");
        return File.Exists(path) ? [.. File.ReadAllLines(path)] : [];
    }

    private static int Occurrences(string text, string value) => text.Split(value).Length - 1;

    private static string Sha(string text) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
