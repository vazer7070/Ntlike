namespace Ntlike.Core.Tests.TestSupport;

public class ScriptChecksTests
{
    [Fact]
    public void AcceptsPowerShell51Script() =>
        ScriptChecks.AssertPowerShell51("""
            param([string]$Name = 'x')
            $ErrorActionPreference = 'Stop'
            if ($null -eq $Name) { $Name = 'y' }
            Get-ChildItem -Path $env:TEMP | ForEach-Object { $_.Name }
            """);

    [Theory]
    [InlineData("$a = $b ?? 'x'")]
    [InlineData("$a = $null; $a ??= 1")]
    [InlineData("$x = ${y}?.Name")]
    [InlineData("git status && git log")]
    [InlineData("$v = $true ? 1 : 2")]
    [InlineData("1..3 | ForEach-Object -Parallel { $_ }")]
    [InlineData("if ($a { }")]
    public void RejectsPowerShell7SyntaxAndErrors(string script)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        Assert.NotEmpty(ScriptChecks.PowerShell51Problems(script));
    }

    /// <summary>Le vérificateur est exécuté tel quel par Windows PowerShell 5.1.</summary>
    [Fact]
    public void Checker_IsItselfAValidPowerShell51Script() => ScriptChecks.AssertPowerShell51(ScriptChecks.CheckerScript);

    [Fact]
    public void Problems_NameTheEngineAndTheLine()
    {
        if (!ScriptChecks.PowerShellAvailable && !ScriptChecks.WindowsPowerShellAvailable)
        {
            return;
        }

        var problems = ScriptChecks.PowerShell51Problems("$a = 1\n$b = $a ?? 'été'\n");

        Assert.NotEmpty(problems);
        Assert.All(problems, p => Assert.Matches(@"^\[(Windows )?PowerShell \d+\.\d+[^\]]*\] Ligne \d+: ", p));
        if (ScriptChecks.PowerShellAvailable)
        {
            Assert.Contains(problems, p => p.StartsWith("[PowerShell 7", StringComparison.Ordinal)
                && p.EndsWith("Ligne 2: syntaxe PowerShell 7 interdite '??' (QuestionQuestion)", StringComparison.Ordinal));
        }
    }

    /// <summary>Sous Windows (CI), l'analyse par Windows PowerShell 5.1 ne doit pas être ignorée en silence.</summary>
    [Fact]
    public void WindowsPowerShell_IsUsedOnWindows()
    {
        Assert.Equal(OperatingSystem.IsWindows(), ScriptChecks.WindowsPowerShellAvailable);
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Empty(ScriptChecks.PowerShell51Problems("Write-Output 'été'"));
        Assert.Contains(
            ScriptChecks.PowerShell51Problems("$v = $true ? 'été' : 2"),
            p => p.StartsWith("[Windows PowerShell 5.1", StringComparison.Ordinal));
    }

    [Fact]
    public void AnEngineThatFails_IsReported()
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/bin/false"))
        {
            return;
        }

        var problem = Assert.Single(ScriptChecks.Analyze("/bin/false", "$a = 1"));
        Assert.StartsWith("[false] échec de l'analyse (code 1)", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void BatchFileMustUseCrlfAndAscii()
    {
        ScriptChecks.AssertBatchFile("@echo off\r\necho ok\r\n");
        Assert.ThrowsAny<Exception>(() => ScriptChecks.AssertBatchFile("@echo off\necho ok\n"));
        Assert.ThrowsAny<Exception>(() => ScriptChecks.AssertBatchFile("echo é\r\n"));
        ScriptChecks.AssertBatchFile("chcp 65001 >nul\r\necho é\r\n");
    }
}
