using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Assistants;
using Ntlike.Core.Utilities;

namespace Ntlike.Cli.Tests.Mcp;

public sealed class McpCommandTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();
    private readonly CliTestHost _host = new();
    private readonly AssistantAccessFile _access;

    public McpCommandTests()
    {
        _access = new AssistantAccessFile(_directory.File("settings.json"));
        _host.Services.AddSingleton(_access);
    }

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void Add_List_Remove_KeepTheRightsOfEachApplication()
    {
        var added = _host.Run("mcp", "add", "Bureau");
        Assert.Equal(ExitCodes.Success, added.ExitCode);
        Assert.Equal(["mcp", "--application", "Bureau"], JsonNode.Parse(added.Output)!["mcpServers"]!["ntlike"]!["args"]!.AsArray().Select(a => (string?)a));
        Assert.Contains("peut lire.", added.Errors);
        Assert.False(_access.Find("bureau")!.AllowChanges);

        _host.Run("mcp", "add", "Bureau", "--allow-changes");
        Assert.True(Assert.Single(_access.Load()).AllowChanges);
        Assert.Equal(1, JsonDocument.Parse(_host.Run("mcp", "list", "--json").Output).RootElement.GetArrayLength());
        Assert.Contains("changer", _host.Run("mcp", "list").Output);

        Assert.Equal(ExitCodes.Success, _host.Run("mcp", "remove", "Bureau").ExitCode);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("mcp", "remove", "Bureau").ExitCode);
        Assert.Contains("Aucune application", _host.Run("mcp", "list").Output);
    }

    /// <summary>Le vrai programme, lancé comme une application le lance : la sortie standard ne porte que le protocole.</summary>
    [Fact]
    public async Task TheRealProgram_AnswersARealClient()
    {
        var preset = _directory.Save(TestPresets.WithSecrets());
        var errors = new List<string>();
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Command = RealProcessTests.FindDotNet(),
            Arguments = [typeof(Program).Assembly.Location, "mcp", "--application", "Inconnue-" + Guid.NewGuid().ToString("N")],
            StandardErrorLines = errors.Add,
        });
        await using var client = await McpClient.CreateAsync(transport);

        Assert.Equal(("ntlike", NtlikeVersion.Current), (client.ServerInfo?.Name, client.ServerInfo?.Version));

        // Une application que personne n'a inscrite ne fait que lire.
        Assert.DoesNotContain(await client.ListToolsAsync(), t => t.Name == "preset_edit");
        var read = await client.CallToolAsync("preset", new Dictionary<string, object?> { ["action"] = "read", ["preset"] = preset });
        var text = Assert.IsType<TextContentBlock>(Assert.Single(read.Content)).Text;
        Assert.False(read.IsError == true, text);
        Assert.Contains("Poste avec secrets", text);
        Assert.All(TestPresets.Secrets, s => Assert.DoesNotContain(s, text));
        var catalogue = await client.CallToolAsync("catalogue", new Dictionary<string, object?> { ["action"] = "documentation", ["document"] = "presets" });
        Assert.False(catalogue.IsError == true);
        await client.DisposeAsync();
        Assert.Empty(errors);
    }
}
