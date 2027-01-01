using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Execution;
using Ntlike.Core.Utilities;
using Ntlike.Tests.Shared;

namespace Ntlike.Cli.Tests.Mcp;

/// <summary>
/// <c>tests/EndToEnd/Test-Assistant.ps1</c>, que la CI joue avec les programmes publiés, joué ici avec celui de ces tests : un outil ajouté
/// sans que l'essai le sache se voit avant.
/// </summary>
public sealed class AssistantTrialTests : IDisposable
{
    private readonly TemporaryDirectory _reports = new();

    public void Dispose() => _reports.Dispose();

    [PowerShellFact]
    public async Task TheTrialOfThePublishedPrograms_PassesWithThisOne()
    {
        var program = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "ntlike.exe" : "ntlike");
        var script = RepositoryFiles.PathOf("tests", "EndToEnd", "Test-Assistant.ps1");

        var result = await new ProcessRunner().RunAsync(new ProcessRequest(
            PowerShellEngine.Seven!,
            CommandLine.Join(["-NoProfile", "-NonInteractive", "-File", script, "-Program", program, "-ReportDirectory", _reports.Path]))
        {
            Timeout = TimeSpan.FromMinutes(5),
        });

        Assert.True(result.ExitCode == 0, result.StandardOutput + result.StandardError);
        Assert.Contains("Outils qui changent", result.StandardOutput);
    }
}
