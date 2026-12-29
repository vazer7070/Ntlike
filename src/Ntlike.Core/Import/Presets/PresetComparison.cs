using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Import;

/// <summary>Nature d'une différence entre deux presets.</summary>
public enum PresetDifferenceKind
{
    /// <summary>Absent du premier.</summary>
    Added,

    /// <summary>Absent du second.</summary>
    Removed,

    /// <summary>Valeurs différentes.</summary>
    Changed,

    /// <summary>Mêmes éléments, dans un autre ordre.</summary>
    Reordered,
}

/// <summary>Différence entre deux presets.</summary>
/// <param name="Part">Partie du preset.</param>
/// <param name="Path">Réglage, avec l'indice de l'élément dans la liste où il se trouve : <c>services.changes[2].startMode</c>.</param>
/// <param name="Item">Élément de liste concerné (nom, chemin…), ou null.</param>
/// <param name="Before">Valeur du premier preset ; un secret est masqué ; null = absent.</param>
/// <param name="After">Valeur du second preset.</param>
public sealed record PresetDifference(PresetPart Part, PresetDifferenceKind Kind, string Path, string? Item, string? Before, string? After)
{
    public override string ToString() => Path + (Item is null ? string.Empty : $" ({Item})") + Kind switch
    {
        PresetDifferenceKind.Added => " : ajouté" + (After is null || After == Item ? string.Empty : " : " + After),
        PresetDifferenceKind.Removed => " : retiré" + (Before is null || Before == Item ? string.Empty : " : " + Before),
        PresetDifferenceKind.Reordered => " : ordre changé",
        _ => $" : {Before} → {After}",
    };
}

/// <summary>Compare deux presets d'après leur description JSON : aucun réglage n'a besoin d'être connu ici.</summary>
public static class PresetComparison
{
    internal const string Hidden = "•••";

    /// <summary>Différences du second preset par rapport au premier, dans l'ordre du fichier.</summary>
    /// <param name="before">Premier preset.</param>
    /// <param name="after">Second preset.</param>
    /// <param name="includeHeader">Compare aussi le nom, la description, l'auteur et le système.</param>
    public static IReadOnlyList<PresetDifference> Compare(Preset before, Preset after, bool includeHeader = true)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        return Compare(PresetTree.ToJson(before), PresetTree.ToJson(after), includeHeader);
    }

    internal static List<PresetDifference> Compare(JsonObject before, JsonObject after, bool includeHeader)
    {
        var differences = new List<PresetDifference>();
        foreach (var property in PresetTree.Properties(PresetContract.PresetTypeInfo))
        {
            if (property.Name is not ("schemaVersion" or "createdAt" or "modifiedAt") && (includeHeader || !PresetParts.IsHeader(property.Name)))
            {
                Property(property, before[property.Name], after[property.Name], property.Name, null, differences);
            }
        }

        return differences;
    }

    private static void Property(JsonPropertyInfo property, JsonNode? before, JsonNode? after, string path, string? item, List<PresetDifference> differences)
    {
        if (PresetTree.Same(before, after))
        {
            return;
        }

        var info = PresetContract.TypeInfo(property.PropertyType);
        if (info.Kind == JsonTypeInfoKind.Object && property.PropertyType != typeof(SecretValue) && before is JsonObject left && after is JsonObject right)
        {
            foreach (var child in PresetTree.Properties(info))
            {
                Property(child, left[child.Name], right[child.Name], path + "." + child.Name, item, differences);
            }

            return;
        }

        if (info.Kind == JsonTypeInfoKind.Enumerable && info.ElementType is { } element)
        {
            Lists(property, element, before as JsonArray ?? [], after as JsonArray ?? [], path, item, differences);
            return;
        }

        Add(differences, before is null ? PresetDifferenceKind.Added : after is null ? PresetDifferenceKind.Removed : PresetDifferenceKind.Changed, path, item, Show(property, before), Show(property, after));
    }

    private static void Lists(JsonPropertyInfo property, Type elementType, JsonArray before, JsonArray after, string path, string? parent, List<PresetDifference> differences)
    {
        var info = PresetContract.TypeInfo(elementType);
        var count = differences.Count;
        var pairs = PresetLists.Match(elementType, before, after, PresetLists.ComparerOf(path));
        foreach (var pair in pairs)
        {
            var label = parent is null ? pair.Label : parent + " > " + pair.Label;
            if (pair.Left < 0)
            {
                Add(differences, PresetDifferenceKind.Added, PresetPath.Index(path, pair.Right), label, null, Show(property, after[pair.Right]));
            }
            else if (pair.Right < 0)
            {
                Add(differences, PresetDifferenceKind.Removed, PresetPath.Index(path, pair.Left), label, Show(property, before[pair.Left]), null);
            }
            else if (info.Kind == JsonTypeInfoKind.Object && before[pair.Left] is JsonObject left && PresetLists.Align(elementType, left, after[pair.Right]) is JsonObject right)
            {
                var secrets = SecretsOf(elementType, left).Union(SecretsOf(elementType, right)).ToList();
                foreach (var child in PresetTree.Properties(info))
                {
                    var childPath = PresetPath.Index(path, pair.Right) + "." + child.Name;
                    if (!secrets.Contains(child.Name))
                    {
                        Property(child, left[child.Name], right[child.Name], childPath, label, differences);
                    }
                    else if (!PresetTree.Same(left[child.Name], right[child.Name]))
                    {
                        Add(differences, PresetDifferenceKind.Changed, childPath, label, left[child.Name] is null ? null : Hidden, right[child.Name] is null ? null : Hidden);
                    }
                }
            }
            else if (!PresetTree.Same(before[pair.Left], after[pair.Right]))
            {
                // Même nom, autre casse.
                Add(differences, PresetDifferenceKind.Changed, PresetPath.Index(path, pair.Right), null, Show(property, before[pair.Left]), Show(property, after[pair.Right]));
            }
        }

        var common = pairs.Where(p => p is { Left: >= 0, Right: >= 0 }).Select(p => p.Right).ToList();
        if (!common.SequenceEqual(common.Order()) || (differences.Count == count && pairs.Any(p => p.Left != p.Right || !PresetTree.Same(before[p.Left], PresetLists.Align(elementType, before[p.Left], after[p.Right])))))
        {
            Add(differences, PresetDifferenceKind.Reordered, path, parent, null, null);
        }
    }

    private static void Add(List<PresetDifference> differences, PresetDifferenceKind kind, string path, string? item, string? before, string? after) =>
        differences.Add(new PresetDifference(PresetParts.Of(path), kind, path, item, before, after));

    /// <summary>Valeur montrée : texte tel quel, oui ou non, secrets et clés de produit masqués.</summary>
    /// <param name="property">Réglage, ou liste dont <paramref name="value"/> est un élément.</param>
    /// <param name="value">Valeur.</param>
    /// <param name="against">Valeur à laquelle on la compare : ce qui les sépare est montré, même à sa valeur de départ.</param>
    internal static string? Show(JsonPropertyInfo property, JsonNode? value, JsonNode? against = null) => value switch
    {
        null => null,
        JsonObject secret when property.PropertyType == typeof(SecretValue) => ShowSecret(secret),
        JsonValue text when text.TryGetValue(out string? s) => IsSecretName(property.Name) || HasSecret(s) ? Hidden : s,
        JsonValue flag when flag.TryGetValue(out bool b) => b ? "oui" : "non",
        JsonArray array => string.Join(", ", array.Select(e => Show(property, e))),
        JsonObject item => ShowObject(property, item, against as JsonObject),
        _ => value.ToJsonString(),
    };

    private static string ShowObject(JsonPropertyInfo property, JsonObject item, JsonObject? against)
    {
        var info = PresetContract.TypeInfo(property.PropertyType);
        var type = info.Kind == JsonTypeInfoKind.Enumerable ? info.ElementType! : property.PropertyType;
        var defaults = PresetTree.DefaultsOf(type);
        var secrets = SecretsOf(type, item);
        return string.Join(" ; ", PresetTree.Properties(PresetContract.TypeInfo(type))
            .Where(p => item[p.Name] is { } value
                && (!PresetTree.Same(value, defaults[p.Name]) || (against is not null && !PresetTree.Same(value, against[p.Name])) || (type == typeof(ServiceChange) && p.Name == "startMode")))
            .Select(p => $"{p.Name} = {(secrets.Contains(p.Name) ? Hidden : Show(p, item[p.Name]))}"));
    }

    /// <summary>Propriétés d'un élément de liste qu'il dit secrètes, ou que son nom annonce.</summary>
    private static string[] SecretsOf(Type type, JsonObject item) =>
        type == typeof(RegistryOperation) && ((bool?)item["sensitive"] == true || SecretMasker.IsSensitiveName((string?)item["name"])) ? ["data"]
        : type == typeof(EnvironmentVariableAddition) && SecretMasker.IsSensitiveName((string?)item["name"]) ? ["value"]
        : type == typeof(ScriptItem) && (bool?)item["containsSecret"] == true ? ["content", "arguments"]
        : [];

    private static string ShowSecret(JsonObject secret) => (string?)secret["storage"] switch
    {
        "environment" => $"variable {secret["data"]}",
        "prompt" => "demandé à la construction",
        "protected" => Hidden + " (chiffré)",
        _ => secret["data"] is null ? "vide" : Hidden,
    };

    private static bool IsSecretName(string name) => name.EndsWith("productKey", StringComparison.OrdinalIgnoreCase);

    private static bool HasSecret(string text) => text.Contains('<') && AnswerFileSecretScan.Find(text) != AnswerFileSecrets.None;
}
