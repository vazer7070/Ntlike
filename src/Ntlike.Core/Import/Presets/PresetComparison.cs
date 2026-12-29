using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Desktop;
using Ntlike.Core.Linux.Settings;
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
/// <param name="Before">Valeur du premier preset, telle que le fichier l'écrit ; un secret est masqué ; null = absent.</param>
/// <param name="After">Valeur du second preset.</param>
public sealed record PresetDifference(PresetPart Part, PresetDifferenceKind Kind, string Path, string? Item, string? Before, string? After)
{
    /// <summary>Nom du réglage, comme sur sa page : « Fuseau horaire », « Compte Atelier : mot de passe ».</summary>
    public string Name { get; init; } = PresetNames.Of(Path);

    /// <summary><see cref="Before"/> comme la page l'écrit.</summary>
    public string? BeforeText { get; init; } = Before;

    /// <summary><see cref="After"/> comme la page l'écrit.</summary>
    public string? AfterText { get; init; } = After;

    /// <summary>Élément de liste à l'intérieur duquel se trouve le réglage : « Compte Atelier » ; null s'il n'est pas dans un élément.</summary>
    internal string? Owner { get; init; }

    public override string ToString() => Kind switch
    {
        // Une valeur absente peut avoir un sens, que son texte dit.
        PresetDifferenceKind.Added when BeforeText is null => $"+ {Name}{Text(AfterText)}",
        PresetDifferenceKind.Removed when AfterText is null => $"- {Name}{Text(BeforeText)}",
        PresetDifferenceKind.Reordered => $"{Name} : ordre changé",
        _ => $"{Name} : {PresetNamesText.OrEmpty(BeforeText)} → {PresetNamesText.OrEmpty(AfterText)}",
    };

    private static string Text(string? value) => string.IsNullOrEmpty(value) ? string.Empty : " : " + value;
}

/// <summary>Compare deux presets d'après leur description JSON : aucun réglage n'a besoin d'être connu ici.</summary>
public static partial class PresetComparison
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

    /// <summary>Annule des différences : le second preset, avec les valeurs du premier pour ces réglages et ces éléments de liste.</summary>
    /// <param name="before">Preset dont viennent les valeurs.</param>
    /// <param name="after">Preset à corriger ; il n'est pas modifié.</param>
    /// <param name="differences">Différences de <see cref="Compare(Preset, Preset, bool)"/> entre ces deux presets ; une autre est ignorée.</param>
    public static Preset Revert(Preset before, Preset after, IReadOnlyCollection<PresetDifference> differences)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(differences);
        var document = PresetTree.ToJson(after);
        var wanted = differences.ToHashSet();

        var found = Find(PresetTree.ToJson(before), document, includeHeader: true);
        foreach (var revert in found.Zip(found.Reverts).Where(d => wanted.Contains(d.First)).Select(d => d.Second))
        {
            revert();
        }

        return PresetTree.FromJson(document);
    }

    internal static IReadOnlyList<PresetDifference> Compare(JsonObject before, JsonObject after, bool includeHeader) => Find(before, after, includeHeader);

    private static Differences Find(JsonObject before, JsonObject after, bool includeHeader)
    {
        var differences = new Differences(before, after);
        foreach (var property in PresetTree.Properties(PresetContract.PresetTypeInfo))
        {
            if (property.Name is not ("schemaVersion" or "createdAt" or "modifiedAt") && (includeHeader || !PresetParts.IsHeader(property.Name)))
            {
                Property(property, before[property.Name], after[property.Name], after, property.Name, null, hidden: false, differences);
            }
        }

        return differences;
    }

    /// <param name="owner">Objet du second preset qui porte la propriété.</param>
    private static void Property(JsonPropertyInfo property, JsonNode? before, JsonNode? after, JsonObject owner, string path, string? item, bool hidden, Differences differences)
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
                Property(child, left[child.Name], right[child.Name], right, path + "." + child.Name, item, hidden: false, differences);
            }

            return;
        }

        if (info.Kind == JsonTypeInfoKind.Enumerable && info.ElementType is { } element)
        {
            Lists(property, element, before as JsonArray, after as JsonArray, owner, path, item, differences);
            return;
        }

        Add(differences, before is null ? PresetDifferenceKind.Added : after is null ? PresetDifferenceKind.Removed : PresetDifferenceKind.Changed, path, item, property, before, after, () => Set(owner, property.Name, before), hidden);
    }

    private static void Set(JsonObject owner, string name, JsonNode? value)
    {
        if (value is null)
        {
            owner.Remove(name);
        }
        else
        {
            owner[name] = value.DeepClone();
        }
    }

    private static void Lists(JsonPropertyInfo property, Type elementType, JsonArray? beforeList, JsonArray? afterList, JsonObject owner, string path, string? parent, Differences differences)
    {
        var (before, after) = (beforeList ?? [], afterList ?? []);
        var info = PresetContract.TypeInfo(elementType);
        var count = differences.Count;
        var pairs = PresetLists.Match(elementType, before, after, PresetLists.ComparerOf(path));
        var revert = new ListRevert(property.Name, owner, beforeList, after, pairs);
        foreach (var pair in pairs)
        {
            var label = parent is null ? pair.Label : parent + " > " + pair.Label;
            if (pair.Left < 0)
            {
                Add(differences, PresetDifferenceKind.Added, PresetPath.Index(path, pair.Right), label, property, null, after[pair.Right], () => revert.Remove(pair));
            }
            else if (pair.Right < 0)
            {
                Add(differences, PresetDifferenceKind.Removed, PresetPath.Index(path, pair.Left), label, property, before[pair.Left], null, () => revert.Restore(pair));
            }
            else if (info.Kind == JsonTypeInfoKind.Object && before[pair.Left] is JsonObject left && after[pair.Right] is JsonObject right)
            {
                var aligned = (JsonObject)PresetLists.Align(elementType, left, right)!;
                var secrets = SecretsOf(elementType, left, right);
                foreach (var child in PresetTree.Properties(info).Where(c => !PresetTree.Same(left[c.Name], aligned[c.Name])))
                {
                    Property(child, left[child.Name], right[child.Name], right, PresetPath.Index(path, pair.Right) + "." + child.Name, label, secrets.Contains(child.Name), differences);
                }
            }
            else if (!PresetTree.Same(before[pair.Left], after[pair.Right]))
            {
                // Même nom, autre casse.
                Add(differences, PresetDifferenceKind.Changed, PresetPath.Index(path, pair.Right), null, property, before[pair.Left], after[pair.Right], () => revert.Replace(pair));
            }
        }

        var common = pairs.Where(p => p is { Left: >= 0, Right: >= 0 }).Select(p => p.Right).ToList();
        if (!common.SequenceEqual(common.Order()) || (differences.Count == count && pairs.Any(p => p.Left != p.Right || !PresetTree.Same(before[p.Left], PresetLists.Align(elementType, before[p.Left], after[p.Right])))))
        {
            Add(differences, PresetDifferenceKind.Reordered, path, parent, property, null, null, revert.Sort);
        }
    }

    private static void Add(Differences differences, PresetDifferenceKind kind, string path, string? item, JsonPropertyInfo property, JsonNode? before, JsonNode? after, Action revert, bool hidden = false)
    {
        var (beforeText, afterText) = PresetNamesText.Pair(path, property, before, after, hidden, differences.Before, differences.After);

        // Le chemin d'un réglage suit le second preset ; de l'élément retiré lui-même, seul le nom de sa liste compte.
        var names = PresetNamesText.Names(differences.After, path);
        differences.Add(new PresetDifference(PresetParts.Of(path), kind, path, item, Raw(before, after), Raw(after, before))
        {
            Name = PresetNamesText.Join(names),
            Owner = names.Count > 1 ? names[0] : null,
            BeforeText = beforeText,
            AfterText = afterText,
        });
        differences.Reverts.Add(revert);

        string? Raw(JsonNode? value, JsonNode? against) => value is not null && hidden ? Hidden : Show(property, value, against);
    }

    /// <summary>Différences trouvées, et les deux presets où lire le nom des éléments.</summary>
    private sealed class Differences(JsonObject before, JsonObject after) : List<PresetDifference>
    {
        public JsonObject Before => before;

        public JsonObject After => after;

        /// <summary>Ce qui annule chaque différence dans le second preset.</summary>
        public List<Action> Reverts { get; } = [];
    }

    /// <summary>
    /// Remet des éléments d'une liste comme dans le premier preset. Chacun est suivi lui-même : annuler une différence change le rang des
    /// autres.
    /// </summary>
    private sealed class ListRevert(string name, JsonObject owner, JsonArray? before, JsonArray after, List<PresetLists.Pair> pairs)
    {
        private readonly List<Item> _items = after.Select((node, i) => new Item(node, pairs.Find(p => p.Right == i)?.Left ?? -1, i)).ToList();

        public void Remove(PresetLists.Pair pair) => Write(_items.RemoveAll(i => i.Right == pair.Right));

        /// <summary>Après l'élément qui le précédait, s'il y est encore.</summary>
        public void Restore(PresetLists.Pair pair)
        {
            _items.Insert(_items.FindLastIndex(i => i.Left >= 0 && i.Left < pair.Left) + 1, new Item(before![pair.Left]?.DeepClone(), pair.Left, -1));
            Write(1);
        }

        public void Replace(PresetLists.Pair pair)
        {
            var index = _items.FindIndex(i => i.Right == pair.Right);
            _items[index] = _items[index] with { Node = before![pair.Left]?.DeepClone() };
            Write(1);
        }

        /// <summary>Remet dans l'ordre les éléments communs ; les autres gardent leur place.</summary>
        public void Sort()
        {
            var ordered = new Queue<Item>(_items.Where(i => i.Left >= 0).OrderBy(i => i.Left).ToList());
            for (var i = 0; i < _items.Count; i++)
            {
                _items[i] = _items[i].Left >= 0 ? ordered.Dequeue() : _items[i];
            }

            Write(_items.Count);
        }

        private void Write(int changes)
        {
            if (changes == 0)
            {
                return;
            }

            after.Clear();
            _items.ForEach(i => after.Add(i.Node));
            if (before is null && after.Count == 0)
            {
                owner.Remove(name);
            }
            else if (!ReferenceEquals(owner[name], after))
            {
                owner[name] = after;
            }
        }

        /// <param name="Left">Rang dans le premier preset ; -1 : il n'y est pas.</param>
        /// <param name="Right">Rang de départ dans le second.</param>
        private sealed record Item(JsonNode? Node, int Left, int Right);
    }

    /// <summary>Valeur telle que le fichier l'écrit : texte tel quel, oui ou non, secrets et clés de produit masqués.</summary>
    /// <param name="property">Réglage, ou liste dont <paramref name="value"/> est un élément.</param>
    /// <param name="value">Valeur.</param>
    /// <param name="against">Valeur à laquelle on la compare : ce qui les sépare est montré, même à sa valeur de départ.</param>
    internal static string? Show(JsonPropertyInfo property, JsonNode? value, JsonNode? against = null) => value switch
    {
        null => null,
        JsonObject secret when property.PropertyType == typeof(SecretValue) => ShowSecret(secret),
        JsonValue text when text.TryGetValue(out string? s) => IsHidden(property, s) ? Hidden : Masked(s),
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
        var secrets = SecretsOf(type, item, against);
        return string.Join(" ; ", PresetTree.Properties(PresetContract.TypeInfo(type))
            .Where(p => item[p.Name] is { } value
                && (!PresetTree.Same(value, defaults[p.Name]) || (against is not null && !PresetTree.Same(value, against[p.Name])) || IsAlwaysShown(type, p.Name)))
            .Select(p => $"{p.Name} = {(secrets.Contains(p.Name) ? Hidden : Show(p, item[p.Name]))}"));
    }

    /// <summary>Réglage écrit même à sa valeur de départ : elle ne se devine pas.</summary>
    internal static bool IsAlwaysShown(Type type, string property) => (type == typeof(ServiceChange) && property == "startMode") || HasMeaningWhenAbsent(type, property);

    /// <summary>L'absence de valeur est un choix : dans un fichier de configuration, elle retire la clé.</summary>
    internal static bool HasMeaningWhenAbsent(Type type, string property) => type == typeof(LinuxConfigValue) && property == "value";

    /// <summary>Propriétés d'un élément de liste qu'il dit secrètes, ou que son nom annonce.</summary>
    internal static string[] SecretsOf(Type type, JsonObject item) =>
        type == typeof(RegistryOperation) && ((bool?)item["sensitive"] == true || (SecretMasker.IsSensitiveName((string?)item["name"]) && !IsNumber((string?)item["type"]))) ? ["data"]
        : (type == typeof(EnvironmentVariableAddition) || type == typeof(LinuxVariable)) && SecretMasker.IsSensitiveValue((string?)item["name"], (string?)item["value"]) ? ["value"]
        : (type == typeof(LinuxConfigValue) || type == typeof(LinuxDconfValue)) && SecretMasker.IsSensitiveValue((string?)item["key"], (string?)item["value"]) ? ["value"]
        : type == typeof(ScriptItem) && (bool?)item["containsSecret"] == true ? ["content", "arguments"]
        : [];

    /// <summary>Propriétés secrètes d'un élément ou de son vis-à-vis : un seul des deux peut le dire.</summary>
    internal static IReadOnlyList<string> SecretsOf(Type type, JsonObject item, JsonObject? other) => other is null ? SecretsOf(type, item) : SecretsOf(type, item).Union(SecretsOf(type, other)).ToList();

    /// <summary>« DisablePasswordReveal = 1 » n'est pas un mot de passe.</summary>
    private static bool IsNumber(string? registryType) => Enum.TryParse<RegistryValueType>(registryType, ignoreCase: true, out var type) && type is RegistryValueType.DWord or RegistryValueType.QWord;

    private static string ShowSecret(JsonObject secret) => (string?)secret["storage"] switch
    {
        "environment" => $"variable {secret["data"]}",
        "prompt" => "demandé à la construction",
        "protected" => Hidden + " (chiffré)",
        _ => secret["data"] is null ? "vide" : Hidden,
    };

    /// <summary>Clé de produit, ou texte qui porte un mot de passe.</summary>
    internal static bool IsHidden(JsonPropertyInfo property, string text) => IsSecretName(property.Name) || HasSecret(text);

    /// <summary>Texte sans les mots de passe qui s'y reconnaissent : <c>/password:…</c>, <c>--token …</c>, <c>net user nom …</c>, <c>http://compte:…@serveur</c>.</summary>
    internal static string Masked(string text)
    {
        text = text.Contains('@') ? AddressUser().Replace(text, Hidden) : text;
        text = SecretMasker.IsSensitiveName(text) || text.Contains("SecureString", StringComparison.OrdinalIgnoreCase) ? SecretMasker.Default.Apply(text) : text;
        return text.AsSpan().ContainsAny(" :=<") ? AnonymousNames.WithoutCommandSecrets(text) : text;
    }

    /// <summary>Compte d'une adresse web ; sans <c>http://</c>, seulement avec son mot de passe.</summary>
    [GeneratedRegex(@"(?:(?<=://)(?:[^/?#\s""'<>]+|[^/?#\s""'<>:]+:[^\s""'<>]+)|^[^/\\?#\s""'<>:@]+:[^/\\\s""'<>]+)(?=@)", RegexOptions.CultureInvariant)]
    private static partial Regex AddressUser();

    internal static bool IsSecretName(string name) => name.EndsWith("productKey", StringComparison.OrdinalIgnoreCase);

    private static bool HasSecret(string text) => text.Contains('<') && AnswerFileSecretScan.Find(text) != AnswerFileSecrets.None;
}
