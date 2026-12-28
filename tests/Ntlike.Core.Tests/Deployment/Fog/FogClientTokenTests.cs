using System.Globalization;
using System.Text;
using Ntlike.Core.Deployment;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>
/// Jeton d'inscription de l'agent FOG : seul msiexec le reçoit. Il n'apparaît dans aucune action de plan non sensible, aucun
/// journal ni aucun fichier laissé sur le poste (PostSetup.ps1 exécuté par <c>pwsh</c>, msiexec simulé).
/// </summary>
public class FogClientTokenTests
{
    internal const string Token = "enroll-Pa55-7419-ZX";

    private const string Msi = @"D:\Sources\FOG\fog-agent-1.0.0-x64.msi";

    /// <summary>
    /// Doublures de msiexec et du service : la simulation écrit, comme msiexec, la ligne de commande dans le journal détaillé
    /// (UTF-16) et sur ses deux sorties. Le jeton y est écrit en deux morceaux pour ne pas figurer dans le script.
    /// </summary>
    internal const string Doubles = """
        class TestProcess {
            [int]$Handle = 1
            [int]$ExitCode
            [bool]$HasExited = $true
            [bool] WaitForExit([int]$Milliseconds) { return $true }
            [void] WaitForExit() { }
        }

        function Start-Process {
            param([string]$FilePath, [string]$ArgumentList, [string]$WorkingDirectory, [string]$RedirectStandardOutput, [string]$RedirectStandardError, [switch]$PassThru, [switch]$NoNewWindow)
            if ($ArgumentList -notmatch '/l\*v "([^"]+)"') { throw 'Journal détaillé absent.' }
            $rawLog = $Matches[1]
            $received = $ArgumentList.Contains(' TOKEN="' + 'enroll-Pa55' + '-7419-ZX"')
            [System.IO.File]::WriteAllText((Join-Path $TestRoot 'call.txt'), (Split-Path -Leaf $FilePath) + '|' + $received + '|' + $rawLog)
            [System.IO.File]::WriteAllText($rawLog, "=== Verbose logging started ===`r`nCommand Line: $ArgumentList`r`nMainEngineThread is returning @EXIT@`r`n", [System.Text.Encoding]::Unicode)
            [System.IO.File]::WriteAllText($RedirectStandardOutput, $ArgumentList)
            [System.IO.File]::WriteAllText($RedirectStandardError, $ArgumentList)
            $process = [TestProcess]::new()
            $process.ExitCode = @EXIT@
            return $process
        }

        function Get-Service { param([string]$Name, $ErrorAction) return $Name }
        function Wait-NtlikeNetwork { param([int]$TimeoutSeconds, [string[]]$HostName) return $true }
        """;

    private static PlanContext Context() => TestContexts.Create(Deploy.Preset(p =>
    {
        var fog = p.Deployment.Fog;
        fog.Enabled = true;
        fog.ServerUrl = "https://fog.example.test/fog";
        fog.ClientMsiPath = Msi;
        fog.CaFingerprint = new string('a', 64);
        fog.AgentEnrollmentToken = SecretValue.FromPlain(Token);
        p.PostSetup.WaitForNetwork = false;
        p.PostSetup.CleanupAnswerFiles = false;
        p.PostSetup.RebootWhenDone = false;
        p.PostSetup.DeletePayloadWhenDone = true;
    }));

    [Fact]
    public void Token_AppearsOnlyInSensitiveFilesOfThePlan()
    {
        var context = Context();
        var steps = DeploymentPlanner.ApplyToImage(context).ToList();
        steps.AddRange(PostSetupPlanner.Apply(context));

        PlanAssert.WellFormed(steps, context.Issues);
        var holders = steps.Actions().Where(a => a.ToString()!.Contains(Token, StringComparison.Ordinal)).ToList();
        var file = Assert.IsType<WriteTextFileAction>(Assert.Single(holders));
        Assert.True(file.Sensitive);
        Assert.Contains(@"\Scripts\Secrets\", file.Path, StringComparison.Ordinal);
        Assert.DoesNotContain(context.Issues, i => i.Message.Contains(Token, StringComparison.Ordinal));
        Assert.DoesNotContain(steps, s => s.Title.Contains(Token, StringComparison.Ordinal));
    }

    [Fact]
    public void Hook_IsNotLoggedByWindowsPowerShellOnItsOwn()
    {
        var context = Context();
        _ = DeploymentPlanner.ApplyToImage(context).ToList();

        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);

        Assert.True(hook.ContainsSecret);
        ScriptChecks.AssertNoAutomaticScriptLogging(hook.PowerShell);
        Assert.Contains("-TimeoutMinutes 20 -SensitiveArguments", hook.PowerShell, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(3010)]
    [InlineData(1603)]
    public void Token_IsPassedToMsiexecButNeverLoggedNorLeftOnTheComputer(int exitCode)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var succeeds = exitCode == 3010;
        var context = Context();
        _ = DeploymentPlanner.ApplyToImage(context).ToList();
        using var sandbox = new PostSetupSandbox(context, Doubles.Replace("@EXIT@", exitCode.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
        sandbox.Write(@"Deploy\FOG\fog-agent-1.0.0-x64.msi", "MSI");
        Assert.NotEmpty(sandbox.FilesContaining(Token));

        var run = sandbox.Run();

        Assert.True(run.ExitCode == (succeeds ? 0 : 1), run.StandardOutput + run.StandardError);
        var call = File.ReadAllText(Path.Combine(sandbox.Root, "call.txt")).Split('|');
        Assert.Equal(["msiexec.exe", "True"], call[..2]);
        Assert.Equal(Path.GetFullPath(sandbox.Payload("Scripts", "Secrets", "fog-client-install.log")), Path.GetFullPath(call[2]));

        // Aucun fichier du poste (journaux, transcriptions, sorties redirigées, charge utile) ne contient encore le jeton.
        Assert.Empty(sandbox.FilesContaining(Token));
        Assert.DoesNotContain(Token, run.StandardOutput, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, run.StandardError, StringComparison.Ordinal);
        Assert.False(Directory.Exists(sandbox.Payload("Scripts", "Secrets")));

        // Le journal MSI reste lisible, sans le jeton.
        var msiLog = File.ReadAllText(Path.Combine(sandbox.Logs, "fog-client-install.log"), Encoding.Unicode);
        Assert.Contains("SERVER=\"https://fog.example.test/fog\"", msiLog, StringComparison.Ordinal);
        Assert.Contains("TOKEN=\"********\"", msiLog, StringComparison.Ordinal);

        var log = sandbox.Log();
        Assert.Contains("(arguments masqués)", log, StringComparison.Ordinal);
        Assert.Contains($"Code de sortie de msiexec.exe : {exitCode}", log, StringComparison.Ordinal);
        Assert.Contains($"Redémarrage simulé (demandé : {succeeds})", log, StringComparison.Ordinal);
        Assert.Contains(("Extrait (fin) : Client FOG (agent FOG)", succeeds ? "Succeeded" : "Failed"), sandbox.Steps());
        if (succeeds)
        {
            Assert.Contains("Agent FOG installé", log, StringComparison.Ordinal);
        }
        else
        {
            // L'étape sensible masque le message de l'exception : l'extrait en écrit lui-même la cause.
            Assert.Contains("Client FOG : Code de sortie inattendu 1603", log, StringComparison.Ordinal);
        }
    }
}
