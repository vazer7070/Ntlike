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

    [Fact]
    public void BatchFileMustUseCrlfAndAscii()
    {
        ScriptChecks.AssertBatchFile("@echo off\r\necho ok\r\n");
        Assert.ThrowsAny<Exception>(() => ScriptChecks.AssertBatchFile("@echo off\necho ok\n"));
        Assert.ThrowsAny<Exception>(() => ScriptChecks.AssertBatchFile("echo é\r\n"));
        ScriptChecks.AssertBatchFile("chcp 65001 >nul\r\necho é\r\n");
    }
}
