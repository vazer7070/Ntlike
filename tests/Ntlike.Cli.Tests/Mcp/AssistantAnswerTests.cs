using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Cli.Tests.Mcp;

/// <summary>Ce que disent les réponses : l'état vrai d'une opération, un long texte en entier, une recherche sans accents.</summary>
public sealed class AssistantAnswerTests : IDisposable
{
    private const string Media = @"C:\Media\Win11";

    private readonly TemporaryDirectory _directory = new();
    private readonly CliTestHost _host = CliTestHost.Windows();

    public AssistantAnswerTests()
    {
        _host.Dism.Images = [TestPresets.Edition()];
        _host.Files.Add(Media + @"\sources\install.wim").Add(Media + @"\sources\boot.wim").Add(Media + @"\setup.exe");
        _host.Runner.Handler = _ => FakeProcessRunner.Ok();
    }

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public async Task ABuildThatWentOnAfterAFailure_IsNotAFailedBuild()
    {
        _host.Runner.Handler = r => r.Arguments.Contains("/Export-Image", StringComparison.Ordinal) ? new ProcessResult(5, "Error: 5", string.Empty, TimeSpan.FromSeconds(1)) : FakeProcessRunner.Ok();
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);

        await session.CallAsync("build_run", new { action = "start", preset = _directory.Save(TestPresets.Simple()), source = Media, workspace = @"C:\NTLike", continueOnError = true });
        var state = (await session.CallAsync("build", new { action = "state", wait = 30 })).Data!;

        Assert.Equal((ExitCodes.CompletedWithErrors, "completedWithErrors"), ((int?)state["exitCode"], (string?)state["state"]));
    }

    [Fact]
    public async Task AChangeThatWaitsForARestart_HasSucceeded()
    {
        var registry = new InMemoryRegistryEditor();
        const string version = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        registry.Set(version, "EditionID", RegistryValueType.String, "Professional");
        registry.Set(version, "CurrentBuildNumber", RegistryValueType.String, "26200");
        registry.Set(@"HKLM\SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName", "ComputerName", RegistryValueType.String, "PC-12");
        _host.Services.AddSingleton<IRegistryEditor>(registry);
        _host.Runner.Handler = _ => FakeProcessRunner.Ok(exitCode: 3010);
        var preset = new Preset { Name = "Poste" };
        preset.Services.Remove.Add("DiagTrack");
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);
        session.Answer = "accept";

        await session.CallAsync("host_run", new { action = "apply", preset = _directory.Save(preset) });
        var state = await session.CallAsync("build", new { action = "state", wait = 30 });

        Assert.Equal((ExitCodes.RestartRequired, "succeeded", true), ((int?)state.Data!["exitCode"], (string?)state.Data["state"], (bool?)state.Data["restartRequired"]));
    }

    /// <summary>Un texte plus long qu'une réponse se lit en entier, ligne par ligne, et aucun secret n'échappe au masque entre deux pages.</summary>
    [Fact]
    public async Task ALongText_IsReadToItsEnd()
    {
        var preset = TestPresets.WithSecrets();
        var text = string.Join('\n', Enumerable.Range(0, 2_500).Select(i => $"echo ligne {i} {TestPresets.JoinPassword} é"));
        preset.Commands.Add(new BuildCommandItem { Name = "Long", Kind = BuildCommandKind.Cmd, Content = text });
        var file = _directory.Save(preset);
        await using var session = await McpSession.OpenAsync(_host, showNames: true);

        var first = await session.CallAsync("preset", new { action = "read", preset = file, path = "commands[0].content" });
        Assert.Contains("suite : part content", first.Text);

        var read = new StringBuilder();
        string? cursor = null;
        var pages = 0;
        do
        {
            var call = new JsonObject { ["action"] = "read", ["preset"] = file, ["path"] = "commands[0].content", ["part"] = "content" };
            if (cursor is not null)
            {
                call["cursor"] = cursor;
            }

            var page = await session.CallAsync("preset", call);
            Assert.False(page.IsError, page.Text);
            Assert.DoesNotContain(TestPresets.JoinPassword, page.Text);
            read.Append((string?)page.Data);
            cursor = (string?)page.Json["next"];
            pages++;
        }
        while (cursor is not null && pages < 50);

        Assert.InRange(pages, 2, 10);
        Assert.Equal(2_500, read.ToString().Split('\n').Length);
        Assert.EndsWith(" é", read.ToString());
        Assert.StartsWith("echo ligne 0 ", read.ToString());
    }

    [Theory]
    [InlineData("telemetrie", "Télémétrie")]
    [InlineData("etat de l'image", "ÉTAT DE L’IMAGE")]
    public async Task TheDocumentation_IsSearchedWithoutAccents(string typed, string written)
    {
        await using var session = await McpSession.OpenAsync(_host);

        var found = (JsonArray)(await session.CallAsync("catalogue", new { action = "documentation", search = typed })).Data!;
        var same = (JsonArray)(await session.CallAsync("catalogue", new { action = "documentation", search = written })).Data!;

        Assert.NotEmpty(found);
        Assert.Equal(same.ToJsonString(), found.ToJsonString());
    }
}
