using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;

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

    /// <summary>
    /// Lancé par « powershell.exe -File », Windows PowerShell 5.1 calcule les valeurs par défaut d'un script avant de connaître son dossier :
    /// « Set-NtlikeWdsBoot.ps1 » s'arrêtait ainsi sur un vrai serveur.
    /// </summary>
    [Fact]
    public void Defaults_of_a_script_do_not_use_its_folder()
    {
        var templates = EmbeddedTemplates.ListFiles().Where(n => n.EndsWith(".ps1", StringComparison.Ordinal)).ToList();
        Assert.True(templates.Count > 100, $"{templates.Count} modèle(s)");
        Assert.DoesNotContain(templates, n => Regex.Matches(EmbeddedTemplates.ReadText(EmbeddedTemplates.NormalizeResourceName(n)).ReplaceLineEndings("\n"), @"(?ms)^param\s*\(.*?^\)")
            .Any(m => Regex.IsMatch(m.Value, @"\$(PSScriptRoot|PSCommandPath|MyInvocation)\b", RegexOptions.IgnoreCase)));
        if (!ScriptChecks.PowerShellAvailable && !ScriptChecks.WindowsPowerShellAvailable)
        {
            return;
        }

        Assert.Contains(
            ScriptChecks.PowerShell51Problems("param(\n    [string]$Folder = (Join-Path $PSScriptRoot 'ipxe')\n)\n$Folder"),
            p => p.EndsWith("Ligne 2: $PSScriptRoot est vide dans une valeur par défaut du script", StringComparison.Ordinal));
        Assert.Empty(ScriptChecks.PowerShell51Problems("param([string]$Folder)\nif (-not $Folder) { $Folder = Join-Path $PSScriptRoot 'ipxe' }\nfunction Get-Folder { param($Path = $PSScriptRoot) $Path }"));
    }

    /// <summary>« 'a' + $x, $y » est un seul texte, sans erreur : l'image par défaut de WDS n'était ainsi jamais trouvée.</summary>
    [Fact]
    public void A_list_after_a_plus_has_parentheses()
    {
        if (!ScriptChecks.PowerShellAvailable && !ScriptChecks.WindowsPowerShellAvailable)
        {
            return;
        }

        Assert.Contains(
            ScriptChecks.PowerShell51Problems("$x = 'x64'\n@($x + 'uefi', $x)"),
            p => p.EndsWith("Ligne 2: liste sans parenthèses après un + : 'uefi', $x", StringComparison.Ordinal));
        Assert.Empty(ScriptChecks.PowerShell51Problems("$x = 'x64'\n@(($x + 'uefi'), $x) + @('a', 'b')"));
    }

    /// <summary>Windows Server 2012 R2 n'a que PowerShell 4.0 : un script qui s'en contente n'emploie rien de ce qui est venu après.</summary>
    [Fact]
    public void ScriptForPowerShell40_RefusesWhatCameAfter()
    {
        string[] later =
        [
            "Add-LocalGroupMember -SID 'S-1-5-32-544' -Member 'x'",
            "$zone = Get-TimeZone",
            "$value = Get-ItemPropertyValue -Path 'HKLM:\\SOFTWARE' -Name 'x'",
            "Set-Content -Path 'x' -Value 'y' -NoNewline",
            "Get-ChildItem -Path 'C:\\' -Recurse -Depth 2",
            "$null = New-Item -ItemType SymbolicLink -Path 'a' -Value 'b'",
            "$list = [System.Collections.ArrayList]::new()",
            "$date = [DateTimeOffset]::FromUnixTimeSeconds(1)",
            "if ($x -is [System.Management.Automation.InformationRecord]) { 1 }",
            "enum Etat { A }",
            "Get-WindowsCapability -Online",
            "& { 'x' } 6>&1",
            "& { 'x' } 6> 'y'",
            "if ($item.LinkType) { 1 }",
        ];
        if (!ScriptChecks.PowerShellAvailable && !ScriptChecks.WindowsPowerShellAvailable)
        {
            return;
        }

        var problems = ScriptChecks.PowerShell51Problems("#Requires -Version 4.0\n" + string.Join('\n', later));

        Assert.All(Enumerable.Range(2, later.Length), line => Assert.Contains(problems, p => p.Contains($"Ligne {line}: absent de PowerShell 4.0", StringComparison.Ordinal)));
        Assert.Empty(ScriptChecks.PowerShell51Problems(string.Join('\n', later)));
        ScriptChecks.AssertPowerShell40("$list = New-Object System.Collections.ArrayList\nGet-ChildItem -Path 'C:\\' -Recurse | Select-Object -First 1");
    }

    /// <summary>Tout modèle exécuté par un Windows installé, même ceux que les autres tests n'assemblent pas ; les marques « @@ » valent <c>$null</c>.</summary>
    [Fact]
    public void ScriptsOfAnInstalledWindows_NeedOnlyPowerShell40()
    {
        string[] folders = ["PostSetup.", "Installed.", "Additions.Hooks.", "SecureBoot.", "Drivers."];
        string[] others =
        [
            "Trials.Guest.ps1", "Trials.Maintenance.ps1", "Trials.Find-Secrets.ps1", "Updates.ResetBase.ps1", "Components.Common.ps1", "Components.Paths.ps1", "Components.Services.ps1",
            "Components.SystemApps.ps1", "Components.Tasks.ps1", "Deployment.Fog-DriversHook.ps1", "Deployment.Fog-ModelDrivers.ps1", "Deployment.Fog-PrepareCapture.ps1",
            "Deployment.Fog-ServerCertificate.ps1",
        ];
        var files = EmbeddedTemplates.ListFiles().Select(EmbeddedTemplates.NormalizeResourceName)
            .Where(n => n.EndsWith(".ps1", StringComparison.Ordinal) && (others.Contains(n) || folders.Any(f => n.StartsWith(f, StringComparison.Ordinal))))
            .ToList();
        Assert.Empty(others.Except(files));
        Assert.True(files.Count > 40, $"{files.Count} modèle(s)");
        var all = new StringBuilder();
        for (var i = 0; i < files.Count; i++)
        {
            var text = Regex.Replace(EmbeddedTemplates.ReadText(files[i]).TrimStart('\uFEFF'), @"@@\w+@@", "$null");
            text = Regex.Replace(text, "(?im)^#requires.*$", string.Empty);
            if (files[i] == "Trials.Maintenance.ps1")
            {
                // La capacité que l'essai ajoute : Windows 10 ou suivant, par nature.
                text = text.Replace("-WindowsCapability", "-Capacite", StringComparison.Ordinal);
            }

            all.Append("# ").Append(files[i]).Append("\nfunction Test-Modele").Append(i).Append(" {\n").Append(text.ReplaceLineEndings("\n")).Append("\n}\n");
        }

        ScriptChecks.AssertPowerShell40(all.ToString());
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
