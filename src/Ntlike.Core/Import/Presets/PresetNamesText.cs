using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Files;
using Ntlike.Core.Languages;
using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Linux.Settings;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;

namespace Ntlike.Core.Import;

/// <summary>Écrit un réglage comme la page le montre : son nom, puis sa valeur.</summary>
internal static class PresetNamesText
{
    private const int LongestKey = 60, LongestValue = 300, LongestList = 3;

    /// <summary>Ce qui reste d'un texte avant l'endroit où il diffère d'un autre.</summary>
    private const int Context = 40;

    /// <summary>Valeur de fichier de configuration absente : la clé est retirée.</summary>
    private const string KeyRemoved = "retirée";

    /// <summary>Listes d'identifiants dont la page montre le titre.</summary>
    private static readonly Dictionary<string, Func<string, string?>> Titles = new(StringComparer.Ordinal)
    {
        ["registry.tweaks"] = id => TweakCatalog.Default.Find(id)?.Name,
        ["components.removeBundles"] = id => BundleCatalog.Default.Find(id)?.Name,
        ["components.protect"] = id => ProtectionCatalog.Default.Find(id)?.Name,
        ["languages.add"] = Language,
        ["languages.remove"] = Language,
        ["languages.default"] = Language,
        ["languages.fallback"] = Language,
        ["linux.settings.apply"] = LinuxSetting,
        ["linux.packages.removeGroups"] = id => LinuxPackageCatalog.Default.RemovalGroup(id)?.Name,
        ["linux.packages.installGroups"] = id => LinuxPackageCatalog.Default.InstallGroup(id) is ({ } group, var full) ? group.Name + (full ? " (version complète)" : string.Empty) : null,
        ["linux.settings.values[].separator"] = text => text == "\t" ? "clé, tabulation, valeur" : $"clé{text}valeur",
        ["postSetup.software[].catalogId"] = id => SoftwareCatalog.Find(id)?.Name,
        ["linux.software.items[].catalogId"] = id => LinuxSoftwareCatalog.Find(id)?.Name,
    };

    /// <summary>
    /// Nom d'un réglage dans un preset donné : <c>unattend.localAccounts[0].password</c> donne « Compte Atelier : mot de passe »,
    /// <c>linux.install.commandsAfter[1]</c> « Commande 2 à la fin ».
    /// </summary>
    public static string Name(JsonObject root, string path) => Join(Names(root, path));

    public static string Join(IReadOnlyList<string> names) => string.Join(" : ", names.Select((n, i) => i == 0 ? n : PresetNames.Lower(n)));

    /// <summary>Éléments de liste qui contiennent le réglage, du plus grand au plus petit, puis le réglage.</summary>
    public static IReadOnlyList<string> Names(JsonObject root, string path)
    {
        var type = typeof(Preset);
        JsonNode? node = root;
        var (walked, names) = (string.Empty, new List<string>());
        foreach (var (name, index) in PresetContract.Segments(path))
        {
            var info = PresetContract.TypeInfo(type);
            if (name is not null)
            {
                if (info.Kind != JsonTypeInfoKind.Object || PresetContract.FindProperty(info, name) is not { } property)
                {
                    return [path];
                }

                (walked, type, node) = (PresetPath.Property(walked, property.Name), property.PropertyType, (node as JsonObject)?[property.Name]);
                continue;
            }

            if (info.ElementType is not { } element || PresetNames.Find(walked) is not { } list)
            {
                return [path];
            }

            node = node is JsonArray array && index < array.Count ? array[index] : null;
            walked = PresetPath.Index(walked, index);
            if (walked.Length < path.Length)
            {
                var key = list.IsNumbered || node is not JsonObject item ? string.Empty : ShortText.Cut(string.Join(", ", Key(element, item, PresetNames.Template(walked), PresetComparison.SecretsOf(element, item))), LongestKey);
                names.Add(key.Length == 0 ? list.ElementName(index) : $"{list.ElementName(index)} {key}");
            }

            type = element;
        }

        names.Add(PresetNames.Of(path));
        return names;
    }

    /// <summary>Valeur seule ; null si le réglage n'en a pas.</summary>
    /// <param name="path">Chemin du réglage, ou de l'élément de liste.</param>
    /// <param name="property">Propriété qui le porte : la liste, pour un élément.</param>
    /// <param name="value">Valeur.</param>
    /// <param name="hidden">Un réglage voisin la déclare secrète.</param>
    public static string? Value(string path, JsonPropertyInfo property, JsonNode? value, bool hidden = false) =>
        Text(PresetNames.Template(path), property, value, hidden) is { } text ? ShortText.Cut(text, LongestValue) : null;

    /// <summary>
    /// Deux valeurs face à face : un objet se réduit à ce qui l'identifie et à ce qui diffère, une longue liste aux éléments qu'un seul
    /// côté a, un texte à sa première ligne différente. Deux valeurs différentes ne s'écrivent pareil que si un secret les sépare.
    /// </summary>
    /// <param name="path">Chemin du réglage, ou de l'élément de liste.</param>
    /// <param name="property">Propriété qui le porte : la liste, pour un élément.</param>
    /// <param name="before">Première valeur.</param>
    /// <param name="after">Seconde valeur.</param>
    /// <param name="hidden">Un réglage voisin la déclare secrète.</param>
    /// <param name="first">Preset de la première valeur : un choix peut porter un autre texte selon ses voisins.</param>
    /// <param name="second">Preset de la seconde.</param>
    public static (string? Before, string? After) Pair(string path, JsonPropertyInfo property, JsonNode? before, JsonNode? after, bool hidden = false, JsonObject? first = null, JsonObject? second = null)
    {
        var (left, right) = Around(Pair(PresetNames.Template(path), property, before, after, hidden));
        return (InContext(path, before, first) ?? left, InContext(path, after, second) ?? right);
    }

    private static (string? Before, string? After) Pair(string template, JsonPropertyInfo property, JsonNode? before, JsonNode? after, bool hidden)
    {
        if (before is JsonObject left && after is JsonObject right)
        {
            if (property.PropertyType != typeof(SecretValue))
            {
                return Elements(TypeOf(property), left, right, template);
            }

            var (one, other) = (Secret(left), Secret(right));
            return one == other && (string?)left["storage"] == "prompt" ? (Question(one, left), Question(other, right)) : (one, other);
        }

        if (before is JsonArray some && after is JsonArray others)
        {
            return Lists(template, property, some, others, hidden);
        }

        var (a, b) = (Text(template, property, before, hidden), Text(template, property, after, hidden));
        if (hidden || before is not JsonValue || after is not JsonValue || TypeOf(property) != typeof(string)
            || (string?)before is not { } old || (string?)after is not { } current || PresetComparison.IsHidden(property, old) || PresetComparison.IsHidden(property, current))
        {
            return (a, b);
        }

        var (oldText, currentText) = (PresetComparison.Masked(old), PresetComparison.Masked(current));
        if (old.Trim().Contains('\n', StringComparison.Ordinal) || current.Trim().Contains('\n', StringComparison.Ordinal))
        {
            var (oldLines, currentLines) = (Lines(oldText), Lines(currentText));

            // Seul un secret masqué diffère : sa ligne est montrée quand même.
            var line = FirstDifference(oldLines, currentLines) ?? FirstDifference(Lines(old), Lines(current)) ?? 0;
            (a, b) = (Line(oldLines, line), Line(currentLines, line));
        }

        // Des espaces ou des fins de ligne ne se voient pas : leur nombre, si.
        return a == b && oldText != currentText ? ($"{a} ({old.Length} signes)", $"{b} ({current.Length} signes)") : (a, b);

        static string? Line(string[] lines, int index) => index < lines.Length ? $"ligne {Number(index + 1)} : {lines[index].Trim()}" : null;

        static string Question(string text, JsonObject secret) => secret["data"] is { } data ? $"{text} : {data}" : text;
    }

    private static int? FirstDifference(string[] left, string[] right)
    {
        for (var i = 0; i < Math.Max(left.Length, right.Length); i++)
        {
            if (left.ElementAtOrDefault(i) != right.ElementAtOrDefault(i))
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>Deux objets : leur clé, puis chaque réglage qui diffère, tel qu'il se lit face à l'autre.</summary>
    private static (string Before, string After) Elements(Type type, JsonObject left, JsonObject right, string template)
    {
        var secrets = PresetComparison.SecretsOf(type, left, right);
        var isElement = template.EndsWith("[]", StringComparison.Ordinal);
        var (before, after) = isElement ? (Key(type, left, template, secrets), Key(type, right, template, secrets)) : ([], []);
        var (leftKeys, rightKeys) = isElement ? (PresetElementKey.Shown(type, left), PresetElementKey.Shown(type, right)) : ([], []);
        foreach (var property in Ordered(type, template).Where(p => !PresetTree.Same(left[p.Name], right[p.Name])))
        {
            var child = $"{template}.{property.Name}";
            var name = PresetNames.Lower(PresetNames.Of(child));
            var isObject = property.PropertyType != typeof(SecretValue) && PresetContract.TypeInfo(property.PropertyType).Kind == JsonTypeInfoKind.Object;
            var (one, other) = Pair(child, property, left[property.Name], right[property.Name], secrets.Contains(property.Name));
            Add(before, one, left[property.Name], leftKeys);
            Add(after, other, right[property.Name], rightKeys);

            void Add(List<string> parts, string? text, JsonNode? value, IReadOnlyList<string> keys)
            {
                if (!keys.Contains(property.Name) && text is not null)
                {
                    parts.Add(value is null ? text : isObject ? (text.Length > 0 ? text : name) : Named(name, OrEmpty(text)));
                }
            }
        }

        return (string.Join(", ", before), string.Join(", ", after));
    }

    /// <summary>Deux listes : entières si elles sont courtes, sinon leur longueur et les éléments qu'un seul côté a ou qui diffèrent.</summary>
    private static (string? Before, string? After) Lists(string template, JsonPropertyInfo property, JsonArray left, JsonArray right, bool hidden)
    {
        var element = PresetContract.TypeInfo(property.PropertyType).ElementType!;
        var isObject = element != typeof(SecretValue) && PresetContract.TypeInfo(element).Kind == JsonTypeInfoKind.Object;
        if (!isObject && left.Count <= LongestList && right.Count <= LongestList)
        {
            return (All(left), All(right));
        }

        var (before, after) = (new List<string>(), new List<string>());
        foreach (var pair in PresetLists.Match(element, left, right, PresetLists.ComparerOf(template)))
        {
            var (one, other) = (pair.Left < 0 ? null : left[pair.Left], pair.Right < 0 ? null : right[pair.Right]);
            if (!PresetTree.Same(one, other))
            {
                var (a, b) = Pair(template + "[]", property, one, other, hidden);
                before.AddRange(a is null ? [] : [a]);
                after.AddRange(b is null ? [] : [b]);
            }
        }

        // Mêmes éléments, dans un autre ordre.
        return before.Count + after.Count == 0 ? (All(left), All(right)) : (Side(before, left.Count), Side(after, right.Count));

        string? All(JsonArray list) => list.Count == 0 ? null : string.Join(", ", list.Select(e => Text(template + "[]", property, e, hidden)));

        static string? Side(List<string> own, int count) =>
            own.Count == 0 ? (count == 0 ? null : Count(count))
            : (count > LongestList ? Count(count) + ", dont " : string.Empty) + string.Join(", ", own.Take(LongestList)) + (own.Count > LongestList ? "…" : string.Empty);
    }

    /// <summary>Deux textes trop longs sont coupés autour de l'endroit où ils se séparent.</summary>
    private static (string? Before, string? After) Around((string? Before, string? After) pair)
    {
        var (before, after) = (pair.Before?.Trim(), pair.After?.Trim());
        if (before is null || after is null || (before.Length <= LongestValue && after.Length <= LongestValue))
        {
            return (Cut(before), Cut(after));
        }

        var same = before.AsSpan().CommonPrefixLength(after);
        return same < LongestValue - Context ? (Cut(before), Cut(after)) : (Window(before), Window(after));

        string? Window(string text) => Cut($"{text[..LongestKey].TrimEnd()} … {text[(same - Context)..].TrimStart()}");

        static string? Cut(string? text) => text is null ? null : ShortText.Cut(text, LongestValue);
    }

    /// <summary>La page d'un annuaire FreeIPA a ses propres mots pour une jonction avec un fichier.</summary>
    private static string? InContext(string path, JsonNode? value, JsonObject? root) =>
        path == "linux.domain.method" && value is not null && root is not null && PresetContract.FindNode(root, "linux.domain.directory")?.Deserialize<LinuxDirectory>(PresetContract.Options) == LinuxDirectory.FreeIpa
            ? PresetNames.Of(value.Deserialize<LinuxDomainMethod>(PresetContract.Options)) : null;

    /// <summary>Texte d'une valeur sur une ligne : « vide » si elle n'en a pas.</summary>
    public static string OrEmpty(string? text) => string.IsNullOrEmpty(text) ? "vide" : text;

    private static string? Text(string template, JsonPropertyInfo property, JsonNode? value, bool hidden)
    {
        switch (value)
        {
            case null:
                return template == "linux.settings.values[].value" ? KeyRemoved : null;
            case JsonObject secret when property.PropertyType == typeof(SecretValue):
                return Secret(secret);
            case JsonObject item:
                return Element(TypeOf(property), item, template);
            case JsonArray array:
                return array.Count == 0 ? null
                    : array.Count > LongestList ? Count(array.Count)
                    : string.Join(", ", array.Select(e => Text(template + "[]", property, e, hidden)));
        }

        var list = template.EndsWith("[]", StringComparison.Ordinal) ? template[..^2] : template;
        var type = Nullable.GetUnderlyingType(TypeOf(property)) ?? TypeOf(property);
        var single = (JsonValue)value;
        if (type.IsEnum)
        {
            return Enumeration(list, type, single);
        }

        if (single.TryGetValue(out bool flag))
        {
            return PresetNames.All.Values.GetValueOrDefault($"{list}={(flag ? "true" : "false")}") ?? (flag ? "Oui" : "Non");
        }

        if (!hidden && PresetNames.All.Values.TryGetValue($"{list}={single}", out var chosen))
        {
            return chosen;
        }

        if (single.TryGetValue(out string? text))
        {
            return hidden || PresetComparison.IsHidden(property, text) ? PresetComparison.Hidden
                : type == typeof(DateTimeOffset) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, out var date) ? date.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)
                : Titles.TryGetValue(list, out var title) && title(text) is { } known ? known
                : OneLine(PresetComparison.Masked(text));
        }

        return PresetNames.Find(list)?.Unit is { } unit ? $"{single.ToJsonString()} {unit}" : single.ToJsonString();
    }

    private static string Enumeration(string template, Type type, JsonValue value)
    {
        if (value.Deserialize(type, PresetContract.Options) is not Enum choice)
        {
            return value.ToString();
        }

        return PresetNames.All.Values.GetValueOrDefault($"{template}={choice}") ?? PresetNames.Of(choice) ?? value.ToString();
    }

    /// <summary>D'où vient un secret, jamais le secret.</summary>
    public static string Secret(JsonObject secret) => (string?)secret["storage"] switch
    {
        "environment" => $"Variable {secret["data"]}",
        "prompt" => "Demandé à la construction",
        _ => secret["data"] is null ? "Aucun" : PresetComparison.Hidden,
    };

    /// <summary>« Atelier, administrateur, nom complet : Poste d'atelier » : la clé, puis ce qui n'est pas la valeur de départ.</summary>
    private static string Element(Type type, JsonObject item, string template)
    {
        var isElement = template.EndsWith("[]", StringComparison.Ordinal);
        var secrets = PresetComparison.SecretsOf(type, item);
        var parts = isElement ? Key(type, item, template, secrets) : [];
        var keys = isElement ? PresetElementKey.Shown(type, item) : [];
        var defaults = PresetTree.DefaultsOf(type);
        foreach (var property in Ordered(type, template))
        {
            var value = item[property.Name];
            var isAlwaysShown = PresetComparison.IsAlwaysShown(type, property.Name);
            if (keys.Contains(property.Name) || property.Name == "order" || (PresetTree.Same(value, defaults[property.Name]) && !isAlwaysShown))
            {
                continue;
            }

            if (value is JsonObject inner && property.PropertyType != typeof(SecretValue))
            {
                var nested = Element(property.PropertyType, inner, $"{template}.{property.Name}");
                if (nested.Length > 0)
                {
                    parts.Add(nested);
                }

                continue;
            }

            var hidden = secrets.Contains(property.Name);
            var text = !hidden && value is JsonValue written && written.TryGetValue(out string? raw) && Lines(raw.Trim()) is { Length: > 1 } lines
                ? $"{Number(lines.Length)} lignes"
                : Text($"{template}.{property.Name}", property, value, hidden);
            text = isAlwaysShown ? OrEmpty(text) : text;
            if (text is not (null or "") && !parts.Contains(text))
            {
                parts.Add(value is null ? text : Named(PresetNames.Lower(PresetNames.Of($"{template}.{property.Name}")), text));
            }
        }

        return string.Join(", ", parts);
    }

    private static string Named(string name, string text) => text == "Oui" ? name : $"{name} : {(text == "Non" ? "non" : text)}";

    /// <summary>Propriétés d'un élément, dans l'ordre de la page.</summary>
    private static IEnumerable<JsonPropertyInfo> Ordered(Type type, string template) =>
        PresetTree.Properties(PresetContract.TypeInfo(type)).OrderBy(p => PresetNames.Find($"{template}.{p.Name}")?.Order ?? int.MaxValue);

    /// <summary>Ce qui désigne un élément : « Setup », « passe windowsPE ».</summary>
    private static List<string> Key(Type type, JsonObject item, string template, IReadOnlyList<string> secrets)
    {
        var info = PresetContract.TypeInfo(type);
        var parts = new List<string>();
        foreach (var field in PresetElementKey.Shown(type, item))
        {
            if (PresetContract.FindProperty(info, field) is { } property && Text($"{template}.{property.Name}", property, item[property.Name], secrets.Contains(property.Name)) is { Length: > 0 } text)
            {
                parts.Add(parts.Count > 0 && (Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType).IsEnum ? $"{PresetNames.Lower(PresetNames.Of($"{template}.{property.Name}"))} {text}" : text);
            }
        }

        return parts;
    }

    private static string? Language(string tag) => LanguageCatalog.Find(tag)?.Name;

    private static string? LinuxSetting(string text)
    {
        var choice = LinuxSettingChoiceText.Parse(text);
        if (LinuxSettingCatalog.Default.Find(choice.Id) is not { } setting)
        {
            return null;
        }

        return choice.Value is null ? setting.Name : $"{setting.Name} : {setting.Input?.Choices.FirstOrDefault(c => c.Value == choice.Value)?.Label ?? choice.Value}";
    }

    private static Type TypeOf(JsonPropertyInfo property) => PresetContract.TypeInfo(property.PropertyType) is { Kind: JsonTypeInfoKind.Enumerable, ElementType: { } element } ? element : property.PropertyType;

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Count(int elements) => $"{Number(elements)} {(elements > 1 ? "éléments" : "élément")}";

    private static string[] Lines(string text) => text.ReplaceLineEndings("\n").Split('\n');

    /// <summary>Première ligne écrite d'un texte qui en a plusieurs, avec leur nombre.</summary>
    private static string OneLine(string text)
    {
        var lines = Lines(text.Trim());
        return lines.Length == 1 ? lines[0] : $"{lines[0].TrimEnd()} … ({Number(lines.Length)} lignes)";
    }
}
