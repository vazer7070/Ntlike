using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using Ntlike.Core.Catalog;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Platform.Windows;
using Xunit.Abstractions;
using static Ntlike.Core.Tests.PostSetup.PostSetupTestHelpers;

namespace Ntlike.Core.Tests.PostSetup;

/// <summary>
/// Première session avec la vraie tâche planifiée et, sous Windows, Windows PowerShell 5.1 : FirstLogon.ps1 crée sa tâche, la démarre et
/// rend la main ; la tâche exécute la phase avec le même compte, puis disparaît.
/// </summary>
public class FirstSessionTaskTests(ITestOutputHelper output)
{
    /// <summary>Dossiers du poste simulé : la tâche ne reçoit pas les variables d'environnement du test.</summary>
    private const string Folders = """
        $env:ProgramData = Join-Path $TestRoot 'programdata'
        $env:LOCALAPPDATA = Join-Path $TestRoot 'localappdata'
        $env:TEMP = Join-Path $TestRoot 'temp'
        foreach ($folder in @($env:ProgramData, $env:LOCALAPPDATA, $env:TEMP)) { $null = New-Item -ItemType Directory -Path $folder -Force }
        $script:NtlikeRunMarker = Join-Path $env:ProgramData 'NTLike\State\FirstLogon.done'
        $script:NtlikeFirstLogonMarker = $script:NtlikeRunMarker

        """;

    /// <summary>Planificateur simulé : la tâche démarre sans rien recevoir de l'environnement du script.</summary>
    private const string Scheduler = """

        if (-not $env:SystemRoot) { $env:SystemRoot = '/windows' }
        function Test-NtlikeElevated { return $true }
        function New-ScheduledTaskAction { param($Execute, $Argument) return $Argument }
        function New-ScheduledTaskTrigger { param([switch]$AtLogOn, $User) }
        function New-ScheduledTaskPrincipal { param($UserId, $LogonType, $RunLevel) }
        function New-ScheduledTaskSettingsSet { param([switch]$AllowStartIfOnBatteries, [switch]$DontStopIfGoingOnBatteries, [switch]$StartWhenAvailable, $MultipleInstances, $ExecutionTimeLimit) }
        function Register-ScheduledTask { [CmdletBinding()] param($TaskName, $TaskPath, $Action, $Trigger, $Principal, $Settings, [switch]$Force) [System.IO.File]::WriteAllText((Join-Path $TestRoot 'tache.txt'), $Action) }
        function Unregister-ScheduledTask { [CmdletBinding(SupportsShouldProcess = $true)] param($TaskName, $TaskPath) Remove-Item -LiteralPath (Join-Path $TestRoot 'tache.txt') }
        function Start-ScheduledTask {
            [CmdletBinding()] param($TaskName, $TaskPath)
            $arguments = [System.IO.File]::ReadAllText((Join-Path $TestRoot 'tache.txt')).Replace(' -ExecutionPolicy Bypass -WindowStyle Hidden', '')
            & /bin/sh -c ('env -i HOME="$HOME" PATH="$PATH" POWERSHELL_TELEMETRY_OPTOUT=1 "{0}" {1} >/dev/null 2>&1 &' -f (Get-Process -Id $PID).Path, $arguments)
        }
        """;

    /// <summary>Faux installateur : note le compte et la session qui l'exécutent.</summary>
    private const string Record = """
        try { $user = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name } catch { $user = [Environment]::UserName }
        [System.IO.File]::AppendAllText((Join-Path $env:ProgramData 'calls.txt'), ('{0}|{1}' -f $user, [System.Diagnostics.Process]::GetCurrentProcess().SessionId) + "`n")
        """;

    [Fact]
    public void FirstLogon_IsRunByItsRealTask()
    {
        if (OperatingSystem.IsWindows() ? !CanRunTasks() : !TestSupport.ScriptChecks.PowerShellAvailable)
        {
            output.WriteLine("Aucune tâche possible dans cette session : non vérifié.");
            return;
        }

        var preset = NewPreset(p =>
        {
            p.PostSetup.WaitForNetwork = false;
            p.PostSetup.CleanupAnswerFiles = false;
            p.PostSetup.RebootWhenDone = false;
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Session", Kind = SoftwareKind.PowerShell, Phase = PostSetupPhase.FirstLogon, Source = @"D:\Installers\session.ps1" });
        });
        var restart = EmbeddedTemplates.ReadText("PostSetup/Restart.ps1");
        var real = restart[restart.IndexOf("function Register-NtlikeResume", StringComparison.Ordinal)..restart.IndexOf("function Enable-NtlikeResume", StringComparison.Ordinal)];
        using var sandbox = new PostSetupSandbox(
            Context(preset),
            Folders + real + "\r\nfunction Get-NtlikeResumeTaskName { return (Split-Path -Leaf $TestRoot) }\r\nEnable-TestWindow\r\n" + (OperatingSystem.IsWindows() ? string.Empty : Scheduler));
        sandbox.Write(@"Software\01-session\session.ps1", Record, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var task = @"\NTLike\" + Path.GetFileName(sandbox.Root);
        try
        {
            var first = Start(sandbox.Payload("Scripts", PostSetupPaths.FirstLogonScriptName));
            Assert.True(first.ExitCode == 0, first.StandardOutput + first.StandardError);
            Assert.True(SpinWait.SpinUntil(() => sandbox.DeferredStarts.Count > 0, TimeSpan.FromSeconds(120)), sandbox.Log("FirstLogon"));

            var log = sandbox.Log("FirstLogon");
            Assert.Contains("La tâche planifiée exécute la suite.", log);
            Assert.DoesNotContain("[AVERTISSEMENT]", log);
            Assert.All(sandbox.Steps("FirstLogon"), s => Assert.Equal("Succeeded", s.Status));
            // La tâche a confié le travail à un processus sans fenêtre.
            Assert.Contains("FirstLogon.ps1 -Resume", File.ReadAllLines(Path.Combine(sandbox.Root, "relais.txt")));
            var call = Assert.Single(File.ReadAllLines(Path.Combine(sandbox.Root, "programdata", "calls.txt"))).Split('|');
            using var process = Process.GetCurrentProcess();
            Assert.Equal(OperatingSystem.IsWindows() ? WindowsIdentity.GetCurrent().Name : Environment.UserName, call[0]);
            Assert.True(!OperatingSystem.IsWindows() || call[1] == process.SessionId.ToString(System.Globalization.CultureInfo.InvariantCulture), call[1]);

            // Le script a supprimé sa tâche et lui-même.
            Assert.False(File.Exists(sandbox.Payload("Scripts", PostSetupPaths.FirstLogonScriptName)));
            Assert.False(OperatingSystem.IsWindows() ? Schtasks("/Query", task) : File.Exists(Path.Combine(sandbox.Root, "tache.txt")));
        }
        finally
        {
            if (OperatingSystem.IsWindows())
            {
                Schtasks("/Delete", task, "/F");
            }
        }
    }

    /// <summary>Une tâche élevée du compte courant démarre-t-elle ? Il lui faut une session ouverte, que n'a pas un service.</summary>
    private static bool CanRunTasks()
    {
        if (!Elevation.IsElevated())
        {
            return false;
        }

        var folder = Directory.CreateTempSubdirectory("ntlike-sonde-");
        var task = @"\NTLike\" + folder.Name;
        var witness = Path.Combine(folder.FullName, "x.txt");
        var ran = Schtasks("/Create", task, "/TR", $"cmd.exe /c echo x>{witness}", "/SC", "ONCE", "/ST", "00:00", "/RL", "HIGHEST", "/IT", "/F")
            && Schtasks("/Run", task)
            && SpinWait.SpinUntil(() => File.Exists(witness), TimeSpan.FromSeconds(30));
        Schtasks("/Delete", task, "/F");
        return ran;
    }

    /// <summary>Lance le script comme Windows le fait : dans Windows PowerShell, sans le chemin de modules de PowerShell 7.</summary>
    private static PowerShellRun Start(string script)
    {
        if (!OperatingSystem.IsWindows())
        {
            return PowerShellRunner.RunFile(script);
        }

        var start = new ProcessStartInfo("powershell.exe", ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.Environment.Remove("PSModulePath");
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var text = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return new PowerShellRun(process.ExitCode, text, error.Result);
    }

    /// <summary>Vrai si la commande réussit.</summary>
    private static bool Schtasks(string command, string task, params string[] options)
    {
        using var process = Process.Start(new ProcessStartInfo("schtasks.exe", [command, "/TN", task, .. options]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();
        return process.ExitCode == 0;
    }
}
