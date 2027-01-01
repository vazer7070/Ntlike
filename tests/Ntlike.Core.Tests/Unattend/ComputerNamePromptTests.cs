using System.Text;
using Ntlike.Core.Domain;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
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

    [Theory]
    [InlineData("PC-", "PC-")]
    [InlineData(" L'atelier ", "")]
    [InlineData("*", "")]
    [InlineData(null, "")]
    public void The_box_starts_with_the_proposed_name(string? proposal, string text)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var preset = Asked(p => p.Unattend.ComputerName = proposal);
        Assert.DoesNotContain("Get-NtlikeComputerNameFromPattern", ScriptOf(preset), StringComparison.Ordinal);

        Assert.Equal([$"Fenetre [{text}] []"], Run(preset, Pass("'PC-01'")));
    }

    /// <summary>Un texte proposé n'est qu'une suggestion : refusé, il laisse la case vide et ne bloque jamais la construction.</summary>
    [Theory]
    [InlineData("Poste_accueil")]
    [InlineData("NOM-DE-LA-SALLE-01")]
    [InlineData("PC-{MODEL:4}")]
    [InlineData("PC-{SERIAL:20}")]
    public void A_refused_proposal_does_not_block_the_build(string proposal)
    {
        var preset = Asked(p => (p.Unattend.ComputerName, p.Unattend.EmbedInImage) = (proposal, true));
        var found = PresetValidator.Validate(preset).Where(i => i.Path == "unattend.computerName").ToList();
        var planned = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, preset.Unattend).Issues.Where(i => i.Path == "unattend.computerName").ToList();

        Assert.Equal(("NTL-UNATT-119", IssueSeverity.Warning), (Assert.Single(found).Code, found[0].Severity));
        Assert.Equal(("NTL-UNATT-010", IssueSeverity.Warning), (Assert.Single(planned).Code, planned[0].Severity));
        Assert.Equal(found, ValidationIssues.Merge(found, planned));
        Assert.Null(ComputerNamePrompt.Proposal(preset.Unattend));
        Assert.Contains("function Get-NtlProposal { return '' }", ScriptOf(preset), StringComparison.Ordinal);
    }

    /// <summary>Le modèle proposé se calcule sur l'ordinateur, avec sa carte de référence ; sans identifiant ni nom de repli, la case est vide.</summary>
    [Fact]
    public void A_proposed_pattern_is_computed_on_the_computer()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        const string computer = """
            function global:Get-CimInstance {
                [CmdletBinding()] param([string]$Namespace, [string]$ClassName, [string]$Filter)
                if ($ClassName -eq 'Win32_BIOS') { return [pscustomobject]@{ SerialNumber = $global:Serial } }
                if ($ClassName -eq 'Win32_NetworkAdapter') { return [pscustomobject]@{ PNPDeviceID = 'USB\\DOCK'; MACAddress = '00:50:B6:01:02:03'; NetConnectionStatus = 2; Index = 1; Name = 'Dock' } }
            }
            $global:Serial = 'ABCD12345678'

            """;
        var preset = Asked(p => p.Unattend.ComputerName = "PC-{SERIAL:8}");
        Assert.Equal(["Fenetre [PC-12345678] []"], Run(preset, computer + Pass("'PC-01'")));

        File.Delete(Path.Combine(Windows, "Setup", "NTLike", "State", "ComputerName.txt"));
        Assert.Equal(["Fenetre [PC-B6010203] []"], Run(preset, computer + "$global:Serial = ''\n" + Pass("'PC-01'")));

        preset.Unattend.ComputerNameFallback = ComputerNameFallback.None;
        preset.Unattend.ComputerNameIgnoredAddresses = ["00:50:B6"];
        File.Delete(Path.Combine(Windows, "Setup", "NTLike", "State", "ComputerName.txt"));
        Assert.Equal(["Fenetre [] []"], Run(preset, computer + "$global:Serial = ''\n" + Pass("'PC-01'")));
    }

    private const string AnswerFile = """
        <?xml version="1.0" encoding="utf-8"?>
        <!-- Équipe -->
        <unattend xmlns="urn:schemas-microsoft-com:unattend">
          <settings pass="oobeSystem"><component name="Microsoft-Windows-Shell-Setup"><ComputerName>AUTRE</ComputerName></component></settings>
          <settings pass="specialize">
            <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64"><ComputerName>*</ComputerName><RegisteredOwner>A &amp; B</RegisteredOwner></component>
          </settings>
        </unattend>
        """;

    /// <summary>Le nom remplace celui de la passe specialize, partout où Windows peut lire ses réponses, sans rien changer d'autre.</summary>
    [Theory]
    [InlineData("utf-8", false)]
    [InlineData("utf-8", true)]
    [InlineData("utf-16", false)]
    [InlineData("utf-16", true)]
    [InlineData("utf-16BE", false)]
    public void The_name_is_written_in_the_answer_files_that_windows_reads(string encoding, bool prefix)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var text = AnswerFile.ReplaceLineEndings("\r\n").Replace("utf-8", encoding, StringComparison.Ordinal);
        if (prefix)
        {
            text = System.Text.RegularExpressions.Regex.Replace(text, "<(/?)(?=[a-zA-Z])", "<$1u:").Replace("xmlns=", "xmlns:u=", StringComparison.Ordinal);
        }

        Encoding bytes = encoding switch { "utf-8" => new UTF8Encoding(encoderShouldEmitUTF8Identifier: prefix), "utf-16" => Encoding.Unicode, _ => Encoding.BigEndianUnicode };
        string[] places = [@"Panther\unattend.xml", @"Panther\Unattend\unattend.xml", @"System32\Sysprep\unattend.xml", @"Panther\pointe.xml"];
        var files = places.Select(p => Path.Combine([Windows, .. p.Split('\\')])).ToList();
        foreach (var file in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text, bytes);
        }

        File.SetAttributes(files[0], FileAttributes.ReadOnly);
        Run(Asked(), $"$global:UnattendFile = '{files[3]}'\n" + Pass("'PC-01'"));

        Assert.DoesNotContain("[WARNING]", Log, StringComparison.Ordinal);
        Assert.All(files, file =>
        {
            Assert.Equal(text.Replace("*", "PC-01", StringComparison.Ordinal), File.ReadAllText(file, bytes), ignoreCase: true);
            Assert.Equal(bytes.GetPreamble(), File.ReadAllBytes(file).Take(bytes.GetPreamble().Length));
        });
        Assert.Contains("Nom écrit dans " + files[3], Log, StringComparison.Ordinal);
    }

    [Fact]
    public void A_missing_or_foreign_answer_file_leaves_the_name_to_the_first_start()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        Directory.CreateDirectory(Path.Combine(Windows, "Panther", "Unattend"));
        File.WriteAllText(Path.Combine(Windows, "Panther", "unattend.xml"), "<unattend xmlns=\"urn:schemas-microsoft-com:unattend\" />");
        File.WriteAllText(Path.Combine(Windows, "Panther", "Unattend", "unattend.xml"), "<unattend");
        var support = Path.Combine(_root, "autounattend.xml");
        File.WriteAllText(support, AnswerFile);

        Run(Asked(), $"$global:UnattendFile = '{support}'\n" + Pass("'PC-01'"));

        Assert.Contains("name=PC-01", State.Split(Environment.NewLine));
        Assert.Equal(AnswerFile, File.ReadAllText(support));
        Assert.Contains("Aucun fichier de réponses ne reçoit le nom", Log, StringComparison.Ordinal);
        Assert.Contains("[WARNING]", Log, StringComparison.Ordinal);
    }

    [Fact]
    public void A_restart_writes_the_same_name_again()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var panther = Path.Combine(Windows, "Panther", "unattend.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(panther)!);
        File.WriteAllText(panther, AnswerFile);

        Run(Asked(), Pass("'PC-01'") + $"[System.IO.File]::WriteAllText('{panther}', '{AnswerFile.Replace("'", "''", StringComparison.Ordinal)}')\n" + Pass("'PC-02'"));

        Assert.DoesNotContain("[WARNING]", Log, StringComparison.Ordinal);
        Assert.Contains("<ComputerName>PC-01</ComputerName>", File.ReadAllText(panther), StringComparison.Ordinal);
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
