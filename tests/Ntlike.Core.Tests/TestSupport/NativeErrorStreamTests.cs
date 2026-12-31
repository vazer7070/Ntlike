using Ntlike.Core.Catalog;
using Ntlike.Core.Domain;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Platform;

namespace Ntlike.Core.Tests.TestSupport;

/// <summary>
/// Sortie d'erreur d'un programme lancé par un modèle. Sous Windows PowerShell 5.1, une ligne écrite là par un programme dont ce flux est
/// redirigé (<c>2&gt;&amp;1</c>, <c>2&gt;$null</c>) lève une exception quand <c>$ErrorActionPreference</c> vaut <c>Stop</c>, comme dans les
/// scripts générés : l'appel s'arrête avant la lecture du code de sortie. PowerShell 7 ne le fait plus.
/// </summary>
public sealed class NativeErrorStreamTests
{
    /// <summary>
    /// Appels d'un programme avec le flux d'erreur redirigé, sans <c>$ErrorActionPreference = 'Continue'</c> avant eux dans la même fonction.
    /// Le code d'une étape n'a cette redirection que sans autre destination pour le flux d'erreur (<c>Invoke-NtlikeStepBlock</c>).
    /// </summary>
    private const string Analysis = """
        foreach ($file in [System.IO.Directory]::GetFiles($env:NTL_TEMPLATES, '*.ps1')) {
            $tokens = $null; $errors = $null
            $tree = [System.Management.Automation.Language.Parser]::ParseFile($file, [ref]$tokens, [ref]$errors)
            foreach ($call in $tree.FindAll({ param($node) $node -is [System.Management.Automation.Language.CommandAst] }, $true)) {
                if (-not ($call.Redirections | Where-Object { [string]$_.FromStream -in 'Error', 'All' })) { continue }
                $program = [string]$call.CommandElements[0]
                if (([string]$call.InvocationOperator -ne 'Ampersand' -and $program -notlike '*.exe') -or $program -eq '$Block') { continue }
                $scope = $call.Parent
                while ($scope.Parent -and $scope -isnot [System.Management.Automation.Language.FunctionDefinitionAst]) { $scope = $scope.Parent }
                $safe = $scope.FindAll({ param($node) $node -is [System.Management.Automation.Language.AssignmentStatementAst] -and [string]$node.Left -eq '$ErrorActionPreference' }, $true) |
                    Where-Object { $_.Extent.EndOffset -lt $call.Extent.StartOffset -and [string]$_.Right -eq "'Continue'" }
                [Console]::Out.WriteLine('{0} {1}:{2}', $(if ($safe) { 'ok' } else { 'NON' }), [System.IO.Path]::GetFileName($file), $call.Extent.StartLineNumber)
            }
        }
        """;

    /// <summary>Lancé seul par install.cmd (<c>powershell.exe -File</c>), ce script garde le réglage d'origine, <c>Continue</c>.</summary>
    private const string OnItsOwn = "Deployment.Fog-ModelDrivers.ps1";

    [PowerShellFact]
    public void Templates_ReadTheExitCodeOfAProgramThatWritesErrors()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-modeles-");
        try
        {
            foreach (var name in EmbeddedTemplates.ListFiles().Where(n => n.EndsWith(".ps1", StringComparison.Ordinal)))
            {
                File.WriteAllText(Path.Combine(folder.FullName, name.Replace('/', '.')), EmbeddedTemplates.ReadText(name));
            }

            var run = PwshRunner.Run(Analysis, new Dictionary<string, string> { ["NTL_TEMPLATES"] = folder.FullName });

            Assert.True(run.ExitCode == 0, run.Output);
            var calls = run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Contains(calls, c => c.StartsWith("ok ", StringComparison.Ordinal));
            Assert.DoesNotContain(calls, c => !c.StartsWith("ok ", StringComparison.Ordinal) && !c.Contains(OnItsOwn, StringComparison.Ordinal));
            Assert.DoesNotContain("ErrorActionPreference", EmbeddedTemplates.ReadText(OnItsOwn), StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Le code de sortie d'un outil décide seul, avec les deux PowerShell.</summary>
    [WindowsTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Tool_ThatWarnsOnItsErrorStream_FailsByItsExitCodeOnly(bool windowsPowerShell)
    {
        var script = "$ErrorActionPreference = 'Stop'\n" + ScriptChecks.Function("Installed/Library.ps1", "Invoke-NtlTool") + """
            Invoke-NtlTool -File 'cmd.exe' -Arguments @('/c', 'echo avertissement 1>&2 & exit 0')
            'suite'
            try { Invoke-NtlTool -File 'cmd.exe' -Arguments @('/c', 'echo ligne 1>&2 & echo refus 1>&2 & exit 5') } catch { [string]$_ }
            """;
        var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

        var run = PwshRunner.Run(script, executable: windowsPowerShell ? shell : null);

        Assert.Equal(["suite", "cmd.exe : code 5. ligne refus"], run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>L'étape rejouée à chaque démarrage (<see cref="DomainJoinWait"/>) va jusqu'au bout, et l'échec d'une applet l'arrête encore.</summary>
    [WindowsTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void WaitingStep_GoesOnAfterAWarningOfAProgram(bool windowsPowerShell)
    {
        var text = DomainJoinWait.Functions.ReplaceLineEndings("\n");
        var start = text.IndexOf("function Out-Default", StringComparison.Ordinal);
        var call = text[start..text.IndexOf("\ncatch", start, StringComparison.Ordinal)];
        var script = $$"""
            $ErrorActionPreference = 'Stop'
            $ntlStep = { & cmd.exe /c 'echo avertissement 1>&2& exit 0'; [Console]::Out.WriteLine('suite'); Get-Item 'C:\absent-ntlike'; [Console]::Out.WriteLine('jamais') }
            {{call}}
            catch { [Console]::Out.WriteLine('arret') }
            """;
        var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

        var lines = PwshRunner.Run(script, executable: windowsPowerShell ? shell : null).Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Assert.Contains("suite", lines);
        Assert.Contains("arret", lines);
        Assert.DoesNotContain("jamais", lines);
    }
}
