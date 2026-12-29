using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Ntlike.Core.Linux.Devices;
using Ntlike.Core.Linux.Files;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Kernel;
using Ntlike.Core.Linux.Security;
using Ntlike.Core.Linux.Settings;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Import;

/// <summary>
/// Ce qui désigne un élément d'une liste : deux éléments de même clé dans deux presets sont le même réglage. Sans règle propre à
/// son type, la clé est le premier champ usuel rempli (nom, chemin…).
/// </summary>
internal static class PresetElementKey
{
    private static readonly Dictionary<Type, string[][]> Rules = new()
    {
        // Un tableau intérieur : champs dont le premier rempli compte ; plusieurs tableaux : tous comptent.
        [typeof(DriverPackReference)] = [["manufacturer"], ["model"], ["osVersion"]],
        [typeof(RegistryOperation)] = [["key"], ["name"]],
        [typeof(CertificateAddition)] = [["path"], ["store"]],
        [typeof(WifiProfileAddition)] = [["ssid", "profileFile"]],
        [typeof(HostsEntry)] = [["address"], ["names"]],
        [typeof(ShortcutAddition)] = [["name"], ["location"]],
        [typeof(GroupPolicyAddition)] = [["path"], ["scope"]],
        [typeof(UnattendCommand)] = [["commandLine"]],
        [typeof(UnattendFragment)] = [["name"], ["pass"]],
        [typeof(SoftwareItem)] = [["packageId", "catalogId", "name", "source"]],
        [typeof(EditionRename)] = [["index"]],
        [typeof(FogModelDrivers)] = [["model"], ["match"]],
        [typeof(LinuxSoftwareItem)] = [["catalogId", "name", "source"]],
        [typeof(LinuxConfigValue)] = [["file"], ["section"], ["key"]],
        [typeof(LinuxLimit)] = [["domain"], ["kind"], ["item"]],
        [typeof(LinuxFileEdit)] = [["path"], ["find"]],
        [typeof(LinuxDriver)] = [["package", "path"]],
        [typeof(LinuxFirewallRule)] = [["direction"], ["port"], ["protocol"], ["source"], ["destination"]],
        [typeof(LinuxPartition)] = [["mount", "device", "name"]],
        [typeof(LinuxShareOptions)] = [["folder", "name", "source"]],
    };

    private static readonly string[] Usual = ["id", "name", "ssid", "mac", "letter", "match", "module", "type", "key", "path", "packagePath", "model"];

    /// <summary>Clé et texte montré d'un élément ; sans champ reconnu, l'élément entier est sa clé.</summary>
    public static (string Key, string Label) Of(Type type, JsonNode? element)
    {
        if (element is not JsonObject item)
        {
            var text = element is JsonValue value ? Text(value) : string.Empty;
            return (text, PresetComparison.Masked(text));
        }

        var parts = Fields(type, item).Select(n => Text(item[n])).ToList();
        if (parts.All(p => p.Length == 0))
        {
            return (item.ToJsonString(), "(sans nom)");
        }

        var label = PresetComparison.Masked(string.Join(", ", parts.Where(p => p.Length > 0)));
        if (type == typeof(RegistryOperation))
        {
            // HKLM et HKEY_LOCAL_MACHINE sont la même racine.
            parts[0] = OfflineRegistryTranslator.NormalizeKey(parts[0]) ?? parts[0];

            // Supprimer une clé entière et écrire sa valeur par défaut sont deux opérations.
            if (Text(item["kind"]).EndsWith("Key", StringComparison.Ordinal))
            {
                parts.Add("*");
                label += ", *";
            }
        }

        return (string.Join('\u001f', parts), label);
    }

    /// <summary>Champs dont la clé est faite, dans son ordre.</summary>
    public static IReadOnlyList<string> Fields(Type type, JsonObject item)
    {
        if (Rules.TryGetValue(type, out var rule))
        {
            return rule.Select(names => names.FirstOrDefault(n => Text(item[n]).Length > 0) ?? names[0]).ToList();
        }

        return HasText(type, "source") && (HasText(type, "destination") || HasText(type, "path"))
            ? ["source", item["destination"] is null ? "path" : "destination"]
            // La clé d'un réseau Wi-Fi est un secret, pas un nom.
            : [Usual.FirstOrDefault(n => item[n] is not JsonObject && Text(item[n]).Length > 0) ?? Usual[0]];
    }

    /// <summary>Champs qui nomment un élément sur sa page : ceux de sa clé, ou la description d'une commande qui en a une.</summary>
    public static IReadOnlyList<string> Shown(Type type, JsonObject item) => type == typeof(UnattendCommand) && Text(item["description"]).Length > 0 ? ["description"] : Fields(type, item);

    private static bool HasText(Type type, string name) => PresetContract.FindProperty(PresetContract.TypeInfo(type), name) is { } property && property.PropertyType == typeof(string);

    private static string Text(JsonNode? node) => node switch
    {
        null => string.Empty,
        JsonValue value when value.TryGetValue(out string? text) => text.Trim(),
        JsonArray array => string.Join(' ', array.Select(Text)),
        _ => node.ToJsonString(),
    };
}

/// <summary>Éléments de deux listes mis en face l'un de l'autre.</summary>
internal static class PresetLists
{
    public sealed record Pair(string Label, int Left, int Right);

    /// <summary>Paires dans l'ordre de la première liste, puis éléments propres à la seconde ; -1 : absent.</summary>
    public static List<Pair> Match(Type elementType, JsonArray left, JsonArray right, StringComparer comparer)
    {
        var keys = right.Select((e, i) => (PresetElementKey.Of(elementType, e).Key, Index: i)).ToList();
        var waiting = new Dictionary<string, Queue<int>>(comparer);
        foreach (var (key, index) in keys)
        {
            (waiting.TryGetValue(key, out var queue) ? queue : waiting[key] = new Queue<int>()).Enqueue(index);
        }

        var pairs = new List<Pair>();
        var taken = new HashSet<int>();
        for (var i = 0; i < left.Count; i++)
        {
            var (key, label) = PresetElementKey.Of(elementType, left[i]);
            var match = waiting.TryGetValue(key, out var queue) && queue.TryDequeue(out var index) ? index : -1;
            taken.Add(match);
            pairs.Add(new Pair(label, i, match));
        }

        pairs.AddRange(keys.Where(k => !taken.Contains(k.Index)).Select(k => new Pair(PresetElementKey.Of(elementType, right[k.Index]).Label, -1, k.Index)));
        return pairs;
    }

    /// <summary>
    /// Élément de droite, écrit comme son vis-à-vis de gauche quand seule la racine d'une clé de registre est écrite autrement
    /// (<c>HKLM</c>, <c>HKEY_LOCAL_MACHINE</c>).
    /// </summary>
    public static JsonNode? Align(Type elementType, JsonNode? left, JsonNode? right)
    {
        if (elementType != typeof(RegistryOperation) || left is not JsonObject || right is not JsonObject operation || PresetTree.Same(left["key"], right["key"]))
        {
            return right;
        }

        var aligned = (JsonObject)operation.DeepClone();
        aligned["key"] = left["key"]?.DeepClone();
        return aligned;
    }

    /// <summary>Linux distingue les majuscules ; les noms de Windows non.</summary>
    public static StringComparer ComparerOf(string path) => PresetParts.IsWithin(path, "linux") ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
}
