using System.Globalization;
using System.Text.Json.Nodes;
using Ntlike.Core.Serialization;

namespace Ntlike.Cli.Mcp;

/// <summary>
/// Réponses courtes : une liste se lit par pages, et une partie trop longue d'un objet est remplacée par
/// <c>{"part":"steps","count":240}</c>, à redemander avec <c>part</c>.
/// </summary>
internal static class ResultPages
{
    /// <summary>Taille d'une réponse, en caractères : environ six mille mots-clés, ce qu'un assistant relit sans peine.</summary>
    public const int MaxLength = 24_000;

    /// <param name="data">Résultat complet.</param>
    /// <param name="part">Partie voulue (<c>steps[3].actions</c>) ; null = tout.</param>
    /// <param name="cursor">Valeur de <c>next</c> dans la page précédente.</param>
    public static JsonObject Of(JsonNode? data, string? part, string? cursor)
    {
        var node = Find(data, part);
        var start = 0;
        if (!string.IsNullOrEmpty(cursor) && (!int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out start) || node is not JsonArray))
        {
            throw new CliException(ExitCodes.InvalidArguments, "Ce curseur n'est pas celui de cette liste.");
        }

        var result = new JsonObject();
        if (node is not JsonArray list)
        {
            result["data"] = Shorten(node, part ?? string.Empty);
            return result;
        }

        var page = new JsonArray();
        var length = 0;
        var index = start;
        for (; index < list.Count; index++)
        {
            var item = Shorten(list[index], $"{part}[{index}]");
            length += Length(item);
            if (page.Count > 0 && length > MaxLength)
            {
                break;
            }

            page.Add(item);
        }

        result["data"] = page;
        result["total"] = list.Count;
        if (index < list.Count)
        {
            result["next"] = index.ToString(CultureInfo.InvariantCulture);
        }

        return result;
    }

    private static JsonNode? Find(JsonNode? data, string? part)
    {
        var node = data;
        foreach (var segment in (part ?? string.Empty).Replace("[", ".[", StringComparison.Ordinal).Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            node = segment[0] == '['
                ? node is JsonArray array && int.TryParse(segment.Trim('[', ']'), NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < array.Count ? array[index] : null
                : (node as JsonObject)?[segment];
            if (node is null)
            {
                throw new CliException(ExitCodes.InvalidArguments, $"La réponse n'a pas de partie « {part} ».");
            }
        }

        return node;
    }

    private static JsonNode? Shorten(JsonNode? node, string path)
    {
        if (Length(node) <= MaxLength)
        {
            return node?.DeepClone();
        }

        switch (node)
        {
            case JsonObject item:
                var result = (JsonObject)item.DeepClone();
                foreach (var (name, _) in item.OrderByDescending(p => Length(p.Value)).ToList())
                {
                    if (Length(result) <= MaxLength)
                    {
                        break;
                    }

                    var part = path.Length == 0 ? name : path + "." + name;
                    result[name] = item[name] switch
                    {
                        JsonArray array => new JsonObject { ["part"] = part, ["count"] = array.Count },
                        JsonObject => new JsonObject { ["part"] = part },
                        var value => Shorten(value, part),
                    };
                }

                return result;
            case JsonArray list:
                return new JsonObject { ["part"] = path, ["count"] = list.Count };
            case JsonValue value when value.TryGetValue(out string? text):
                return JsonValue.Create(string.Concat(text.AsSpan(0, MaxLength / 2), $"… ({text.Length} caractères)"));
            default:
                return node?.DeepClone();
        }
    }

    private static int Length(JsonNode? node) => node?.ToJsonString(NtlikeJson.Options).Length ?? 4;
}
