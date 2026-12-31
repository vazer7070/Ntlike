using System.Text;
using Ntlike.Core.Domain;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Unattend;

/// <summary>Nom demandé pendant l'installation (<see cref="ComputerNameMode.Prompt"/>) : script de l'image, joué avec une fausse fenêtre et un faux Windows.</summary>
public sealed class ComputerNamePromptTests : IDisposable
{
    private const string ScriptInImage = @"C:\NTLike\Mount\Install\Windows\Setup\NTLike\Naming\ComputerName.ps1";

    /// <summary>Fausse fenêtre et fausse console : chacune rend la réponse suivante de sa liste.</summary>
    private const string Doubles = """
        $global:LASTEXITCODE = 0
        $global:Clone = 'premier'
        function global:Get-ItemProperty {
            [CmdletBinding()] param([string]$LiteralPath, [string]$Name)
            if ($LiteralPath -eq 'HKLM:\SYSTEM\Setup') { return [pscustomobject]@{ CloneTag = @($global:Clone); UnattendFile = $global:UnattendFile } }
        }
        function global:Get-TestAnswer([string]$Kind, $Text, $Reason) {
            Write-Host ('{0} [{1}] [{2}]' -f $Kind, $Text, $Reason)
            $answers = Get-Variable -Name $Kind -Scope Global -ValueOnly
            if ($answers.Count -eq 0) { throw ($Kind + ' impossible') }
            $answer = $answers[0]
            $answers.RemoveAt(0)
            return $answer
        }
        function global:Show-NtlWindow($Text, $Reason) { return Get-TestAnswer 'Fenetre' $Text $Reason }
        function global:Read-NtlConsole($Text, $Reason) { return Get-TestAnswer 'Console' $Text $Reason }

        """;

    private readonly string _root = Directory.CreateTempSubdirectory("ntlike-nom-").FullName;

    public void Dispose() => TestFolder.Delete(_root);

    private string Windows => Path.Combine(_root, "Windows");

    private string Script => Path.Combine(Windows, "Setup", "NTLike", "Naming", "ComputerName.ps1");

    private static Preset Asked(Action<Preset>? configure = null)
    {
        var preset = new Preset { Name = "Test" };
        preset.Unattend.Enabled = true;
        preset.Unattend.ComputerNameMode = ComputerNameMode.Prompt;
        configure?.Invoke(preset);
        return preset;
    }

    private static string ScriptOf(Preset preset)
    {
        var file = DomainPlanner.ApplyOffline(TestContexts.Create(preset)).WrittenFile(ScriptInImage);
        Assert.Equal(TextFileEncoding.Utf8Bom, file.Encoding);
        return file.Content;
    }

    /// <summary>Pose le script dans le faux Windows et le lance une fois par liste de réponses.</summary>
    private List<string> Run(Preset preset, string body)
    {
        var script = ScriptOf(preset);
        ScriptChecks.AssertPowerShell51(script);
        Directory.CreateDirectory(Path.GetDirectoryName(Script)!);
        File.WriteAllText(
            Script,
            script.Replace("function Show-NtlWindow", "function Show-NtlRealWindow", StringComparison.Ordinal).Replace("function Read-NtlConsole", "function Read-NtlRealConsole", StringComparison.Ordinal),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var run = PowerShellRunner.Run(Doubles + $"$env:SystemRoot = '{Windows}'\n" + body);
        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        return run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    /// <summary>Un passage du script, qui reçoit ces réponses de la fenêtre puis de la console.</summary>
    private string Pass(string window, string console = "") =>
        $"$global:Fenetre = [System.Collections.ArrayList]@({window})\n$global:Console = [System.Collections.ArrayList]@({console})\n& '{Script}'\n";

    private string State => File.ReadAllText(Path.Combine(Windows, "Setup", "NTLike", "State", "ComputerName.txt"));

    private string Log => File.ReadAllText(Assert.Single(Directory.GetFiles(_root, "ComputerName.log", SearchOption.AllDirectories)));

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void The_script_is_in_the_image_even_when_the_answer_file_travels_apart(bool embedded, bool media)
    {
        var script = ScriptOf(Asked(p => (p.Unattend.EmbedInImage, p.Unattend.WriteToMedia) = (embedded, media)));

        Assert.StartsWith("#Requires -Version 4.0", script, StringComparison.Ordinal);
        ScriptChecks.AssertPowerShell51(script);
    }

    [Fact]
    public void Another_mode_or_another_answer_file_has_no_script()
    {
        foreach (var preset in new[]
        {
            Asked(p => p.Unattend.ComputerNameMode = ComputerNameMode.Random),
            Asked(p => p.Unattend.Enabled = false),
            Asked(p => p.Unattend.CustomAnswerFile = @"D:\unattend.xml"),
        })
        {
            Assert.Empty(DomainPlanner.ApplyOffline(TestContexts.Create(preset)));
        }
    }

    [Fact]
    public void The_question_is_asked_until_the_name_is_valid()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        // Fermée, vide, refusée, puis valide.
        var lines = Run(Asked(), Pass("$null, '', 'PC_01', ' PC-01 '"));

        Assert.Equal(["Fenetre [] []", "Fenetre [] []", "Fenetre [] [Le nom de l'ordinateur est vide]", "Fenetre [PC_01] [Lettres sans accent, chiffres et tirets seulement]"], lines);
        Assert.Contains("name=PC-01", State.Split(Environment.NewLine));
        Assert.Contains("Nom saisi : PC-01.", Log, StringComparison.Ordinal);
    }

    [Fact]
    public void The_names_are_refused_for_the_same_reasons_as_in_the_preset()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        string[] names = ["", "A", "ABCDEFGHIJKLMNOP", "PC 1", "PC_1", "ÉTÉ", "-PC", "PC-", "12345", "SY", "gw", "Server", "PC-1", "abcdefghijklmno", "1A"];
        var problem = ScriptOf(Asked())[..];
        var start = problem.IndexOf("function Get-NtlNameProblem", StringComparison.Ordinal);
        problem = problem[start..(problem.IndexOf("\r\n}\r\n", start, StringComparison.Ordinal) + 5)];
        var run = PowerShellRunner.Run("$NtlAccounts = @()\n" + problem + string.Concat(names.Select(n => $"Write-Host ('=' + (Get-NtlNameProblem '{n}'))\n")));

        Assert.Equal(
            names.Select(n => "=" + ComputerNameRules.Check(n)),
            run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    [Fact]
    public void The_name_of_a_local_account_is_refused()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var lines = Run(Asked(p => p.Unattend.LocalAccounts.Add(new LocalAccount { Name = "Testeur" })), Pass("'testeur', 'PC-01'"));

        Assert.Equal("Fenetre [testeur] [Nom déjà utilisé par un compte local]", lines[1]);
    }

    [Fact]
    public void Without_a_window_the_console_asks()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var lines = Run(Asked(), Pass(string.Empty, "'PC 1', 'PC-01'"));

        Assert.Equal(["Fenetre [] []", "Console [] []", "Console [PC 1] [Lettres sans accent, chiffres et tirets seulement]"], lines);
        Assert.Contains("name=PC-01", State.Split(Environment.NewLine));
        Assert.Contains("[WARNING] Fenêtre impossible : Fenetre impossible", Log, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_window_nor_console_the_failure_is_kept_and_the_installation_goes_on()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        Run(Asked(), Pass(string.Empty));

        Assert.Contains("error=Console impossible", State.Split(Environment.NewLine));
        Assert.DoesNotContain("name=", State, StringComparison.Ordinal);
        Assert.Contains("[ERROR] Nom de l'ordinateur non demandé : Console impossible", Log, StringComparison.Ordinal);
    }

    [Fact]
    public void A_window_that_closes_by_itself_does_not_block_the_installation()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var lines = Run(Asked(), Pass("@($null) * 200", "'PC-01'"));

        Assert.Equal("Console [] []", lines[^1]);
        Assert.Contains("name=PC-01", State.Split(Environment.NewLine));
    }

    [Fact]
    public void A_restart_does_not_ask_twice_but_a_copied_computer_does()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var lines = Run(Asked(), Pass("'PC-01'") + Pass("'PC-02'") + "$global:Clone = 'second'\n" + Pass("'PC-03'"));

        Assert.Equal(2, lines.Count);
        Assert.Contains("name=PC-03", State.Split(Environment.NewLine));
    }

    /// <summary>La vraie fenêtre, dans Windows PowerShell 5.1 : le texte arrive et le bouton le rend.</summary>
    [Fact]
    public void The_real_window_gives_the_typed_text()
    {
        if (!ScriptChecks.WindowsPowerShellAvailable)
        {
            return;
        }

        var script = ScriptOf(Asked());
        var start = script.IndexOf("function Show-NtlWindow", StringComparison.Ordinal);
        var window = script[start..(script.IndexOf("\r\n}\r\n", start, StringComparison.Ordinal) + 5)];
        var run = PowerShellRunner.RunWindowsPowerShell("""
            [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
            Add-Type -AssemblyName System.Windows.Forms
            $ntlTitle = 'Titre'
            $clock = New-Object System.Windows.Forms.Timer
            $clock.Interval = 500
            $clock.Add_Tick({
                $clock.Stop()
                $form = [System.Windows.Forms.Application]::OpenForms[0]
                Write-Host ('{0}|{1}|{2}' -f $form.Text, $form.TopMost, (@($form.Controls | ForEach-Object { $_.Text }) -join '|'))
                ($form.Controls | Where-Object { $_ -is [System.Windows.Forms.TextBox] }).Text = 'PC-7'
                $form.AcceptButton.PerformClick()
            })
            $clock.Start()

            """ + window + "\r\nWrite-Host ('=' + (Show-NtlWindow 'PC-1' 'Raison'))");

        Assert.Equal(["Titre|True|PC-1|Raison|OK", "=PC-7"], run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
}
