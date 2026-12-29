using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Ntlike.Core.Import;
using Ntlike.Core.Serialization;

namespace Ntlike.Cli.Mcp;

/// <summary>Paramètre d'un outil.</summary>
/// <param name="Name">Nom, sans accent.</param>
/// <param name="Schema">Type et description.</param>
internal sealed record ToolParameter(string Name, JsonObject Schema, bool IsRequired = false)
{
    public static ToolParameter Text(string name, string description, bool isRequired = false) => new(name, new JsonObject { ["type"] = "string", ["description"] = description }, isRequired);

    public static ToolParameter Flag(string name, string description) => new(name, new JsonObject { ["type"] = "boolean", ["description"] = description });

    public static ToolParameter Choice(string name, string description, IEnumerable<string> values, bool isRequired = true) =>
        new(name, new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. values.Select(v => (JsonNode)v)]), ["description"] = description }, isRequired);

    public static ToolParameter Part { get; } = Text("part", "Partie de la réponse à lire, telle que « part » la nomme.");

    public static ToolParameter Cursor { get; } = Text("cursor", "Valeur de « next » : suite de la liste ou du texte.");
}

/// <summary>Appel d'un outil.</summary>
internal sealed record ToolCall(RequestContext<CallToolRequestParams> Request, JsonObject Arguments)
{
    public string? Text(string name) => Arguments[name] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text : null;

    public bool Flag(string name) => Arguments[name] is JsonValue value && value.TryGetValue(out bool flag) && flag;

    public string Required(string name) => Text(name) ?? throw new CliException(ExitCodes.InvalidArguments, $"Il manque « {name} ».");
}

/// <summary>Réponse d'un outil.</summary>
/// <param name="Origin">D'où viennent les textes : <c>ntlike</c>, <c>preset</c>, <c>image</c>, <c>server</c>, <c>file</c>.</param>
/// <param name="Data">Contenu.</param>
internal sealed record ToolResult(string Origin, JsonNode? Data)
{
    /// <summary>Remarques de la commande.</summary>
    public string? Notes { get; init; }

    /// <summary>Code de sortie, s'il n'est pas 0.</summary>
    public int ExitCode { get; init; }
}

/// <summary>Outil du serveur : contrôle les paramètres, fait passer toute réponse et toute erreur par <see cref="SafeOutput"/>.</summary>
internal sealed class NtlikeTool : McpServerTool
{
    private readonly IReadOnlyList<ToolParameter> _parameters;
    private readonly Func<ToolCall, CancellationToken, Task<ToolResult>> _run;
    private readonly SafeOutput _output;

    public NtlikeTool(string name, string title, string description, IReadOnlyList<ToolParameter> parameters, bool changes, bool openWorld, SafeOutput output, Func<ToolCall, CancellationToken, Task<ToolResult>> run)
    {
        (_run, _output) = (run, output);
        _parameters = changes ? parameters : [.. parameters, ToolParameter.Part, ToolParameter.Cursor];
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(_parameters.Select(p => KeyValuePair.Create(p.Name, (JsonNode?)p.Schema.DeepClone()))),
            ["additionalProperties"] = false,
        };
        if (_parameters.Any(p => p.IsRequired))
        {
            schema["required"] = new JsonArray([.. _parameters.Where(p => p.IsRequired).Select(p => (JsonNode)p.Name)]);
        }

        ProtocolTool = new Tool
        {
            Name = name,
            Title = title,
            Description = description,
            InputSchema = JsonSerializer.SerializeToElement(schema),
            Annotations = new ToolAnnotations { Title = title, ReadOnlyHint = !changes, DestructiveHint = changes, OpenWorldHint = openWorld },
        };
    }

    public override Tool ProtocolTool { get; }

    public override IReadOnlyList<object> Metadata => [];

    public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
    {
        try
        {
            var call = new ToolCall(request, Read(request.Params?.Arguments));
            var result = await _run(call, cancellationToken).ConfigureAwait(false);

            // Le tri des pages d'abord : le masquage ne lit que ce qui part.
            var page = ResultPages.Of(result.Data, call.Text("part"), call.Text("cursor"), _output.Clean);
            page.Insert(0, "origin", result.Origin);
            if (result.ExitCode != 0)
            {
                page["exitCode"] = result.ExitCode;
            }

            if (!string.IsNullOrWhiteSpace(result.Notes))
            {
                page["notes"] = result.Notes.Trim();
            }

            return Answer(page, isError: false);
        }
        catch (InputRequiredException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var (_, label, message, advice) = ExceptionHandler.Describe(ex);
            return Answer(new JsonObject { ["error"] = ex is ConsentException or PresetPatchException or CliException ? message : $"{label} : {message}", ["advice"] = advice, ["path"] = (ex as PresetPatchException)?.Path }, isError: true);
        }
    }

    private CallToolResult Answer(JsonObject content, bool isError)
    {
        foreach (var name in content.Where(p => p.Value is null).Select(p => p.Key).ToList())
        {
            content.Remove(name);
        }

        return new CallToolResult { Content = [new TextContentBlock { Text = _output.Clean(content)!.ToJsonString(CompactJson.Options) }], IsError = isError };
    }

    private JsonObject Read(IDictionary<string, JsonElement>? arguments)
    {
        var result = new JsonObject();
        foreach (var (name, value) in arguments ?? new Dictionary<string, JsonElement>())
        {
            var parameter = _parameters.FirstOrDefault(p => p.Name == name) ?? throw new CliException(ExitCodes.InvalidArguments, $"« {name} » n'existe pas.", $"Paramètres : {string.Join(", ", _parameters.Select(p => p.Name))}.");
            var isRight = (string?)parameter.Schema["type"] switch
            {
                "string" => value.ValueKind == JsonValueKind.String,
                "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
                "array" => value.ValueKind == JsonValueKind.Array,
                _ => true,
            };
            if (value.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            if (!isRight)
            {
                throw new CliException(ExitCodes.InvalidArguments, $"« {name} » attend le type « {parameter.Schema["type"]} ».");
            }

            if (parameter.Schema["enum"] is JsonArray choices && !choices.Any(c => (string?)c == value.GetString()))
            {
                throw new CliException(ExitCodes.InvalidArguments, $"« {name} » : {string.Join(", ", choices.Select(c => (string?)c))}.");
            }

            result[name] = JsonNode.Parse(value.GetRawText());
        }

        return _parameters.FirstOrDefault(p => p.IsRequired && !result.ContainsKey(p.Name)) is { } missing
            ? throw new CliException(ExitCodes.InvalidArguments, $"Il manque « {missing.Name} ».")
            : result;
    }
}

/// <summary>Même écriture que les sorties <c>--json</c>, sans mise en page.</summary>
internal static class CompactJson
{
    public static JsonSerializerOptions Options { get; } = new(NtlikeJson.Options) { WriteIndented = false };
}
