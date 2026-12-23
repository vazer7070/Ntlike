using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ntlike.Core.Linux.Install;

/// <summary>Réponses écrites en JSON : archinstall et Agama.</summary>
internal static class AnswerJson
{
    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly JsonDocumentOptions Reading = new() { CommentHandling = JsonCommentHandling.Disallow };

    public static string Text(JsonObject root) => root.ToJsonString(Format) + "\n";

    /// <summary>Objet que contient le texte, ou null.</summary>
    public static JsonObject? Parse(string text)
    {
        try
        {
            return JsonNode.Parse(text, documentOptions: Reading) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Objet du texte, ou ce qui empêche de le lire.</summary>
    public static (JsonObject? Root, LinuxAnswerProblem? Problem) Read(string text)
    {
        try
        {
            return JsonNode.Parse(text, documentOptions: Reading) is JsonObject root ? (root, null) : (null, new(0, "Objet JSON attendu."));
        }
        catch (JsonException error)
        {
            return (null, new((int)(error.LineNumber ?? 0) + 1, "JSON illisible."));
        }
    }

    /// <summary>Ajoute les clés de <paramref name="text"/> ; celles d'un objet présent des deux côtés sont réunies.</summary>
    /// <param name="root">Objet complété.</param>
    /// <param name="text">Objet JSON.</param>
    /// <param name="lists">Listes complétées au lieu d'être remplacées (<c>software/packages</c>, <c>scripts/*</c>).</param>
    public static void Merge(JsonObject root, string? text, params string[] lists)
    {
        if (!string.IsNullOrWhiteSpace(text) && Parse(text) is { } extra)
        {
            Merge(root, extra, string.Empty, lists);
        }
    }

    public static JsonArray Array(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode)JsonValue.Create(v))]);

    public static string? String(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>Première ligne où paraît une clé ; 0 si elle est absente.</summary>
    public static int LineOf(string text, string key) => text.IndexOf($"\"{key}\"", StringComparison.Ordinal) is >= 0 and var at ? text.AsSpan(0, at).Count('\n') + 1 : 0;

    private static void Merge(JsonObject root, JsonObject extra, string parent, string[] lists)
    {
        foreach (var (key, value) in extra)
        {
            if (value is JsonObject inner && root[key] is JsonObject present)
            {
                Merge(present, inner, parent + key + "/", lists);
            }
            else if (value is JsonArray added && root[key] is JsonArray list && lists.Any(l => l == parent + key || l == parent + "*"))
            {
                foreach (var item in added)
                {
                    list.Add(item?.DeepClone());
                }
            }
            else
            {
                root[key] = value?.DeepClone();
            }
        }
    }
}
