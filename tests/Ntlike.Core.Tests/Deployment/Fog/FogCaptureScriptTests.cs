using System.Text;
using Ntlike.Core.Deployment;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>
/// Comportement de <c>prepare-capture.ps1</c>, exécuté par <c>pwsh</c> avec des commandes Windows simulées : compte refusé pour
/// sysprep, préparation du client FOG et lignes ajoutées à SetupComplete.cmd.
/// </summary>
public sealed class FogCaptureScriptTests : IDisposable
{
    /// <summary>Première instruction exécutée par le script, après toutes ses fonctions.</summary>
    private const string BodyStart = "if (-not (Test-NtlikeAdministrator)) {";

    /// <summary>Commandes simulées, définies après les fonctions du script : elles les remplacent et laissent une trace sur la sortie.</summary>
    private const string Mocks = """
        $env:SystemRoot = Join-Path $env:NTL_TEST_ROOT 'Windows'
        $env:ProgramData = Join-Path $env:NTL_TEST_ROOT 'ProgramData'
        $env:SystemDrive = 'Z:'
        function Test-NtlikeAdministrator { return $true }
        function Test-NtlikeLocalSystem { return ($env:NTL_TEST_SYSTEM -eq '1') }
        function Get-CimInstance { param($Namespace, $ClassName, $Filter, $ErrorAction) }
        function Get-Service { param([string]$Name, $ErrorAction) if (($env:NTL_TEST_SERVICES -split ',') -contains $Name) { return $Name } }
        function Stop-Service { param([string]$Name, [switch]$Force, $ErrorAction) Write-Host "STOP|$Name" }
        function Set-Service { param([string]$Name, [string]$StartupType) Write-Host "SET|$Name|$StartupType" }
        function Start-Process {
            param([string]$FilePath, [string]$ArgumentList, [switch]$Wait, [switch]$PassThru)
            Write-Host "RUN|$(Split-Path -Leaf $FilePath)|$ArgumentList"
            return [pscustomobject]@{ ExitCode = 0 }
        }

        """;

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ntlike-capture-");

    public FogCaptureScriptTests()
    {
        var sysprep = Directory.CreateDirectory(Path.Combine(Windows, "System32", "Sysprep"));
        File.WriteAllText(Path.Combine(sysprep.FullName, "sysprep.exe"), string.Empty);
        var agent = Directory.CreateDirectory(Path.Combine(_root.FullName, "ProgramData", "FOG", "agent"));
        File.WriteAllText(Path.Combine(agent.FullName, "key.pem"), "clé");
        File.WriteAllText(Path.Combine(agent.FullName, "cert.pem"), "certificat");
        File.WriteAllText(Path.Combine(agent.FullName, "agent.toml"), "configuration");
    }

    private string Windows => Path.Combine(_root.FullName, "Windows");

    private string SetupComplete => Path.Combine(Windows, "Setup", "Scripts", "SetupComplete.cmd");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void Local_system_account_cannot_run_sysprep()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var lines = Run(system: true);

        var error = Assert.Single(lines, l => l.StartsWith("THROW|", StringComparison.Ordinal));
        Assert.Contains("compte système local", error);
        Assert.Contains("jamais depuis un snapin FOG, une tâche planifiée SYSTEM ou SetupComplete.cmd", error);

        // Rien n'a été modifié avant le refus.
        Assert.DoesNotContain(lines, l => l.StartsWith("STOP|", StringComparison.Ordinal) || l.StartsWith("SET|", StringComparison.Ordinal) || l.StartsWith("RUN|", StringComparison.Ordinal));
        Assert.False(File.Exists(SetupComplete));
        Assert.True(File.Exists(Path.Combine(_root.FullName, "ProgramData", "FOG", "agent", "key.pem")));
    }

    [Fact]
    public void Local_system_account_may_prepare_the_client_without_sysprep()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var lines = Run(system: true, arguments: "-SkipSysprep");

        Assert.DoesNotContain(lines, l => l.StartsWith("THROW|", StringComparison.Ordinal) || l.StartsWith("RUN|", StringComparison.Ordinal));
        Assert.Contains("SET|fog-agent|Disabled", lines);
    }

    [Fact]
    public void Administrator_session_prepares_the_client_then_runs_sysprep()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var lines = Run();

        Assert.DoesNotContain(lines, l => l.StartsWith("THROW|", StringComparison.Ordinal) || l.StartsWith("WARN|", StringComparison.Ordinal));
        var stop = IndexOf(lines, "STOP|fog-agent");
        var disable = IndexOf(lines, "SET|fog-agent|Disabled");
        var sysprep = lines.ToList().FindIndex(l => l.StartsWith("RUN|sysprep.exe|/generalize /oobe /shutdown /unattend:\"", StringComparison.Ordinal));
        Assert.True(stop < disable && disable < sysprep, string.Join(Environment.NewLine, lines));

        // L'identité de l'agent est supprimée, pas sa configuration.
        var agent = Path.Combine(_root.FullName, "ProgramData", "FOG", "agent");
        Assert.Equal(["agent.toml"], Directory.GetFiles(agent).Select(f => Path.GetFileName(f)).ToArray());
    }

    [Fact]
    public void Services_are_enabled_again_with_their_original_start_type()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        _ = Run(services: "fog-agent,FOGService");

        Assert.Equal(
            "@echo off\r\n"
            + "rem NTLike : reactivation du service fog-agent\r\n"
            + "sc config fog-agent start= auto >nul\r\n"
            + "net start fog-agent >nul 2>&1\r\n"
            + "rem NTLike : reactivation du service FOGService\r\n"
            + "sc config FOGService start= delayed-auto >nul\r\n"
            + "net start FOGService >nul 2>&1\r\n",
            File.ReadAllText(SetupComplete));
    }

    [Fact]
    public void Commands_are_inserted_before_the_final_exit_of_the_ntlike_file_once()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var original = PostSetupPlanner.Preview(TestContexts.Create(Deploy.Preset(p =>
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Réglages", Content = "Write-Output 'ok'" })))).Files.Single(f => f.FileName == "SetupComplete.cmd").Content;
        Assert.EndsWith("endlocal\r\nexit /b 0\r\n", original);
        WriteSetupComplete(Encoding.ASCII.GetBytes(original));

        var first = Run(services: "fog-agent,FOGService");
        var updated = File.ReadAllText(SetupComplete);
        var second = Run(services: "fog-agent,FOGService");

        Assert.DoesNotContain(first, l => l.StartsWith("WARN|", StringComparison.Ordinal));
        Assert.StartsWith(original[..^"exit /b 0\r\n".Length] + "rem NTLike : reactivation du service fog-agent\r\n", updated);
        Assert.EndsWith("net start FOGService >nul 2>&1\r\nexit /b 0\r\n", updated);
        ScriptChecks.AssertBatchFile(updated);
        Assert.Equal(updated, File.ReadAllText(SetupComplete));
        Assert.Contains(second, l => l.Contains("SetupComplete.cmd réactive déjà le service FOGService", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("@echo off\r\necho x\r\n@EXIT 0", "@echo off\r\necho x\r\n", "@EXIT 0", false)]
    [InlineData("@echo off\r\necho x\r\ngoto :eof\r\n\r\n", "@echo off\r\necho x\r\n", "goto :eof\r\n\r\n", false)]
    [InlineData("@echo off\r\necho x", "@echo off\r\necho x\r\n", "", false)]
    [InlineData("@echo off\r\nif exist a exit /b 1\r\necho exit\r\n", "@echo off\r\nif exist a exit /b 1\r\necho exit\r\n", "", false)]
    [InlineData("exit /b 0\r\n", "", "exit /b 0\r\n", false)]
    [InlineData("call :log\r\nexit /b 0\r\n:log\r\necho x\r\nexit /b\r\n", "call :log\r\nexit /b 0\r\n:log\r\necho x\r\n", "exit /b\r\n", true)]
    [InlineData("  shutdown /r /t 0\r\necho x\r\n", "  shutdown /r /t 0\r\necho x\r\n", "", true)]
    public void Commands_are_placed_where_they_run(string original, string before, string after, bool warning)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        WriteSetupComplete(Encoding.ASCII.GetBytes(original));

        var lines = Run(arguments: "-SkipSysprep");

        Assert.Equal(
            before + "rem NTLike : reactivation du service fog-agent\r\nsc config fog-agent start= auto >nul\r\nnet start fog-agent >nul 2>&1\r\n" + after,
            File.ReadAllText(SetupComplete));
        Assert.Equal(warning, lines.Any(l => l.StartsWith("WARN|", StringComparison.Ordinal) && l.Contains("contient exit ou shutdown", StringComparison.Ordinal)));
    }

    [Fact]
    public void Other_bytes_of_the_existing_file_are_kept()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        // « é » en page de codes 850 (0x82), un octet indéfini en ANSI (0x81) et « é » en UTF-8.
        byte[] original = [.. "rem "u8, 0x82, 0x81, 0xC3, 0xA9, .. "\r\nexit\r\n"u8];
        WriteSetupComplete(original);

        _ = Run(arguments: "-SkipSysprep");

        var updated = File.ReadAllBytes(SetupComplete);
        Assert.Equal(original[..10], updated[..10]);
        Assert.Equal("exit\r\n"u8.ToArray(), updated[^6..]);
        Assert.Contains("reactivation du service fog-agent", Encoding.Latin1.GetString(updated));
    }

    [Fact]
    public void Service_stays_enabled_when_the_client_is_not_delayed()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var lines = Run(configure: f => f.DelayClientUntilSetupComplete = false);

        Assert.Contains("STOP|fog-agent", lines);
        Assert.DoesNotContain(lines, l => l.StartsWith("SET|", StringComparison.Ordinal));
        Assert.False(File.Exists(SetupComplete));
    }

    private static int IndexOf(IReadOnlyList<string> lines, string line)
    {
        var index = lines.ToList().IndexOf(line);
        Assert.True(index >= 0, $"Ligne absente : {line}{Environment.NewLine}{string.Join(Environment.NewLine, lines)}");
        return index;
    }

    private void WriteSetupComplete(byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SetupComplete)!);
        File.WriteAllBytes(SetupComplete, content);
    }

    /// <summary>Exécute le script du kit (commandes simulées) ; renvoie les lignes de sortie, avertissements préfixés par « WARN| ».</summary>
    private IReadOnlyList<string> Run(string services = "fog-agent", bool system = false, string arguments = "", Action<FogOptions>? configure = null)
    {
        var context = Deploy.Global(Deploy.Preset(p =>
        {
            p.Deployment.Fog.Enabled = true;
            p.Deployment.Fog.ServerUrl = "https://fog.example.test/fog";
            p.Deployment.Fog.InstallClient = false;
            configure?.Invoke(p.Deployment.Fog);
        }));
        var script = DeploymentPlanner.CreateArtifacts(context).ToList().OutputFile(@"FOG\CaptureKit\prepare-capture.ps1").Content;
        var body = script.IndexOf(BodyStart, StringComparison.Ordinal);
        Assert.True(body > 0, "Début de l'exécution introuvable dans prepare-capture.ps1.");
        var kit = Directory.CreateDirectory(Path.Combine(_root.FullName, "Kit"));
        File.WriteAllText(Path.Combine(kit.FullName, "prepare-capture.ps1"), script[..body] + Mocks + script[body..], new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        File.WriteAllText(Path.Combine(kit.FullName, "unattend-sysprep.xml"), "<unattend/>");

        var run = PowerShellRunner.Run(
            $$"""
            try {
                & (Join-Path $env:NTL_TEST_ROOT 'Kit/prepare-capture.ps1') {{arguments}} *>&1 | ForEach-Object {
                    if ($_ -is [System.Management.Automation.WarningRecord]) { 'WARN|' + $_.Message } else { [string]$_ }
                }
            }
            catch { 'THROW|' + $_.Exception.Message }
            """,
            new Dictionary<string, string>
            {
                ["NTL_TEST_ROOT"] = _root.FullName,
                ["NTL_TEST_SERVICES"] = services,
                ["NTL_TEST_SYSTEM"] = system ? "1" : "0",
            });
        Assert.True(run.ExitCode == 0, run.StandardError);
        return run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
