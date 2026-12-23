using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Execution;

/// <summary>
/// Avertissements des scripts de la construction, exécutés par <c>pwsh</c> (préfixe anglais, comme un Windows non français) :
/// une ligne chacun, repris par l'étape dans l'exécuteur comme dans le script exporté.
/// </summary>
public sealed class ScriptWarningsTests
{
    private static readonly string LongText = string.Join(' ', Enumerable.Repeat("fichier de plus de 4 Go", 20));

    /// <summary>Avertissements d'une fonction dont le résultat est lu, d'une cmdlet, et d'un processus PowerShell séparé.</summary>
    private static readonly string Script = $$"""
        # Commentaire en tête
        $env:NO_COLOR = '1'
        function Get-Value { Write-Warning '{{LongText}}'; return 5 }
        $script:Value = Get-Value
        Write-Warning ("Première ligne`r`n  seconde ligne")
        Write-Warning 'masqué' -WarningAction SilentlyContinue
        & (Get-Process -Id $PID).Path -NoProfile -NonInteractive -Command "Write-Warning 'séparé'"
        function Show-Value { Write-Output "valeur $script:Value" }
        Show-Value
        Write-Output "ligne $($MyInvocation.ScriptLineNumber) $((Get-PSCallStack)[0].ScriptLineNumber)"
        """;

    private static readonly string[] Expected = [LongText, "Première ligne seconde ligne", "séparé"];

    [Theory]
    [InlineData("")]
    [InlineData("exit 0")]
    public async Task Executor_reports_each_warning_of_a_script(string end)
    {
        if (!ScriptRuntime.Available())
        {
            return;
        }

        var (result, observer) = await Execute(new PowerShellAction(Script + "\r\n" + end));

        Assert.True(result.Success, result.Error);
        Assert.Equal(Expected, observer.Warnings);
        Assert.Contains("valeur 5", observer.Outputs);
        Assert.Contains(observer.Outputs, l => l.EndsWith(" 10", StringComparison.Ordinal));
        Assert.DoesNotContain(observer.Outputs, l => l.Contains("masqué", StringComparison.Ordinal) || l.Contains("WARNING", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("throw 'refusé'", 1)]
    [InlineData("exit 4", 4)]
    public async Task Failure_of_a_script_is_kept(string end, int code)
    {
        if (!ScriptRuntime.Available())
        {
            return;
        }

        var (result, _) = await Execute(new PowerShellAction("Write-Warning 'avant'\n" + end));

        Assert.False(result.Success);
        Assert.Contains($"code de sortie {code}", result.Error);
        Assert.Contains(result.Warnings, w => w.EndsWith("avant", StringComparison.Ordinal));
    }

    [Fact]
    public void Exported_script_reports_each_warning_of_a_script()
    {
        if (!ScriptRuntime.Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var run = ScriptRuntime.Export(TestPlans.Plan(TestPlans.Step("scripts", new PowerShellAction(Script), new PowerShellAction("Write-Warning 'fin'\nexit 0"))), directory);

        Assert.True(run.ExitCode == 0, run.ToString());
        var lines = run.Output.Split('\n').Select(l => l.Trim()).ToList();
        foreach (var warning in Expected.Append("fin"))
        {
            Assert.Contains(lines, l => l.EndsWith("AVERTISSEMENT : " + warning, StringComparison.Ordinal));
        }

        Assert.Contains("valeur 5", lines);
        Assert.DoesNotContain(lines, l => l.Contains("WARNING", StringComparison.Ordinal) || l.Contains("masqué", StringComparison.Ordinal));
    }

    [Fact]
    public async Task English_prefix_of_another_program_is_plain_output()
    {
        var runner = new FakeProcessRunner().On("outil", FakeProcessRunner.Exit(0, "WARNING: texte de l'outil"));

        var result = await new PlanExecutor(runner, new InMemoryFileSystem(), new FakeDismService())
            .ExecuteAsync(TestPlans.Plan(TestPlans.Step("outil", TestPlans.Run("outil"))));

        Assert.True(result.Success, result.Error);
        Assert.Empty(result.Warnings);
    }

    /// <summary>Exécuteur réel ; le script écrit dans le système de fichiers en mémoire est lancé par <c>pwsh</c>.</summary>
    private static async Task<(ExecutionResult Result, RecordingObserver Observer)> Execute(PowerShellAction action)
    {
        using var directory = new TempDirectory();
        var files = new InMemoryFileSystem();
        var runner = new FakeProcessRunner();
        runner.OnAsync(_ => true, (request, onLine, token) =>
        {
            var path = request.Arguments[(request.Arguments.IndexOf('"', StringComparison.Ordinal) + 1)..^1];
            var script = directory.Combine("script.ps1");
            File.WriteAllText(script, files.Files[path].Content, new UTF8Encoding(true));
            return new ProcessRunner().RunAsync(new ProcessRequest(ScriptRuntime.Pwsh, $"-NoProfile -NonInteractive -File \"{script}\""), onLine, token);
        });
        var observer = new RecordingObserver();
        var result = await new PlanExecutor(runner, files, new FakeDismService()).ExecuteAsync(TestPlans.Plan(TestPlans.Step("scripts", action)), new ExecutionOptions(), observer);
        return (result, observer);
    }
}
