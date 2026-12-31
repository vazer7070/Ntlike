using System.Diagnostics;
using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Execution;

public sealed class OutputLineSplitterTests
{
    /// <summary>Barre de progression telle que dism.exe l'écrit (58 caractères entre les crochets).</summary>
    internal const string Bar10 = "[=====                     10.0%                           ]";
    internal const string Bar55 = "[==========================55.5%=                          ]";
    internal const string Bar100 = "[==========================100.0%==========================]";

    /// <summary>Texte, nature de la sortie (DISM ou ordinaire) et lignes attendues ; aussi vérifiés dans le script exporté.</summary>
    public static TheoryData<string, bool, string[]> Cases => new()
    {
        { "a\nb\n", false, ["a", "b"] },
        { "a\r\nb\r\n", false, ["a", "b"] },
        { "a\n\nb", false, ["a", "", "b"] },
        { "a\r\n\r\nb", false, ["a", "", "b"] },
        { "10 %\r20 %\r30 %\r\nfin\n", false, ["10 %", "20 %", "30 %", "fin"] },
        { "\r10 %\r", false, ["10 %"] },
        { "abc\r\r\n", false, ["abc"] },
        { "abc\r\r\ndef\r\r\n", false, ["abc", "def"] },
        { "a\r\n\r\r\nb", false, ["a", "", "b"] },
        { "a\r\r\n\r\r\nb", false, ["a", "", "b"] },
        { "a\r  b\r\n", false, ["a", "  b"] },
        { "\n", false, [""] },
        { "\r\n", false, [""] },
        { "\r\r\n", false, [""] },
        { "sans fin", false, ["sans fin"] },
        { "", false, [] },

        // Sortie de dism.exe : retour chariot avant chaque état, message final sur la ligne de la dernière barre.
        { $"\r{Bar10}\r{Bar55}\r{Bar100} The operation completed successfully.\r\nfin\r\n", true, [Bar10, Bar55, Bar100, "The operation completed successfully.", "fin"] },
        { $"{Bar10} \r\n\r\n{Bar55} \r\n\r\n", true, [Bar10, "", Bar55, ""] },
        { $"{Bar10}\r{Bar55}\r\r\nError: 87\r\r\n", true, [Bar10, Bar55, "Error: 87"] },
        { $"{Bar10}\n{Bar55}\n", true, [Bar10, Bar55] },
        { $"{Bar10}{Bar55}", true, [Bar10, Bar55] },
        { $"{Bar10}{Bar55}\t{Bar100} Error: 87\r\n", true, [Bar10, Bar55, Bar100, "Error: 87"] },
        { $"{Bar10}\t \tsuite", true, [Bar10, "suite"] },
        { "Pilotes [2]\r\nNom : a[1] b\r\n", true, ["Pilotes [2]", "Nom : a[1] b"] },
        { $"Copie {Bar10} suite\r\n", true, [$"Copie {Bar10} suite"] },

        // Autre programme : une barre n'est pas une fin de ligne.
        { $"\r{Bar10}\r{Bar100} terminé.\r\n", false, [Bar10, $"{Bar100} terminé."] },
        { "[ 10%] Compilation\n", false, ["[ 10%] Compilation"] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Splits_lines_on_lf_crlf_and_lone_cr(string text, bool dism, string[] expected)
    {
        Assert.Equal(expected, Split(dism, text));
        Assert.Equal(expected, Split(dism, text.Select(c => c.ToString()).ToArray()));
        for (var i = 1; i < text.Length; i++)
        {
            Assert.Equal(expected, Split(dism, text[..i], text[i..]));
        }
    }

    [Fact]
    public void Progress_bars_and_carriage_returns_are_delivered_without_waiting_for_the_next_character()
    {
        var lines = new List<string>();
        var dism = new OutputLineSplitter(lines.Add, splitProgressBars: true);
        dism.Write("\r" + Bar10);
        Assert.Equal([Bar10], lines);
        dism.Write("\r" + Bar55[..^1]);
        Assert.Single(lines);
        dism.Write("]");
        Assert.Equal([Bar10, Bar55], lines);
        dism.Write(" ");
        dism.Flush();
        Assert.Equal(2, lines.Count);

        lines.Clear();
        var plain = new OutputLineSplitter(lines.Add);
        plain.Write("10 %\r");
        Assert.Equal(["10 %"], lines);
    }

    [Fact]
    public void Chunk_boundaries_do_not_change_the_lines()
    {
        Assert.Equal(["a", "b"], Split("a\r", "\nb"));
        Assert.Equal(["ab"], Split("a", "b\r", "\r", "\n"));
        Assert.Equal(["x", ""], Split("x\r", string.Empty, "\n", "\n"));
        Assert.Equal(["a"], Split("a\r"));
    }

    [Fact]
    public void Requires_a_callback() =>
        Assert.Throws<ArgumentNullException>(() => new OutputLineSplitter(null!));

    private static List<string> Split(params string[] chunks) => Split(false, chunks);

    internal static List<string> Split(bool dism, params string[] chunks)
    {
        var lines = new List<string>();
        var splitter = new OutputLineSplitter(lines.Add, dism);
        foreach (var chunk in chunks)
        {
            splitter.Write(chunk);
        }

        splitter.Flush();
        return lines;
    }
}

/// <summary>Processus réels (<c>/bin/sh</c>) : ces tests se terminent sans vérification hors Unix.</summary>
public sealed class ProcessRunnerTests
{
    private const string Shell = "/bin/sh";

    private static bool ShellAvailable => !OperatingSystem.IsWindows() && File.Exists(Shell);

    [Fact]
    public async Task Streams_stdout_and_stderr_line_by_line_and_captures_them()
    {
        if (!ShellAvailable)
        {
            return;
        }

        var lines = new List<string>();
        var result = await new ProcessRunner().RunAsync(
            Sh("printf 'un\\ndeux\\n'; printf 'erreur\\n' >&2; printf 'progression 10%%\\rprogression 20%%\\r\\nfin'"),
            lines.Add);

        Assert.Equal(0, result.ExitCode);
        Assert.False(result.TimedOut);
        Assert.Equal("un\ndeux\nprogression 10%\rprogression 20%\r\nfin", result.StandardOutput);
        Assert.Equal("erreur\n", result.StandardError);
        Assert.Equal(["un", "deux", "progression 10%", "progression 20%", "fin"], lines.Where(l => l != "erreur"));
        Assert.Contains("erreur", lines);
    }

    /// <summary>
    /// Barre redessinée par un retour chariot (avant ou après chaque état) : chaque état doit arriver avant que le programme
    /// n'écrive la suite. Le programme attend un accusé de réception, créé par le rappel ; sans lui il échoue (code 9).
    /// </summary>
    [Theory]
    [InlineData(ProcessOutputKind.Dism, "\\r{0}")]
    [InlineData(ProcessOutputKind.Dism, "{0}\\r")]
    [InlineData(ProcessOutputKind.Plain, "{0}\\r")]
    public async Task Progress_redrawn_with_a_carriage_return_is_delivered_as_it_arrives(ProcessOutputKind kind, string format)
    {
        if (!ShellAvailable)
        {
            return;
        }

        using var directory = new TempDirectory();
        string[] bars = [OutputLineSplitterTests.Bar10, OutputLineSplitterTests.Bar55, OutputLineSplitterTests.Bar100];
        var script = string.Concat(bars.Select((bar, i) =>
            $"printf '{string.Format(System.Globalization.CultureInfo.InvariantCulture, format, bar.Replace("%", "%%", StringComparison.Ordinal))}'; "
            + $"n=0; while [ ! -e ack{i} ]; do n=$((n+1)); [ $n -gt 200 ] && exit 9; sleep 0.05; done; "))
            + "printf '\\r\\r\\nfin\\r\\n'";
        var lines = new List<string>();
        var request = Sh(script) with { WorkingDirectory = directory.FullName, Timeout = TimeSpan.FromSeconds(60), OutputKind = kind };

        var result = await new ProcessRunner().RunAsync(
            request,
            line =>
            {
                lines.Add(line);
                var index = Array.IndexOf(bars, line);
                if (index >= 0)
                {
                    File.WriteAllText(directory.Combine($"ack{index}"), string.Empty);
                }
            });

        Assert.Equal(0, result.ExitCode);
        Assert.Equal([.. bars, "fin"], lines);
    }

    [Fact]
    public async Task Message_following_the_last_progress_bar_is_a_line_of_its_own()
    {
        if (!ShellAvailable)
        {
            return;
        }

        var bar = OutputLineSplitterTests.Bar100;
        var command = $"printf '\\r{bar.Replace("%", "%%", StringComparison.Ordinal)} The operation completed successfully.\\r\\r\\n'";
        var dism = new List<string>();
        var plain = new List<string>();

        var result = await new ProcessRunner().RunAsync(Sh(command) with { OutputKind = ProcessOutputKind.Dism }, dism.Add);
        await new ProcessRunner().RunAsync(Sh(command), plain.Add);

        Assert.Equal([bar, "The operation completed successfully."], dism);
        Assert.Equal([$"{bar} The operation completed successfully."], plain);
        Assert.Equal($"\r{bar} The operation completed successfully.\r\r\n", result.StandardOutput);
    }

    [Fact]
    public async Task Returns_the_exit_code_and_the_duration()
    {
        if (!ShellAvailable)
        {
            return;
        }

        var result = await new ProcessRunner().RunAsync(Sh("sleep 0.2; exit 42"));

        Assert.Equal(42, result.ExitCode);
        Assert.False(result.TimedOut);
        Assert.True(result.Duration >= TimeSpan.FromMilliseconds(150), result.Duration.ToString());
    }

    [Fact]
    public async Task Arguments_are_passed_verbatim_with_msvcrt_quoting()
    {
        if (!ShellAvailable)
        {
            return;
        }

        var runner = new ProcessRunner();
        foreach (var value in ExportTestPlans.TrickyValues)
        {
            var request = new ProcessRequest(Shell, "-c " + CommandLine.QuoteAlways("printf '%s' \"$1\"") + " sh " + CommandLine.QuoteAlways(value));

            var result = await runner.RunAsync(request);

            Assert.Equal(value, result.StandardOutput);
        }
    }

    [Fact]
    public async Task Uses_the_working_directory_and_the_environment()
    {
        if (!ShellAvailable)
        {
            return;
        }

        using var directory = new TempDirectory();
        var request = Sh("pwd; printf '%s\\n' \"$NTLIKE_TEST\"") with
        {
            WorkingDirectory = directory.FullName,
            Environment = new Dictionary<string, string> { ["NTLIKE_TEST"] = "valeur é" },
        };
        var lines = new List<string>();

        await new ProcessRunner().RunAsync(request, lines.Add);

        Assert.Equal([directory.FullName, "valeur é"], lines);
    }

    [Theory]
    [InlineData(
        @"C:\Users\essai\Documents\PowerShell\Modules;C:\Program Files\PowerShell\Modules;c:\program files\powershell\7\Modules\;C:\Program Files\WindowsPowerShell\Modules;C:\Windows\system32\WindowsPowerShell\v1.0\Modules",
        @"C:\Program Files\WindowsPowerShell\Modules;C:\Windows\system32\WindowsPowerShell\v1.0\Modules")]
    [InlineData(@"D:\Scripts\PowerShell\Modules; C:\Outils\pwsh\Modules", @"D:\Scripts\PowerShell\Modules")]
    [InlineData(@"C:\Program Files\PowerShell\7\Modules;", null)]
    public void Modules_of_PowerShell_7_are_not_passed_to_programs(string value, string? expected)
    {
        string[] core =
        [
            @"c:\program files\powershell\7\Modules\Microsoft.PowerShell.Security", @"C:\Program Files\PowerShell\7\Modules\Microsoft.PowerShell.Security",
            @"C:\Outils\pwsh\Modules\Microsoft.PowerShell.Security", @"C:\Windows\system32\WindowsPowerShell\v1.0\Modules\Microsoft.PowerShell.Security",
        ];
        Assert.Equal(expected, ModulePath.WithoutPowerShell7(value, @"C:\Users\essai\Documents", @"C:\Program Files", core.Contains));
    }

    [Fact]
    public async Task Timeout_kills_the_whole_process_tree()
    {
        if (!ShellAvailable)
        {
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        var request = Sh("sleep 30 & echo démarré; wait") with { Timeout = TimeSpan.FromMilliseconds(500) };

        var result = await new ProcessRunner().RunAsync(request);

        Assert.True(result.TimedOut);
        Assert.Equal(-1, result.ExitCode);
        Assert.Equal("démarré\n", result.StandardOutput);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(8), stopwatch.Elapsed.ToString());
    }

    [Fact]
    public async Task Cancellation_kills_the_process_and_throws()
    {
        if (!ShellAvailable)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var stopwatch = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ProcessRunner().RunAsync(Sh("sleep 30"), null, cancellation.Token));

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(8), stopwatch.Elapsed.ToString());
    }

    [Fact]
    public async Task Already_cancelled_token_throws_before_starting()
    {
        using var directory = new TempDirectory();
        var marker = Path.Combine(directory.FullName, "lancé");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new ProcessRunner().RunAsync(Sh($"touch '{marker}'"), null, new CancellationToken(canceled: true)));

        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task Missing_program_is_reported_in_french()
    {
        var program = Path.Combine(Path.GetTempPath(), "ntlike-programme-absent-" + Guid.NewGuid().ToString("N"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new ProcessRunner().RunAsync(new ProcessRequest(program, string.Empty)));

        Assert.StartsWith($"Impossible de démarrer « {program} »", error.Message);
    }

    [Fact]
    public async Task Program_name_is_required()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => new ProcessRunner().RunAsync(new ProcessRequest(" ", string.Empty)));
        await Assert.ThrowsAsync<ArgumentNullException>(() => new ProcessRunner().RunAsync(null!));
        Assert.Throws<ArgumentNullException>(() => new ProcessRunner(null!));
    }

    [Fact]
    public async Task Standard_input_is_closed()
    {
        if (!ShellAvailable)
        {
            return;
        }

        var result = await new ProcessRunner().RunAsync(Sh("cat; echo fin") with { Timeout = TimeSpan.FromSeconds(20) });

        Assert.False(result.TimedOut);
        Assert.Equal("fin\n", result.StandardOutput);
    }

    [Fact]
    public async Task Callback_exception_is_rethrown_after_the_process_ends()
    {
        if (!ShellAvailable)
        {
            return;
        }

        var calls = 0;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new ProcessRunner().RunAsync(
            Sh("echo un; echo deux; echo trois"),
            _ =>
            {
                calls++;
                throw new InvalidOperationException("observateur");
            }));

        Assert.Equal("observateur", error.Message);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Output_is_decoded_with_the_configured_encoding_and_a_leading_bom_is_skipped()
    {
        if (!ShellAvailable)
        {
            return;
        }

        var utf8 = await new ProcessRunner().RunAsync(Sh("printf '\\357\\273\\277é 日本 🙂\\n'"));
        var latin1 = await new ProcessRunner(Encoding.Latin1).RunAsync(Sh("printf '\\351t\\351\\n'"));

        Assert.Equal("é 日本 🙂\n", utf8.StandardOutput);
        Assert.Equal("été\n", latin1.StandardOutput);
        Assert.Same(Encoding.Latin1, new ProcessRunner(Encoding.Latin1).OutputEncoding);
    }

    [Fact]
    public async Task Long_outputs_keep_every_line_in_order()
    {
        if (!ShellAvailable)
        {
            return;
        }

        var lines = new List<string>();

        var result = await new ProcessRunner().RunAsync(Sh("i=1; while [ $i -le 5000 ]; do echo \"ligne $i\"; i=$((i+1)); done"), lines.Add);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(Enumerable.Range(1, 5000).Select(i => "ligne " + i), lines);
    }

    /// <summary>
    /// Lecture en retard (appelant lent, ordinateur chargé) alors que rien ne garde les tubes ouverts : ce que le programme a écrit est
    /// lu jusqu'au bout, même après le délai prévu pour un descendant.
    /// </summary>
    [Fact]
    public async Task Late_reading_loses_nothing()
    {
        if (!ShellAvailable)
        {
            return;
        }

        var runner = new ProcessRunner { OutputDrainTimeout = TimeSpan.FromMilliseconds(100) };
        var lines = new List<string>();

        var result = await runner.RunAsync(
            Sh("i=1; while [ $i -le 2000 ]; do echo \"ligne $i\"; i=$((i+1)); done"),
            line =>
            {
                if (lines.Count % 1000 == 0)
                {
                    Thread.Sleep(1000);
                }

                lines.Add(line);
            });

        var expected = Enumerable.Range(1, 2000).Select(i => "ligne " + i).ToList();
        Assert.Equal(expected, lines);
        Assert.Equal(string.Concat(expected.Select(l => l + "\n")), result.StandardOutput);
    }

    /// <summary>Un descendant qui écrit sans cesse ne retient pas non plus l'appelant.</summary>
    [Fact]
    public async Task Detached_descendant_that_keeps_writing_does_not_block_the_runner()
    {
        if (!ShellAvailable)
        {
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        var runner = new ProcessRunner { OutputDrainTimeout = TimeSpan.FromMilliseconds(200) };

        var result = await runner.RunAsync(Sh("(n=0; while [ $n -lt 300 ]; do echo encore; n=$((n+1)); sleep 0.1; done &); echo fin"));

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("fin\n", result.StandardOutput);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), stopwatch.Elapsed.ToString());
    }

    [Fact]
    public async Task Detached_descendant_holding_the_pipes_does_not_block_the_runner()
    {
        if (!ShellAvailable)
        {
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        var runner = new ProcessRunner { OutputDrainTimeout = TimeSpan.FromMilliseconds(500) };

        var result = await runner.RunAsync(Sh("(sleep 4 &); echo fin"));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("fin\n", result.StandardOutput);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3.5), stopwatch.Elapsed.ToString());
    }

    [Theory]
    [InlineData(850, 850)]
    [InlineData(437, 437)]
    [InlineData(1252, 1252)]
    [InlineData(65001, 65001)]
    [InlineData(0, 65001)]
    [InlineData(-1, 65001)]
    [InlineData(99999, 65001)]
    public void Code_page_encodings_fall_back_to_utf8(int codePage, int expected)
    {
        var encoding = ProcessRunner.GetEncodingOrUtf8(codePage);

        Assert.Equal(expected, encoding.CodePage);
        Assert.Empty(encoding.GetPreamble());
    }

    [Fact]
    public void Default_output_encoding_is_utf8_outside_windows()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Equal(65001, ProcessRunner.DefaultOutputEncoding.CodePage);
        Assert.Equal(65001, new ProcessRunner().OutputEncoding.CodePage);
    }

    private static ProcessRequest Sh(string command) => new(Shell, "-c " + CommandLine.QuoteAlways(command));
}
