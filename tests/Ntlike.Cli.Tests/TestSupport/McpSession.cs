using System.IO.Pipelines;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Ntlike.Cli.Mcp;

namespace Ntlike.Cli.Tests.TestSupport;

/// <summary>Réponse d'un outil : son texte, et ce texte lu en JSON.</summary>
internal sealed record McpAnswer(bool IsError, string Text)
{
    public JsonObject Json => (JsonObject)JsonNode.Parse(Text)!;

    public JsonNode? Data => Json["data"];

    public string? Error => (string?)Json["error"];
}

/// <summary>Vrai client MCP relié au serveur par deux flux ; les commandes ont les services simulés de <see cref="CliTestHost"/>.</summary>
internal sealed class McpSession : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly AssistantServer _server;
    private readonly StreamServerTransport _transport;
    private readonly Task _run;

    private McpSession(CliTestHost host, AssistantRights rights, string link, Pipe requests, Pipe answers)
    {
        _server = new AssistantServer(new CommandServices(() => new ServiceCollection { host.Services }), new PresetLinkName(link), rights);
        _transport = new StreamServerTransport(requests.Reader.AsStream(), answers.Writer.AsStream());
        _run = _server.RunAsync(_transport, null, _stop.Token);
    }

    public McpClient Client { get; private set; } = null!;

    /// <summary>Questions posées à la personne.</summary>
    public List<string> Questions { get; } = [];

    /// <summary>Réponse de la personne ; « decline » par défaut.</summary>
    public string Answer { get; set; } = "decline";

    /// <summary>Ce qui se passe pendant que la personne lit la question.</summary>
    public Action? Asked { get; set; }

    /// <param name="host">Services des commandes.</param>
    /// <param name="allowChanges">Droit de changer.</param>
    /// <param name="showNames">Noms montrés.</param>
    /// <param name="canAsk">L'application sait interroger la personne.</param>
    /// <param name="version">Version du protocole ; la plus récente par défaut.</param>
    /// <param name="link">Canal vers la fenêtre ; aucun par défaut.</param>
    public static async Task<McpSession> OpenAsync(CliTestHost host, bool allowChanges = false, bool showNames = false, bool canAsk = true, string? version = null, string? link = null)
    {
        var (requests, answers) = (new Pipe(), new Pipe());
        var session = new McpSession(host, new AssistantRights(allowChanges, showNames), link ?? "ntlike-test-" + Guid.NewGuid().ToString("N")[..12], requests, answers);
        var options = new McpClientOptions { ClientInfo = new Implementation { Name = "essai", Version = "1" }, ProtocolVersion = version };
        if (canAsk)
        {
            options.Handlers = new McpClientHandlers
            {
                ElicitationHandler = (request, _) =>
                {
                    session.Questions.Add(request!.Message);
                    session.Asked?.Invoke();
                    return ValueTask.FromResult(new ElicitResult { Action = session.Answer });
                },
            };
        }

        session.Client = await McpClient.CreateAsync(new StreamClientTransport(requests.Writer.AsStream(), answers.Reader.AsStream()), options);
        return session;
    }

    public async Task<McpAnswer> CallAsync(string tool, object? arguments = null)
    {
        var values = arguments is null ? null : JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(arguments));
        var result = await Client.CallToolAsync(tool, values);
        return new McpAnswer(result.IsError == true, string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await _stop.CancelAsync();
        try
        {
            await _run.WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (OperationCanceledException)
        {
            // Arrêt demandé.
        }

        await _transport.DisposeAsync();
        await _server.DisposeAsync();
        _stop.Dispose();
    }
}
