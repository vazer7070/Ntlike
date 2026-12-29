using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Files;
using Ntlike.Core.Languages;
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
    /// <c>unattend.winPECommands[1]</c> « Commande 2 de Windows PE ».
    /// </summary>
    public static string Name(JsonObject root, string path)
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
                    return path;
                }

                (walked, type, node) = (PresetPath.Property(walked, property.Name), property.PropertyType, (node as JsonObject)?[property.Name]);
                continue;
            }

            if (info.ElementType is not { } element || PresetNames.Find(walked) is not { } list)
            {
                return path;
            }

            node = node is JsonArray array && index < array.Count ? array[index] : null;
            walked = PresetPath.Index(walked, index);
            if (walked.Length < path.Length)
            {
                var key = list.IsNumbered || node is not JsonObject item ? string.Empty : ShortText.Cut(string.Join(", ", Key(element, item, PresetNames.Template(walked))), LongestKey);
                names.Add(key.Length == 0 ? list.ElementName(index) : $"{list.ElementName(index)} {key}");
            }

            type = element;
        }

        names.Add(PresetNames.Of(path));
        return string.Join(" : ", names.Select((n, i) => i == 0 ? n : PresetNames.Lower(n)));
    }

    /// <summary>Valeur seule ; null si le réglage n'en a pas.</summary>
    /// <param name="path">Chemin du réglage, ou de l'élément de liste.</param>
    /// <param name="property">Propriété qui le porte : la liste, pour un élément.</param>
    /// <param name="value">Valeur.</param>
    /// <param name="hidden">Un réglage voisin la déclare secrète.</param>
    public static string? Value(string path, JsonPropertyInfo property, JsonNode? value, bool hidden = false) =>
        Text(PresetNames.Template(path), property, value, hidden) is { } text ? ShortText.Cut(text, LongestValue) : null;

    /// <summary>Deux valeurs face à face : un objet se réduit à ce qui l'identifie et à ce qui diffère, un texte à sa première ligne différente.</summary>
    public static (string? Before, string? After) Pair(string path, JsonPropertyInfo property, JsonNode? before, JsonNode? after, bool hidden = false)
    {
        var template = PresetNames.Template(path);
        if (before is JsonObject left && after is JsonObject right && property.PropertyType != typeof(SecretValue))
        {
            var type = TypeOf(property);
            var changed = PresetTree.Properties(PresetContract.TypeInfo(type)).Where(p => !PresetTree.Same(left[p.Name], right[p.Name])).ToList();
            return (Side(left), Side(right));

            string Side(JsonObject item) => ShortText.Cut(Element(type, item, template, changed), LongestValue);
        }

        if (before is JsonValue first && after is JsonValue second && !hidden && first.TryGetValue(out string? old) && second.TryGetValue(out string? current) && !PresetComparison.IsHidden(property, old) && !PresetComparison.IsHidden(property, current)
            && (old.Trim().Contains('\n', StringComparison.Ordinal) || current.Trim().Contains('\n', StringComparison.Ordinal)))
        {
            var (a, b) = (Lines(old), Lines(current));
            var line = Enumerable.Range(0, Math.Max(a.Length, b.Length)).FirstOrDefault(i => a.ElementAtOrDefault(i) != b.ElementAtOrDefault(i));
            return (Line(a, line), Line(b, line));
        }

        return (Value(path, property, before, hidden), Value(path, property, after, hidden));

        static string? Line(string[] lines, int index) => index < lines.Length ? ShortText.Cut($"ligne {(index + 1).ToString(CultureInfo.InvariantCulture)} : {lines[index].Trim()}", LongestValue) : null;
    }

    /// <summary>Texte d'une valeur sur une ligne : « vide » si elle n'en a pas.</summary>
    public static string OrEmpty(string? text) => string.IsNullOrEmpty(text) ? "vide" : text;

    /// <summary>Vrai si un autre réglage de l'objet déclare celui-ci secret.</summary>
    public static bool IsHiddenBy(JsonNode? owner, string property) => owner is JsonObject item && property switch
    {
        "data" => IsTrue(item["sensitive"]),
        "content" or "arguments" => IsTrue(item["containsSecret"]),
        _ => false,
    };

    private static string? Text(string template, JsonPropertyInfo property, JsonNode? value, bool hidden)
    {
        switch (value)
        {
            case null:
                return null;
            case JsonObject secret when property.PropertyType == typeof(SecretValue):
                return Secret(secret);
            case JsonObject item:
                return Element(TypeOf(property), item, template, null);
            case JsonArray array:
                return array.Count == 0 ? null
                    : array.Count > LongestList ? array.Count.ToString(CultureInfo.InvariantCulture) + " éléments"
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
                : OneLine(text);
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
    /// <param name="only">Propriétés montrées après la clé ; null = celles qui ont changé.</param>
    private static string Element(Type type, JsonObject item, string template, IReadOnlyCollection<JsonPropertyInfo>? only)
    {
        var isElement = template.EndsWith("[]", StringComparison.Ordinal);
        var parts = isElement ? Key(type, item, template) : [];
        var keys = isElement ? PresetElementKey.Fields(type, item) : [];
        var defaults = PresetTree.DefaultsOf(type);
        foreach (var property in PresetTree.Properties(PresetContract.TypeInfo(type)).OrderBy(p => PresetNames.Find($"{template}.{p.Name}")?.Order ?? int.MaxValue))
        {
            var value = item[property.Name];
            if (keys.Contains(property.Name) || (only is null ? property.Name == "order" || PresetTree.Same(value, defaults[property.Name]) : only.All(p => p.Name != property.Name)))
            {
                continue;
            }

            if (value is JsonObject inner && property.PropertyType != typeof(SecretValue))
            {
                var nested = Element(property.PropertyType, inner, $"{template}.{property.Name}", null);
                if (nested.Length > 0)
                {
                    parts.Add(nested);
                }

                continue;
            }

            var name = PresetNames.Lower(PresetNames.Of($"{template}.{property.Name}"));
            var hidden = IsHiddenBy(item, property.Name);
            var text = !hidden && value is JsonValue written && written.TryGetValue(out string? raw) && Lines(raw.Trim()) is { Length: > 1 } lines
                ? $"{lines.Length.ToString(CultureInfo.InvariantCulture)} lignes"
                : Text($"{template}.{property.Name}", property, value, hidden);
            if (text is not (null or "") && !parts.Contains(text))
            {
                parts.Add(text == "Oui" ? name : $"{name} : {(text == "Non" ? "non" : text)}");
            }
        }

        return string.Join(", ", parts);
    }

    /// <summary>Ce qui désigne un élément : « Setup », « passe windowsPE ».</summary>
    private static List<string> Key(Type type, JsonObject item, string template)
    {
        var info = PresetContract.TypeInfo(type);
        var parts = new List<string>();
        foreach (var field in PresetElementKey.Fields(type, item))
        {
            if (PresetContract.FindProperty(info, field) is { } property && Text($"{template}.{property.Name}", property, item[property.Name], IsHiddenBy(item, property.Name)) is { Length: > 0 } text)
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

    private static bool IsTrue(JsonNode? node) => node is JsonValue value && value.TryGetValue(out bool flag) && flag;

    private static string[] Lines(string text) => text.ReplaceLineEndings("\n").Split('\n');

    /// <summary>Première ligne écrite d'un texte qui en a plusieurs, avec leur nombre.</summary>
    private static string OneLine(string text)
    {
        var lines = Lines(text.Trim());
        return lines.Length == 1 ? lines[0] : $"{lines[0].TrimEnd()} … ({lines.Length.ToString(CultureInfo.InvariantCulture)} lignes)";
    }
}
