using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Tests.Presets;

/// <summary>
/// Vérificateur minimal de schéma JSON (sous-ensemble du draft 2020-12 produit par <c>JsonSchemaExporter</c>) :
/// <c>type</c>, <c>properties</c>, <c>additionalProperties</c>, <c>items</c>, <c>enum</c>, <c>anyOf</c>, <c>pattern</c>,
/// <c>minimum</c>, <c>maximum</c>, <c>$ref</c> local. Un mot-clé inconnu fait échouer la vérification (le test signale ainsi
/// une évolution du schéma généré qu'il faudrait prendre en charge ici).
/// </summary>
internal sealed class JsonSchemaChecker
{
    private static readonly HashSet<string> Annotations = new(StringComparer.Ordinal)
    {
        "$schema", "title", "description", "default", "format",
    };

    private readonly JsonObject _root;

    /// <param name="root">Schéma (relu depuis son texte : les valeurs construites en mémoire sont normalisées).</param>
    public JsonSchemaChecker(JsonObject root) => _root = Normalize(root)!.AsObject();

    /// <summary>Problèmes de conformité de <paramref name="instance"/> (vide si le document est conforme).</summary>
    public IReadOnlyList<string> Check(JsonNode? instance)
    {
        var problems = new List<string>();
        Check(Normalize(instance), _root, "$", problems, depth: 0);
        return problems;
    }

    private static JsonNode? Normalize(JsonNode? node) => node is null ? null : JsonNode.Parse(node.ToJsonString());

    private void Check(JsonNode? instance, JsonNode schemaNode, string path, List<string> problems, int depth)
    {
        if (depth > 64)
        {
            problems.Add($"{path} : imbrication du schéma trop profonde.");
            return;
        }

        if (schemaNode is JsonValue boolean && boolean.TryGetValue(out bool allowed))
        {
            if (!allowed)
            {
                problems.Add($"{path} : aucune valeur n'est autorisée ici.");
            }

            return;
        }

        if (schemaNode is not JsonObject schema)
        {
            problems.Add($"{path} : schéma invalide.");
            return;
        }

        foreach (var (keyword, _) in schema)
        {
            if (!Annotations.Contains(keyword) && keyword is not ("type" or "properties" or "additionalProperties" or "items"
                or "enum" or "anyOf" or "pattern" or "minimum" or "maximum" or "$ref"))
            {
                problems.Add($"{path} : mot-clé de schéma non pris en charge par le vérificateur : {keyword}.");
            }
        }

        if (schema["$ref"] is JsonValue reference)
        {
            Check(instance, Resolve(reference.GetValue<string>()), path, problems, depth + 1);
        }

        if (schema["type"] is { } type)
        {
            var types = type is JsonArray array ? array.Select(t => t!.GetValue<string>()).ToList() : [type.GetValue<string>()];
            if (!types.Any(t => HasType(instance, t)))
            {
                problems.Add($"{path} : type {Describe(instance)} au lieu de {string.Join(" ou ", types)}.");
                return;
            }
        }

        if (schema["enum"] is JsonArray values && !values.Any(v => JsonNode.DeepEquals(v, instance)))
        {
            problems.Add($"{path} : valeur {instance?.ToJsonString() ?? "null"} hors de l'énumération {values.ToJsonString()}.");
        }

        if (schema["anyOf"] is JsonArray alternatives
            && !alternatives.Any(alternative => Probe(instance, alternative!, path, depth)))
        {
            problems.Add($"{path} : aucune des alternatives (anyOf) ne convient à {instance?.ToJsonString() ?? "null"}.");
        }

        if (instance is JsonValue scalar)
        {
            if (schema["pattern"] is JsonValue pattern && scalar.TryGetValue(out string? text)
                && !Regex.IsMatch(text, pattern.GetValue<string>(), RegexOptions.CultureInvariant))
            {
                problems.Add($"{path} : « {text} » ne respecte pas le motif {pattern.GetValue<string>()}.");
            }

            if (scalar.GetValueKind() == JsonValueKind.Number)
            {
                var number = scalar.GetValue<decimal>();
                if (schema["minimum"] is JsonValue minimum && number < minimum.GetValue<decimal>())
                {
                    problems.Add($"{path} : {number.ToString(CultureInfo.InvariantCulture)} est inférieur au minimum {minimum}.");
                }

                if (schema["maximum"] is JsonValue maximum && number > maximum.GetValue<decimal>())
                {
                    problems.Add($"{path} : {number.ToString(CultureInfo.InvariantCulture)} est supérieur au maximum {maximum}.");
                }
            }
        }

        if (instance is JsonObject obj)
        {
            var properties = schema["properties"] as JsonObject;
            foreach (var (name, value) in obj)
            {
                var childPath = path + "." + name;
                if (properties?[name] is { } propertySchema)
                {
                    Check(value, propertySchema, childPath, problems, depth + 1);
                }
                else if (schema["additionalProperties"] is { } additional)
                {
                    Check(value, additional, childPath, problems, depth + 1);
                }
            }
        }

        if (instance is JsonArray items && schema["items"] is { } itemSchema)
        {
            for (var i = 0; i < items.Count; i++)
            {
                Check(items[i], itemSchema, path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]", problems, depth + 1);
            }
        }
    }

    private bool Probe(JsonNode? instance, JsonNode schema, string path, int depth)
    {
        var problems = new List<string>();
        Check(instance, schema, path, problems, depth + 1);
        return problems.Count == 0;
    }

    private JsonNode Resolve(string reference)
    {
        if (!reference.StartsWith("#", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Référence externe non prise en charge : " + reference);
        }

        JsonNode node = _root;
        foreach (var raw in reference[1..].Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var segment = raw.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            node = node switch
            {
                JsonObject o => o[segment] ?? throw new InvalidOperationException("Référence introuvable : " + reference),
                JsonArray a => a[int.Parse(segment, CultureInfo.InvariantCulture)] ?? throw new InvalidOperationException("Référence introuvable : " + reference),
                _ => throw new InvalidOperationException("Référence introuvable : " + reference),
            };
        }

        return node;
    }

    private static bool HasType(JsonNode? instance, string type) => type switch
    {
        "null" => instance is null,
        "object" => instance is JsonObject,
        "array" => instance is JsonArray,
        "string" => instance is JsonValue v && v.GetValueKind() == JsonValueKind.String,
        "boolean" => instance is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
        "number" => instance is JsonValue v && v.GetValueKind() == JsonValueKind.Number,
        "integer" => instance is JsonValue v && v.GetValueKind() == JsonValueKind.Number && decimal.IsInteger(v.GetValue<decimal>()),
        _ => throw new InvalidOperationException("Type de schéma inconnu : " + type),
    };

    private static string Describe(JsonNode? instance) => instance switch
    {
        null => "null",
        JsonObject => "objet",
        JsonArray => "tableau",
        JsonValue v => v.GetValueKind().ToString(),
        _ => "inconnu",
    };
}
