using System.Text;
using Ntlike.Core.Additions;
using Ntlike.Core.Catalog;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.PostSetup.PostSetupTestHelpers;

namespace Ntlike.Core.Tests.PostSetup;

/// <summary>
/// Un script lancé dans la session par l'Explorateur ou par une tâche se relance une fois, sans fenêtre de console : avec Windows
/// Terminal, <c>-WindowStyle Hidden</c> laisse une fenêtre réduite dans la barre des tâches aussi longtemps que le script.
/// </summary>
public class WithoutWindowTests
{
    private const string Record = "[System.IO.File]::AppendAllText((Join-Path (Split-Path -Parent $env:LOCALAPPDATA) 'calls.txt'), (Split-Path -Leaf $PSCommandPath) + \"`n\")";

    private static readonly string Function = EmbeddedTemplates.ReadText("PostSetup/Window.ps1").TrimStart('\uFEFF');

    /// <summary>Un seul relais, avec les paramètres d'origine, même si le chemin contient des espaces, un accent et une apostrophe.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Script_RunsOnceInAnotherProcess(bool created)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var folder = Directory.CreateTempSubdirectory("ntlike-fenêtre de l'été ");
        try
        {
            var path = Path.Combine(folder.FullName, "essai du relais.ps1");
            var witness = Path.Combine(folder.FullName, "témoin.txt");
            File.WriteAllText(
                path,
                "param([switch]$Resume, [string]$Trigger, [switch]$NoWindow)\r\n" + Function + (created ? string.Empty : "function Get-Process { param($Id) return @{ Path = (Join-Path $PSScriptRoot 'absent.exe') } }\r\n")
                + "if ((-not $NoWindow) -and (Start-NtlikeWithoutWindow -Path $PSCommandPath -Arguments '-Resume')) { [System.IO.File]::AppendAllText((Join-Path $PSScriptRoot 'lanceur.txt'), [string]$PID); exit 0 }\r\n"
                + "[System.IO.File]::AppendAllText((Join-Path $PSScriptRoot 'témoin.txt'), ('{0}|{1}|{2}' -f $PID, $Resume, $NoWindow) + \"`n\")\r\nexit 0\r\n",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            var run = PowerShellRunner.RunFile(path, resume: true);

            Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
            Assert.True(SpinWait.SpinUntil(() => File.Exists(witness) && ReadLines(witness).Count > 0, TimeSpan.FromSeconds(60)));
            var parts = Assert.Single(ReadLines(witness)).Split('|');
            var launcher = Path.Combine(folder.FullName, "lanceur.txt");
            Assert.Equal(("True", created ? "True" : "False"), (parts[1], parts[2]));
            Assert.Equal(created, File.Exists(launcher));
            Assert.True(!created || parts[0] != File.ReadAllText(launcher));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>La valeur Run passe la main à un processus sans fenêtre ; Active Setup attend la fin de son script, qui reste où il est.</summary>
    [Fact]
    public void UserPhase_IsRelayedOnlyWhenItResumes()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            PostSetupPhase.EveryUserFirstLogon,
            """
            $TestScriptItem = ${function:Invoke-NtlikeScriptItem}
            function Invoke-NtlikeScriptItem {
                param([hashtable]$Item)
                $path = Join-Path $TestRoot 'cut'
                if (-not [System.IO.File]::Exists($path)) { [System.IO.File]::WriteAllText($path, 'x'); [Environment]::Exit(99) }
                & $TestScriptItem -Item $Item
            }
            function Get-WinEvent { throw 'Aucun événement' }
            """);

        Assert.Equal(99, sandbox.Run(PostSetupPaths.UserFirstLogonScriptName, user: "testeur").ExitCode);
        Assert.Empty(Relays(sandbox));

        Assert.Equal(0, sandbox.Run(PostSetupPaths.UserFirstLogonScriptName, resume: true, user: "testeur").ExitCode);
        WaitForEnd(sandbox, "UserFirstLogon");

        Assert.Equal(["UserFirstLogon.ps1 -Resume"], Relays(sandbox));
        Assert.Equal(["01-essai.ps1"], Calls(sandbox));
        Assert.Empty(sandbox.RunValues("testeur"));
        Assert.Equal(2, Starts(sandbox, "UserFirstLogon"));
    }

    /// <summary>
    /// Premier lancement de la première session, sans tâche planifiée : utilisateur standard, ou tâche refusée. La reprise est armée avant le
    /// relais ; la suite ne retient ni les autres commandes de la session, ni une fenêtre.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FirstLogon_WithoutItsTaskIsRelayed(bool elevated)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(PostSetupPhase.FirstLogon, $$"""
            function Test-NtlikeElevated { return ${{(elevated ? "true" : "false")}} }

            """);

        Assert.Equal(0, sandbox.Run(PostSetupPaths.FirstLogonScriptName).ExitCode);
        WaitForEnd(sandbox, "FirstLogon");

        Assert.Equal(["FirstLogon.ps1 -Resume"], Relays(sandbox));
        Assert.Equal(["01-essai.ps1"], Calls(sandbox));
        Assert.Contains("La suite s'exécute sans fenêtre.", sandbox.Log("FirstLogon"));
        Assert.DoesNotContain("[AVERTISSEMENT] Reprise", sandbox.Log("FirstLogon"));
        Assert.False(sandbox.ResumeRegistered("FirstLogon"));
        Assert.All(sandbox.Steps("FirstLogon"), s => Assert.Equal("Succeeded", s.Status));
    }

    /// <summary>SYSTEM n'a pas de fenêtre : ses scripts ne se relancent pas, et leur code de sortie reste celui de la phase.</summary>
    [Fact]
    public void SystemScripts_AreNotRelayed()
    {
        var preview = Preview(NewPreset(p => p.PostSetup.Software.Add(Winget("Paquet", "7zip.7zip"))));

        foreach (var name in new[] { PostSetupPaths.PostSetupScriptName, PostSetupPaths.DeferredScriptName })
        {
            Assert.DoesNotContain("NoWindow", Body(preview.FileContent(name)));
            Assert.DoesNotContain("Start-NtlikeWithoutWindow", Body(preview.FileContent(name)));
        }
    }

    /// <summary>Lecteurs réseau : la tâche passe la main ; l'enregistrement des mots de passe, fait par SYSTEM, jamais.</summary>
    [Fact]
    public void NetworkDrives_AreConnectedByTheRelayedScriptOnly()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var folder = Directory.CreateTempSubdirectory("ntlike-lecteurs-");
        try
        {
            var script = NetworkDrives.Script([], EmbeddedTemplates.ReadText("Additions/NetworkDrives.ps1"));
            ScriptChecks.AssertPowerShell40(script);

            // Le travail est remplacé par un témoin ; DPAPI n'existe pas ici.
            const string work = "# Un seul passage à la fois par session.";
            Assert.Contains(work, script);
            var path = Path.Combine(folder.FullName, "Drives.ps1");
            File.WriteAllText(
                path,
                script[..script.IndexOf(work, StringComparison.Ordinal)].Replace("function Protect-NtlText([string]$Text) {", "function Protect-NtlText([string]$Text) { return 'x'", StringComparison.Ordinal)
                + "[System.IO.File]::AppendAllText((Join-Path $PSScriptRoot 'travail.txt'), ('{0}' -f $NoWindow) + \"`n\")\r\n",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            var work1 = Path.Combine(folder.FullName, "travail.txt");

            var save = PowerShellRunner.Run($"& '{path.Replace("'", "''", StringComparison.Ordinal)}' -Save @([pscustomobject]@{{ Index = 0; Password = 'p' }})");
            Assert.True(save.ExitCode == 0, save.StandardOutput + save.StandardError);
            Assert.True(File.Exists(Path.Combine(folder.FullName, "Drives.secrets")));
            Assert.False(File.Exists(work1));

            var run = PowerShellRunner.RunFile(path, new Dictionary<string, string> { ["LOCALAPPDATA"] = folder.FullName });
            Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
            Assert.True(SpinWait.SpinUntil(() => File.Exists(work1) && ReadLines(work1).Count > 0, TimeSpan.FromSeconds(60)));
            Assert.Equal(["True"], ReadLines(work1));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Vrai Windows, Windows PowerShell 5.1 : le nouveau processus travaille, et n'a aucune fenêtre visible.</summary>
    [WindowsFact]
    public void Windows_ShowsNoWindowForTheRelayedScript()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-fenêtre-");
        try
        {
            var path = Path.Combine(folder.FullName, "essai.ps1");
            var witness = Path.Combine(folder.FullName, "témoin.txt");
            File.WriteAllText(
                path,
                "param([switch]$Resume, [string]$Trigger, [switch]$NoWindow)\r\n" + Function + """
                if ((-not $NoWindow) -and (Start-NtlikeWithoutWindow -Path $PSCommandPath)) { exit 0 }
                Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class EssaiFenetre { [DllImport("kernel32.dll")] public static extern IntPtr GetConsoleWindow(); [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window); }'
                $window = [EssaiFenetre]::GetConsoleWindow()
                $visible = ($window -ne [IntPtr]::Zero) -and [EssaiFenetre]::IsWindowVisible($window)
                $main = [System.Diagnostics.Process]::GetCurrentProcess().MainWindowHandle
                # Un programme en mode console y fonctionne comme d'habitude.
                $text = & "$env:SystemRoot\System32\cmd.exe" /c echo console
                [System.IO.File]::WriteAllText((Join-Path $PSScriptRoot 'témoin.tmp'), ('{0}|{1}|{2}|{3}' -f $NoWindow, $visible, $main, $text))
                [System.IO.File]::Move((Join-Path $PSScriptRoot 'témoin.tmp'), (Join-Path $PSScriptRoot 'témoin.txt'))
                exit 0
                """,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            var run = PowerShellRunner.RunFile(path, executable: Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"));

            Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
            Assert.True(SpinWait.SpinUntil(() => File.Exists(witness), TimeSpan.FromSeconds(60)), run.StandardOutput + run.StandardError);
            Assert.Equal("True|False|0|console", File.ReadAllText(witness));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static PostSetupSandbox Create(PostSetupPhase phase, string doubles) => new(
        Context(NewPreset(p =>
        {
            p.PostSetup.WaitForNetwork = false;
            p.PostSetup.CleanupAnswerFiles = false;
            p.PostSetup.RebootWhenDone = false;
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Essai", Phase = phase, Content = Record });
        })),
        "Enable-TestWindow\r\n" + doubles);

    private static List<string> Relays(PostSetupSandbox sandbox) => ReadLines(Path.Combine(sandbox.Root, "relais.txt"));

    private static List<string> Calls(PostSetupSandbox sandbox) => ReadLines(Path.Combine(sandbox.Root, "calls.txt"));

    private static int Starts(PostSetupSandbox sandbox, string script) => sandbox.Log(script).Split($"===== NTLike {script} : début").Length - 1;

    /// <summary>Le processus sans fenêtre finit après celui que le test a lancé.</summary>
    private static void WaitForEnd(PostSetupSandbox sandbox, string script) =>
        Assert.True(
            SpinWait.SpinUntil(() => ReadLines(Path.Combine(sandbox.Logs, script + ".log")).Exists(l => l.Contains($"===== NTLike {script} : fin", StringComparison.Ordinal)), TimeSpan.FromSeconds(90)),
            string.Join('\n', ReadLines(Path.Combine(sandbox.Logs, script + ".log"))));

    /// <summary>Lignes d'un fichier qu'un autre processus écrit peut-être encore ; aucune s'il n'existe pas.</summary>
    private static List<string> ReadLines(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return [.. reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r'))];
    }
}
