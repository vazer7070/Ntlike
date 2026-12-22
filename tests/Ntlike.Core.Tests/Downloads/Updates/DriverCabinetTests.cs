using System.Text.RegularExpressions;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Tests.Downloads.Updates;

public sealed class DriverCabinetTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ntlike-pilote-").FullName;

    private string Folder => Path.Combine(_root, "Intel - Net");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task EverythingIsExtracted_AndTheFolderAppearsAtTheEnd()
    {
        var runner = new Runner(output => File.WriteAllText(Path.Combine(output, "e1d.INF"), "[Version]"));
        Assert.False(DriverCabinet.IsExtracted(Folder));

        await DriverCabinet.ExtractAsync([Path.Combine(_root, "a.cab")], Folder, runner, DefaultToolLocator.Instance);

        Assert.True(DriverCabinet.IsExtracted(Folder));
        Assert.Equal([Folder], Directory.GetDirectories(_root));
        var request = Assert.Single(runner.Requests);
        Assert.Contains("a.cab\"", request.Arguments);
        if (OperatingSystem.IsWindows())
        {
            Assert.EndsWith("expand.exe", request.FileName, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(" -F:* ", request.Arguments);
        }
    }

    [Fact]
    public async Task SeveralCabinets_HaveTheirOwnFolder()
    {
        var runner = new Runner(output => File.WriteAllText(Path.Combine(output, "e1d.inf"), "[Version]"));
        await DriverCabinet.ExtractAsync([Path.Combine(_root, "a.cab"), Path.Combine(_root, "b.cab")], Folder, runner, DefaultToolLocator.Instance);
        Assert.True(File.Exists(Path.Combine(Folder, "1", "e1d.inf")));
        Assert.True(File.Exists(Path.Combine(Folder, "2", "e1d.inf")));
    }

    [Theory]
    [InlineData(1, true, "(code 1)")]
    [InlineData(0, false, ".inf")]
    public async Task Failures_LeaveNothing(int exitCode, bool withInf, string expected)
    {
        var runner = new Runner(output =>
        {
            if (withInf)
            {
                File.WriteAllText(Path.Combine(output, "e1d.inf"), "[Version]");
            }
        })
        { ExitCode = exitCode };
        var error = await Assert.ThrowsAsync<DownloadException>(() =>
            DriverCabinet.ExtractAsync([Path.Combine(_root, "a.cab")], Folder, runner, DefaultToolLocator.Instance));
        Assert.Contains(expected, error.Message);
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task MissingTool_IsOneSentence()
    {
        var runner = new Runner(_ => throw new System.ComponentModel.Win32Exception(2));
        var error = await Assert.ThrowsAsync<DownloadException>(() =>
            DriverCabinet.ExtractAsync([Path.Combine(_root, "a.cab")], Folder, runner, DefaultToolLocator.Instance));
        Assert.Equal("Extraction du pilote impossible.", error.Message);
    }

    private sealed class Runner(Action<string> extract) : IProcessRunner
    {
        public List<ProcessRequest> Requests { get; } = [];

        public int ExitCode { get; init; }

        public Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            extract(Regex.Matches(request.Arguments, "\"([^\"]+)\"").Select(m => m.Groups[1].Value).Single(p => p.Contains(".partiel", StringComparison.Ordinal)));
            return Task.FromResult(new ProcessResult(ExitCode, string.Empty, string.Empty, TimeSpan.Zero));
        }
    }
}
