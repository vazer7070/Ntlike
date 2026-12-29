using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Import;

/// <summary>Modification d'un preset refusée ; le preset reste tel quel.</summary>
/// <param name="path">Réglage en cause, ou null.</param>
public sealed class PresetPatchException(string message, string? path = null) : Exception(message)
{
    public string? Path { get; } = path;
}

/// <summary>Preset modifié.</summary>
/// <param name="Preset">Nouveau preset ; l'original n'est pas modifié.</param>
/// <param name="Changes">Ce qui a changé.</param>
/// <param name="SecretsAtRisk">Réglages changés qui enverraient ailleurs un secret du preset (adresse du serveur, programme qui le reçoit) : la personne décide.</param>
public sealed record PresetPatchResult(Preset Preset, IReadOnlyList<PresetDifference> Changes, IReadOnlyList<string> SecretsAtRisk);

/// <summary>
/// Applique à un preset les opérations d'un assistant (JSON Patch, RFC 6902), qui ne connaît que sa <see cref="PresetView"/> : aucune
/// opération ne copie, ne compare ni ne découvre une valeur masquée, et aucune n'écrit un mot de passe en clair.
/// </summary>
/// <remarks>Un chemin s'écrit <c>/unattend/localAccounts/0/name</c> ou, comme partout ailleurs, <c>unattend.localAccounts[0].name</c>.</remarks>
public static class PresetPatch
{
    /// <exception cref="PresetPatchException">Opération impossible ou refusée.</exception>
    public static PresetPatchResult Apply(Preset preset, JsonArray operations, PresetView view)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(view);
        var document = PresetTree.ToJson(preset);
        foreach (var (i, node) in operations.Index())
        {
            if (node is not JsonObject operation)
            {
                throw new PresetPatchException($"Opération {i + 1} : un objet est attendu.");
            }

            Apply(document, operation, view, i + 1);
        }

        var changed = Load(document);
        Check(preset, changed, view);
        var changes = PresetComparison.Compare(preset, changed);
        return new PresetPatchResult(changed, changes, AtRisk(changed, changes));
    }

    private static void Apply(JsonObject root, JsonObject operation, PresetView view, int number)
    {
        var name = Text(operation, "op", number);
        var path = Segments(Text(operation, "path", number));
        switch (name)
        {
            case "add":
                Add(root, path, Value(operation, number));
                break;
            case "replace":
                Replace(root, path, Value(operation, number));
                break;
            case "remove":
                Take(root, path);
                break;
            case "move" or "copy":
                var from = Segments(Text(operation, "from", number));

                // Changer l'ordre d'une liste ne montre rien.
                if (view.Hides(Join(from)) && !(name == "move" && from.Length == path.Length && from[..^1].SequenceEqual(path[..^1]) && IsIndex(from[^1])))
                {
                    throw new PresetPatchException("Une valeur masquée ne se copie pas et ne se déplace pas.", Join(from));
                }

                Add(root, path, name == "move" ? Take(root, from) : Find(root, from)?.DeepClone() ?? throw Missing(from));
                break;
            case "test":
                if (view.Hides(Join(path)))
                {
                    throw new PresetPatchException("Une valeur masquée ne se compare pas.", Join(path));
                }

                if (!PresetTree.Same(Find(root, path), operation["value"]))
                {
                    throw new PresetPatchException("La valeur n'est plus celle attendue.", Join(path));
                }

                break;
            default:
                throw new PresetPatchException($"Opération {number} : « {name} » n'existe pas (add, remove, replace, move, copy, test).");
        }
    }

    private static string Text(JsonObject operation, string name, int number) => operation[name] is JsonValue value && value.TryGetValue(out string? text)
        ? text
        : throw new PresetPatchException($"Opération {number} : « {name} » est absent.");

    private static JsonNode? Value(JsonObject operation, int number)
    {
        if (!operation.ContainsKey("value"))
        {
            throw new PresetPatchException($"Opération {number} : « value » est absent.");
        }

        var value = operation["value"]?.DeepClone();
        if (Texts(value).Any(t => t.Contains(PresetView.HiddenSecret, StringComparison.Ordinal) || t.Contains(PresetView.HiddenName, StringComparison.Ordinal) || t == PresetComparison.Hidden))
        {
            throw new PresetPatchException($"Opération {number} : elle remplacerait une valeur par son masque ; ne changez que les réglages voulus.");
        }

        return value;
    }

    private static IEnumerable<string> Texts(JsonNode? node) => node switch
    {
        JsonObject item => item.SelectMany(p => Texts(p.Value)),
        JsonArray array => array.SelectMany(Texts),
        JsonValue value when value.TryGetValue(out string? text) => [text],
        _ => [],
    };

    /// <summary>Chemin des presets (<c>unattend.localAccounts[0]</c>) d'un pointeur JSON (<c>/unattend/localAccounts/0</c>).</summary>
    public static string ToPath(string pointerOrPath)
    {
        ArgumentNullException.ThrowIfNull(pointerOrPath);
        return Join(Segments(pointerOrPath));
    }

    /// <summary>« /unattend/localAccounts/0 » ou « unattend.localAccounts[0] ».</summary>
    internal static string[] Segments(string path) => path.Length == 0 ? []
        : path[0] == '/' ? path[1..].Split('/').Select(s => s.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)).ToArray()
        : path.Replace("]", string.Empty, StringComparison.Ordinal).Split(['.', '['], StringSplitOptions.RemoveEmptyEntries);

    internal static string Join(IEnumerable<string> segments) => segments.Aggregate(string.Empty, (path, segment) => IsIndex(segment) ? $"{path}[{segment}]" : path.Length == 0 ? segment : path + "." + segment);

    private static bool IsIndex(string segment) => segment == "-" || (segment.Length > 0 && segment.All(char.IsAsciiDigit));

    private static JsonNode? Find(JsonNode? root, IEnumerable<string> path) => path.Aggregate(root, (node, segment) => node switch
    {
        JsonObject item => item[Name(item, segment)],
        JsonArray array when int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < array.Count => array[index],
        _ => null,
    });

    /// <summary>Nom tel que l'objet l'écrit : la casse ne crée pas une seconde propriété.</summary>
    private static string Name(JsonObject item, string segment) => item.FirstOrDefault(p => string.Equals(p.Key, segment, StringComparison.OrdinalIgnoreCase)).Key ?? segment;

    /// <summary>Objet ou liste qui contient ce chemin ; une partie que le preset n'a pas encore est créée.</summary>
    private static JsonNode Parent(JsonObject root, string[] path)
    {
        if (path.Length == 0)
        {
            throw new PresetPatchException("Le preset entier ne se remplace pas ; donnez le chemin d'un réglage.");
        }

        JsonNode node = root;
        for (var i = 0; i < path.Length - 1; i++)
        {
            if (Find(node, [path[i]]) is { } child)
            {
                node = child;
            }
            else if (node is JsonObject item)
            {
                JsonNode created = IsIndex(path[i + 1]) ? new JsonArray() : new JsonObject();
                item[Name(item, path[i])] = created;
                node = created;
            }
            else
            {
                throw Missing(path[..(i + 1)]);
            }
        }

        return node is JsonObject or JsonArray ? node : throw Missing(path);
    }

    private static void Add(JsonObject root, string[] path, JsonNode? value)
    {
        switch (Parent(root, path))
        {
            case JsonArray array when path[^1] == "-":
                array.Add(value);
                break;
            case JsonArray array:
                array.Insert(Index(path, array.Count), value);
                break;
            case JsonObject item:
                item[Name(item, path[^1])] = value;
                break;
        }
    }

    private static void Replace(JsonObject root, string[] path, JsonNode? value)
    {
        switch (Parent(root, path))
        {
            case JsonArray array:
                array[Index(path, array.Count - 1)] = value;
                break;
            case JsonObject item:
                // Un réglage vide est absent du fichier : le remplacer l'écrit.
                item[Name(item, path[^1])] = value;
                break;
        }
    }

    private static JsonNode? Take(JsonObject root, string[] path)
    {
        switch (Parent(root, path))
        {
            case JsonArray array:
                var index = Index(path, array.Count - 1);
                var taken = array[index];
                array.RemoveAt(index);
                return taken;
            case JsonObject item when item.ContainsKey(Name(item, path[^1])):
                var name = Name(item, path[^1]);
                var value = item[name];
                item.Remove(name);
                return value;
            default:
                throw Missing(path);
        }
    }

    private static int Index(string[] path, int last) => int.TryParse(path[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index <= last ? index : throw Missing(path);

    private static PresetPatchException Missing(string[] path) => new($"Rien à {Join(path)}.", Join(path));

    private static Preset Load(JsonObject document)
    {
        try
        {
            var loaded = PresetSerializer.Load(document.ToJsonString(PresetSerializer.WriteOptions));
            return loaded.Issues.FirstOrDefault(i => i.Code is PresetIssueCodes.UnknownProperty or PresetIssueCodes.InvalidSchemaVersion or PresetIssueCodes.DuplicateProperty) is { } issue
                ? throw new PresetPatchException($"Ce réglage n'existe pas : {issue.Path}.", issue.Path)
                : loaded.Preset;
        }
        catch (PresetFormatException ex)
        {
            // Le message du lecteur cite la valeur refusée, qui vient de l'assistant, et une ligne qu'il n'a pas.
            throw new PresetPatchException($"Valeur refusée à {ex.PropertyPath ?? "la racine"} : voir le schéma de ce réglage.", ex.PropertyPath);
        }
    }

    private static void Check(Preset before, Preset after, PresetView view)
    {
        var kept = PresetSecrets.Find(before).Where(s => IsWritten(s.Secret)).Select(s => (PresetNames.Template(s.Path), s.Secret.Data)).ToHashSet();
        foreach (var secret in PresetSecrets.Find(after).Where(s => IsWritten(s.Secret)))
        {
            if (!kept.Contains((PresetNames.Template(secret.Path), secret.Secret.Data)))
            {
                throw new PresetPatchException("Un assistant n'écrit pas de mot de passe : demandez-le à la construction ({\"storage\":\"prompt\"}) ou à une variable d'environnement.", secret.Path);
            }
        }

        // Quelle que soit l'opération, ce qui était masqué le reste : marque retirée, texte déplacé, script rendu lisible.
        var shown = PresetView.Of(after, showNames: true, view.Environment).Read()!;
        if (Texts(shown).Any(t => view.Secrets.Any(s => s.Length > 3 && t.Contains(s, StringComparison.Ordinal))))
        {
            throw new PresetPatchException("Cette modification rendrait lisible une valeur masquée.");
        }

        static bool IsWritten(SecretValue secret) => secret.Storage is SecretStorage.Plain or SecretStorage.Protected && !secret.IsEmpty;
    }

    private static List<string> AtRisk(Preset preset, IReadOnlyList<PresetDifference> changes)
    {
        var document = PresetTree.ToJson(preset);
        var marked = new List<AnonymizedSetting>();
        PresetAnonymizer.WithoutMarkedSecrets(preset, document, marked);
        var secrets = PresetSecrets.Find(preset).Where(s => s.Secret is { IsEmpty: false, Storage: not SecretStorage.Prompt }).Select(s => s.Path).Concat(marked.Select(m => m.Path)).ToList();
        return changes
            .Where(c => c.Kind is not (PresetDifferenceKind.Removed or PresetDifferenceKind.Reordered) && secrets.Exists(s =>
                PresetParts.IsWithin(s, c.Path)
                || (ItemOf(c.Path) is { } item && PresetParts.IsWithin(s, item))
                || (PresetParts.Of(s) == c.Part && ItemOf(s) is null && LeadsSomewhere(c.Path))))
            .Select(c => c.Path)
            .ToList();
    }

    /// <summary>Texte qui désigne un serveur, un dossier ou un programme ; un texte de nature inconnue aussi.</summary>
    private static bool LeadsSomewhere(string path) => PrivacyMap.Of(path) is PrivacyKind.Address or PrivacyKind.Location or PrivacyKind.Domain or PrivacyKind.Path or PrivacyKind.Unknown
        && PresetContract.ResolveType(path) is { } type && (type == typeof(string) || PresetContract.TypeInfo(type).ElementType == typeof(string) || PresetTree.IsObjectList(type));

    /// <summary>Élément de liste qui contient ce réglage, ou null.</summary>
    private static string? ItemOf(string path) => path.LastIndexOf(']') is >= 0 and var end ? path[..(end + 1)] : null;
}
