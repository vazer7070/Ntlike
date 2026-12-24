using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Linux.Settings;

/// <summary>Appels des fonctions de <c>Templates/Linux/common/settings.sh</c> pour des réglages du catalogue.</summary>
internal static class LinuxSettingScript
{
    /// <summary>Réglage retenu et sa valeur, déjà contrôlée.</summary>
    public sealed record Item(LinuxSetting Setting, string? Value);

    /// <summary>Réglages du preset : ceux du catalogue, avec une valeur possible ; le dernier d'un même identifiant l'emporte.</summary>
    public static IReadOnlyList<Item> Items(IEnumerable<string> apply)
    {
        var items = new Dictionary<string, Item>(StringComparer.Ordinal);
        foreach (var text in apply)
        {
            var choice = LinuxSettingChoiceText.Parse(text);
            if (LinuxSettingCatalog.Default.Find(choice.Id) is { } setting)
            {
                var value = LinuxSettingCatalog.Value(setting, choice.Value);
                if (LinuxSettingCatalog.Problem(setting, value) is null)
                {
                    items.Remove(setting.Id);
                    items.Add(setting.Id, new Item(setting, value));
                }
            }
        }

        return items.Values.ToList();
    }

    /// <summary>Paquets nécessaires, une ligne par réglage.</summary>
    public static string Packages(IReadOnlyList<Item> items) => string.Join('\n', items
        .SelectMany(i => i.Setting.Operations.Where(o => o.Op == LinuxSettingOperationKind.Package))
        .Select(o => Guard(o, "ntl_setting_packages " + string.Join(' ', o.Install.Select(LinuxShell.Quote))))
        .Distinct(StringComparer.Ordinal));

    /// <summary>Tout sauf les paquets et les commandes du premier démarrage.</summary>
    /// <param name="items">Réglages.</param>
    /// <param name="chosen">Opérations retenues ; null = toutes.</param>
    public static List<string> Apply(IReadOnlyList<Item> items, Func<LinuxSettingOperation, bool>? chosen = null)
    {
        var lines = new List<string>();
        var files = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var (setting, value) in items)
        {
            var operations = setting.Operations
                .Where(o => o.Op != LinuxSettingOperationKind.Package && !o.FirstBoot && (chosen is null || chosen(o)))
                .ToList();
            foreach (var operation in operations.Where(o => o.Op == LinuxSettingOperationKind.Json))
            {
                Merge(files, operation, setting, value);
            }

            var calls = operations
                .Where(o => o.Op != LinuxSettingOperationKind.Json)
                .Select(o => Guard(o, Call(o, setting, value)))
                .ToList();
            if (calls.Count == 0)
            {
                continue;
            }

            lines.Add("ntl_setting " + LinuxShell.Quote(setting.Name));
            lines.AddRange(calls);

            // Un fichier JSON, ou une commande du premier démarrage, s'écrit partout : le réglage n'est jamais sans objet.
            if (chosen is null && !setting.Operations.Any(o => o.Op == LinuxSettingOperationKind.Json || o.FirstBoot))
            {
                lines.Add("ntl_setting_end");
            }
        }

        lines.AddRange(files.Select(f => $"ntl_setting_json {LinuxShell.Quote(f.Key)} {LinuxShell.Quote(f.Value.ToJsonString(NtlikeJson.Options))}"));
        return lines;
    }

    /// <summary>Commandes du premier démarrage.</summary>
    public static List<string> FirstBoot(IReadOnlyList<Item> items) =>
    [
        .. items.SelectMany(i => i.Setting.Operations.Where(o => o.FirstBoot)
            .Select(o => $"ntl_setting {LinuxShell.Quote(i.Setting.Name)}\n{Guard(o, Call(o, i.Setting, i.Value))}")),
    ];

    /// <summary>Ligne d'une clé dans son fichier.</summary>
    public static string Line(string key, string value, LinuxKeyFormat format) => format switch
    {
        LinuxKeyFormat.Shell => $"{key}=\"{value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("$", "\\$", StringComparison.Ordinal).Replace("`", "\\`", StringComparison.Ordinal)}\"",
        LinuxKeyFormat.Spaced => $"{key} = {value}",
        LinuxKeyFormat.Space => $"{key} {value}",
        LinuxKeyFormat.Colon => $"{key}: {value}",
        LinuxKeyFormat.Apt => $"{key} \"{value}\";",
        _ => $"{key}={value}",
    };

    /// <summary>Remplace <c>{}</c> et <c>{/60}</c>.</summary>
    /// <param name="text">Modèle.</param>
    /// <param name="setting">Réglage, pour sa nature de valeur.</param>
    /// <param name="value">Valeur choisie.</param>
    /// <param name="escape">Écriture d'une valeur dans ce contexte ; null = telle quelle.</param>
    public static string Fill(string text, LinuxSetting setting, string? value, Func<string, string>? escape = null)
    {
        if (setting.Input is not { } input || value is null)
        {
            return text;
        }

        var filled = input.Type == LinuxSettingInputType.List
            ? string.Join(", ", LinuxSettingCatalog.Items(input, value).Select(v => $"'{Variant(v)}'"))
            : escape?.Invoke(value) ?? value;
        if (text.Contains("{/60}", StringComparison.Ordinal))
        {
            text = text.Replace("{/60}", (int.TryParse(value, CultureInfo.InvariantCulture, out var seconds) ? seconds / 60 : 0).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        return text.Replace("{}", filled, StringComparison.Ordinal);
    }

    /// <summary>Texte à l'intérieur d'une chaîne GVariant.</summary>
    public static string Variant(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);

    private static string Guard(LinuxSettingOperation o, string call) =>
        o.Families.Count + o.Desktops.Count == 0 && o.Exists is null && o.Missing is null
            ? call
            : $"if ntl_setting_if {LinuxShell.Quote(string.Join(' ', o.Families))} {LinuxShell.Quote(string.Join(' ', o.Desktops))} {LinuxShell.Quote(o.Exists)} {LinuxShell.Quote(o.Missing)}; then {call}; fi";

    private static string Call(LinuxSettingOperation o, LinuxSetting setting, string? value)
    {
        var text = Fill(o.Text ?? string.Empty, setting, value, o.Op == LinuxSettingOperationKind.Dconf ? Variant : null);
        return o.Op switch
        {
            LinuxSettingOperationKind.Dconf => Call(o.Append ? "ntl_setting_dconf_add" : "ntl_setting_dconf", [o.Db ?? "local", o.Schema!, o.Path!, o.Key!, text, .. o.Lock ? ["lock"] : Array.Empty<string>()]),
            LinuxSettingOperationKind.Ini => Call("ntl_setting_key", o.File!, o.Section!, o.Key!, Line(o.Key!, text, LinuxKeyFormat.Plain)),
            LinuxSettingOperationKind.KeyValue => Call("ntl_setting_key", o.File!, string.Empty, o.Key!, Line(o.Key!, text, o.Format)),
            LinuxSettingOperationKind.Sysctl => Call("ntl_setting_sysctl", o.Key!, text),
            LinuxSettingOperationKind.Unit => Call("ntl_setting_unit", o.Scope ?? "system", o.Name!, o.State!),
            LinuxSettingOperationKind.File => Call("ntl_setting_file", o.Path!, o.Mode ?? "0644", Fill(o.Content!, setting, value)),
            LinuxSettingOperationKind.Xfconf => Call("ntl_setting_xfconf", o.Channel!, o.Property!, o.Type!, text),
            LinuxSettingOperationKind.KernelArgument => o.Add is { } add
                ? string.Join("; ", Fill(add, setting, value).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(a => Call("ntl_setting_kernel", "add", a)))
                : Call("ntl_setting_kernel", "remove", o.Remove!),
            LinuxSettingOperationKind.Grub => Call("ntl_setting_grub", o.Key!, text),
            LinuxSettingOperationKind.Mode => Call("ntl_setting_mode", o.Path!, o.Mode!),
            LinuxSettingOperationKind.Link => Call("ntl_setting_link", o.Path!, o.Target!),
            LinuxSettingOperationKind.Command => Call("ntl_setting_command", Fill(o.Run!, setting, value, LinuxShell.Quote)),
            _ => throw new InvalidOperationException($"Opération sans appel : {o.Op}."),
        };
    }

    private static string Call(string function, params IEnumerable<string> arguments) => function + " " + string.Join(' ', arguments.Select(LinuxShell.Quote));

    private static void Merge(Dictionary<string, JsonObject> files, LinuxSettingOperation o, LinuxSetting setting, string? value)
    {
        if (!files.TryGetValue(o.File!, out var node))
        {
            files[o.File!] = node = [];
        }

        var names = Pointer(o.Pointer!);
        foreach (var name in names.SkipLast(1))
        {
            if (node[name] is not JsonObject child)
            {
                node[name] = child = [];
            }

            node = child;
        }

        node[names[^1]] = Json(o.Value!, setting, value);
    }

    /// <summary>Remplace <c>{}</c> dans une valeur JSON : une liste choisie donne un élément par texte dans un tableau, un texte à virgules ailleurs.</summary>
    public static JsonNode? Json(JsonNode? node, LinuxSetting setting, string? value)
    {
        switch (node)
        {
            case JsonArray array:
                return new JsonArray([.. array.SelectMany(n => IsHole(n) && setting.Input is { Type: LinuxSettingInputType.List } input && value is not null
                    ? LinuxSettingCatalog.Items(input, value).Select(v => (JsonNode?)JsonValue.Create(n!.GetValue<string>().Replace("{}", v, StringComparison.Ordinal)))
                    : [Json(n, setting, value)])]);
            case JsonObject container:
                return new JsonObject(container.Select(p => KeyValuePair.Create(p.Key, Json(p.Value, setting, value))));
            default:
                return !IsHole(node) ? node?.DeepClone()
                    : setting.Input is { Type: LinuxSettingInputType.List } list && value is not null ? JsonValue.Create(node!.GetValue<string>().Replace("{}", string.Join(',', LinuxSettingCatalog.Items(list, value)), StringComparison.Ordinal))
                    : JsonValue.Create(Fill(node!.GetValue<string>(), setting, value));
        }
    }

    /// <summary>Vrai pour un texte où se place la valeur choisie.</summary>
    public static bool IsHole(JsonNode? node) => node is JsonValue && node.GetValueKind() == JsonValueKind.String && node.GetValue<string>().Contains("{}", StringComparison.Ordinal);

    internal static IReadOnlyList<string> Pointer(string pointer) =>
        pointer[1..].Split('/').Select(n => n.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)).ToList();
}
