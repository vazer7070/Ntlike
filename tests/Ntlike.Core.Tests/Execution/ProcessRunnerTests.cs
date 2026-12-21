using System.Diagnostics;
using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Execution;

public sealed class OutputLineSplitterTests
{
    [Theory]
    [InlineData("a\nb\n", new[] { "a", "b" })]
    [InlineData("a\r\nb\r\n", new[] { "a", "b" })]
    [InlineData("a\n\nb", new[] { "a", "", "b" })]
    [InlineData("a\r\n\r\nb", new[] { "a", "", "b" })]
    [InlineData("10 %\r20 %\r30 %\r\nfin\n", new[] { "10 %", "20 %", "30 %", "fin" })]
    [InlineData("\r10 %\r", new[] { "10 %" })]
    [InlineData("abc\r\r\n", new[] { "abc" })]
    [InlineData("a\r\n\r\r\nb", new[] { "a", "", "b" })]
    [InlineData("\n", new[] { "" })]
    [InlineData("\r\n", new[] { "" })]
    [InlineData("sans fin", new[] { "sans fin" })]
    [InlineData("", new string[0])]
    public void Splits_lines_on_lf_crlf_and_lone_cr(string text, string[] expected)
    {
        Assert.Equal(expected, Split(text));
        Assert.Equal(expected, Split(text.Select(c => c.ToString()).ToArray()));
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

    private static List<string> Split(params string[] chunks)
    {
        var lines = new List<string>();
        var splitter = new OutputLineSplitter(lines.Add);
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
        var latin1 = await new ProcessRunner(Encoding.Latin1).RunAsync(Sh("printf 'é\\n'"));

        Assert.Equal("é 日本 🙂\n", utf8.StandardOutput);
        Assert.Equal("Ã©\n", latin1.StandardOutput);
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
