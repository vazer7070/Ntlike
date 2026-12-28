using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.PostSetup.PostSetupTestHelpers;

namespace Ntlike.Core.Tests.PostSetup;

public class SetupCompleteCmdTests
{
    [Fact]
    public void Generate_IsAnAsciiCrlfBatchFileThatAlwaysSucceeds()
    {
        var content = Generate();

        ScriptChecks.AssertBatchFile(content);
        Assert.StartsWith("@echo off\r\nrem NTLIKE-SETUPCOMPLETE\r\n", content, StringComparison.Ordinal);
        Assert.EndsWith(":ntl_end\r\n>>\"%NTL_LOG%\" echo [%DATE% %TIME%] Fin de SetupComplete.cmd.\r\nendlocal\r\nexit /b 0\r\n", content, StringComparison.Ordinal);
        Assert.Contains("setlocal EnableExtensions DisableDelayedExpansion\r\n", content);
        Assert.DoesNotContain("shutdown", content, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Le SetupComplete.cmd d'origine est exécuté par PostSetup.ps1 : une fois quel que soit le déclencheur, et avant tout le reste
    /// (<see cref="PostSetupLaunchTests"/> l'exécute).
    /// </summary>
    [Fact]
    public void Generate_LeavesTheOriginalScriptToPostSetup()
    {
        Assert.DoesNotContain("%NTL_SCRIPTS%", Generate());

        var body = Body(Preview(NewPreset(p => p.PostSetup.Software.Add(Exe("7-Zip")))).FileContent("PostSetup.ps1"));

        var original = IndexOf(body, "Invoke-NtlikeOriginalSetupComplete -Path $original");
        Assert.True(IndexOf(body, "$owner = $true") < original);
        Assert.True(IndexOf(body, "Enable-NtlikeResume -Certain") < original);
        Assert.True(original < IndexOf(body, "'Logiciel 01 : 7-Zip'"));
        Assert.True(IndexOf(body, "if (Test-Path -LiteralPath $original -PathType Leaf) {") < original);
    }

    [Fact]
    public void Generate_PutsTheRedirectionBeforeEveryLoggedEcho()
    {
        // « echo … code %ERRORLEVEL%>>log » : un code d'un seul chiffre collé à « >> » serait lu comme un numéro de handle
        // (0>> redirige l'entrée, 1>> perd le chiffre) ; la redirection en tête évite ce piège.
        var lines = Generate().Split("\r\n");

        var echoes = lines.Where(l => l.Contains("echo ", StringComparison.OrdinalIgnoreCase) && !l.StartsWith("rem ", StringComparison.Ordinal) && l != "@echo off").ToList();
        Assert.NotEmpty(echoes);
        Assert.All(echoes, l => Assert.StartsWith(">>\"%NTL_LOG%\" echo [%DATE% %TIME%] ", l, StringComparison.Ordinal));
        Assert.All(lines, l => Assert.DoesNotMatch(@"[0-9%]>", l.Replace("2>&1", string.Empty, StringComparison.Ordinal)));
        Assert.All(lines, l => Assert.DoesNotMatch(@"(?i)^\s*call\s", l));
    }

    [Fact]
    public void Generate_LaunchesWindowsPowerShellWithFileAsLastParameter()
    {
        var content = Generate();

        Assert.Contains("set \"NTL_PS=%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\"", content);
        Assert.Contains("if exist \"%SystemRoot%\\Sysnative\\WindowsPowerShell\\v1.0\\powershell.exe\" set \"NTL_PS=%SystemRoot%\\Sysnative\\WindowsPowerShell\\v1.0\\powershell.exe\"", content);
        var line = content.Split("\r\n").Single(l => l.StartsWith("\"%NTL_PS%\"", StringComparison.Ordinal));
        Assert.Equal("\"%NTL_PS%\" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"%NTL_ROOT%\\Scripts\\PostSetup.ps1\" >>\"%NTL_LOGDIR%\\PostSetup.console.log\" 2>&1", line);
        Assert.Contains("PostSetup.ps1 termine avec le code %ERRORLEVEL% (0 = succes, 1 = echecs, 2 = arret apres un echec bloquant, 3 = erreur fatale).", content);
        Assert.Contains("if exist \"%NTL_ROOT%\\Scripts\\PostSetup.ps1\" goto ntl_run", content);
    }

    [Fact]
    public void Generate_FallsBackToTempWhenTheLogFolderCannotBeCreated()
    {
        var content = Generate();

        Assert.Contains("set \"NTL_ROOT=%SystemRoot%\\Setup\\NTLike\"", content);
        Assert.Contains("set \"NTL_LOGDIR=%SystemRoot%\\Logs\\NTLike\"", content);
        Assert.True(IndexOf(content, "mkdir \"%NTL_LOGDIR%\"") < IndexOf(content, "set \"NTL_LOGDIR=%SystemRoot%\\Temp\""));
        Assert.Contains("set \"NTL_LOG=%NTL_LOGDIR%\\SetupComplete.log\"", content);
    }

    [Theory]
    [InlineData(@"C:\Windows\Logs\Deploy", @"%SystemRoot%\Logs\Deploy")]
    [InlineData(@"D:\Logs\Deploy", @"D:\Logs\Deploy")]
    [InlineData(@"C:\ProgramData\NTLike\Logs", @"%ProgramData%\NTLike\Logs")]
    [InlineData(@"C:\Journaux (NTLike)", @"C:\Journaux (NTLike)")]
    [InlineData(@"C:\Logs!", @"%SystemRoot%\Logs\NTLike")]
    [InlineData(@"C:\Logs\été", @"%SystemRoot%\Logs\NTLike")]
    public void Generate_UsesTheCmdFormOfTheLogDirectory(string configured, string expected)
    {
        var content = Generate(p => p.PostSetup.LogDirectory = configured);

        ScriptChecks.AssertBatchFile(content);
        Assert.Contains("set \"NTL_LOGDIR=" + expected + "\"\r\n", content);
    }

    [Fact]
    public void Generate_SanitizesThePresetNameInComments()
    {
        var content = Generate(p => p.Name = "Démo & co | 100% ^ \"test\" <x>\r\necho piège");

        ScriptChecks.AssertBatchFile(content);
        Assert.Contains("rem Preset : Demo co 100 test x echo piege ; generation 20261201-100000 (UTC).\r\n", content);
    }

    [Theory]
    [InlineData("Démo « Atelier » l’été", "Demo ' Atelier ' l'ete")]
    [InlineData("Œuvre … fin", "OEuvre ... fin")]
    [InlineData("a%PATH%b", "a PATH b")]
    [InlineData("  ", "-")]
    [InlineData(null, "-")]
    [InlineData("Ünïcødé ß Łódź", "Unicode ss Lodz")]
    public void CommentText_KeepsOnlySafeAsciiCharacters(string? value, string expected)
    {
        var text = SetupCompleteCmdGenerator.CommentText(value);

        Assert.Equal(expected, text);
        Assert.True(text.All(c => c is >= ' ' and < (char)127));
        Assert.DoesNotContain(text, c => c is '%' or '^' or '&' or '|' or '<' or '>' or '"' or '!');
    }

    private static string Generate(Action<Preset>? configure = null)
    {
        var preset = NewPreset(p =>
        {
            p.PostSetup.Software.Add(Exe("7-Zip"));
            configure?.Invoke(p);
        });
        var file = Assert.Single(Preview(preset).Files, f => f.FileName == PostSetupPaths.SetupCompleteFileName);
        Assert.Equal(@"Windows\Setup\Scripts\SetupComplete.cmd", file.PathInImage);
        Assert.Equal(TextFileEncoding.Ascii, file.Encoding);
        Assert.False(file.Sensitive);
        return file.Content;
    }
}
