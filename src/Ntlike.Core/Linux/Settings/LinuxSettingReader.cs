using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Services;

namespace Ntlike.Core.Linux.Settings;

/// <summary>État d'un réglage dans une image.</summary>
public enum LinuxSettingState
{
    /// <summary>L'image ne permet pas de le dire (commande, premier démarrage).</summary>
    Unknown,

    /// <summary>Rien, dans ce système, que le réglage puisse changer.</summary>
    Irrelevant,

    /// <summary>L'image a une autre valeur, ou celle par défaut du programme.</summary>
    NotApplied,

    /// <summary>L'image a déjà cette valeur ; pour un réglage à valeur, l'image en fixe une.</summary>
    Applied,
}

/// <summary>État d'un réglage, et sa valeur dans l'image pour ceux qui se choisissent.</summary>
public readonly record struct LinuxSettingReading(LinuxSettingState State, string? Value);

/// <summary>Lit dans une image l'état des réglages du catalogue. Une lecture sert à tous les réglages ; elle n'est pas prévue pour plusieurs fils.</summary>
public sealed partial class LinuxSettingReader
{
    private static readonly string[] SysctlFolders = ["/etc/sysctl.d", "/usr/local/lib/sysctl.d", "/usr/lib/sysctl.d"];

    private readonly ILinuxRoot _root;
    private readonly LinuxServiceInventory _services;
    private readonly Dictionary<string, string?> _texts = new(StringComparer.Ordinal);
    private readonly Lazy<IReadOnlyList<string>> _families;
    private readonly Lazy<Dictionary<string, string>> _sysctl;
    private readonly Lazy<HashSet<string>> _schemas;
    private readonly Lazy<(Dictionary<string, string> Variables, HashSet<string> Arguments)> _grub;

    /// <param name="root">Système racine.</param>
    /// <param name="services">Unités de ce système.</param>
    public LinuxSettingReader(ILinuxRoot root, LinuxServiceInventory services)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(services);
        (_root, _services) = (root, services);
        _families = new(Families);
        _sysctl = new(Sysctl);
        _schemas = new(Schemas);
        _grub = new(Grub);
    }

    /// <summary>Le système concerne une opération : réponse à une opération, et valeur lue à la place de <c>{}</c>.</summary>
    /// <param name="IsRelevant">Faux si sa cible n'existe pas dans ce système.</param>
    /// <param name="IsApplied">Null si l'image ne permet pas de le dire.</param>
    /// <param name="Value">Valeur choisie lue dans l'image.</param>
    private readonly record struct Answer(bool IsRelevant, bool? IsApplied, string? Value = null);

    /// <summary>État d'un réglage dans ce système.</summary>
    public LinuxSettingReading Read(LinuxSetting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        var answers = setting.Operations
            .Where(o => o.Op != LinuxSettingOperationKind.Package && Concerns(o))
            .Select(o => Read(o, setting))
            .Where(a => a.IsRelevant)
            .ToList();
        if (answers.Count == 0)
        {
            return new(LinuxSettingState.Irrelevant, null);
        }

        if (answers.Any(a => a.IsApplied == false))
        {
            return new(LinuxSettingState.NotApplied, null);
        }

        var values = answers.Select(a => a.Value).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        return answers.Any(a => a.IsApplied is null) ? new(LinuxSettingState.Unknown, null)
            : values.Count > 1 ? new(LinuxSettingState.NotApplied, null)
            : new(LinuxSettingState.Applied, values.FirstOrDefault());
    }

    private bool Concerns(LinuxSettingOperation o) =>
        (o.Families.Count == 0 || o.Families.Any(_families.Value.Contains))
        && (o.Desktops.Count == 0 || o.Desktops.Any(d => _root.Find("/usr/bin/" + Program(d)) is not null))
        && (o.Exists is null || Exists(o.Exists))
        && (o.Missing is null || !Exists(o.Missing));

    private bool Exists(string path) => _root.Find(path, follow: false) is not null || (Vendor(path) is { } vendor && _root.Find(vendor, follow: false) is not null);

    /// <summary>openSUSE garde dans <c>/usr/etc</c> les fichiers qu'<c>/etc</c> peut remplacer.</summary>
    private static string? Vendor(string path) => path.StartsWith("/etc/", StringComparison.Ordinal) ? "/usr" + path : null;

    /// <summary>Valeur d'une clé ; ce que NTLike écrit dans un dossier de compléments (<c>ntl_setting_place</c>) l'emporte.</summary>
    private string? Value(LinuxSettingOperation o)
    {
        var place = o.File switch
        {
            "/etc/login.defs" => "/etc/login.defs.d/zz-ntlike.defs",
            "/etc/zypp/zypp.conf" => "/etc/zypp/zypp.conf.d/zz-ntlike.conf",
            _ => null,
        };
        return (place is null ? null : Read(place)) ?? Read(o.File!);

        string? Read(string path) => LinuxConfigFile.Value(Text(path), o.Section, o.Key!, LinuxConfigFile.IsSsh(path));
    }

    private Answer Read(LinuxSettingOperation o, LinuxSetting setting) => o.Op switch
    {
        _ when o.FirstBoot => new(true, null),
        LinuxSettingOperationKind.Sysctl => Compare(o.Text!, _sysctl.Value.GetValueOrDefault(o.Key!), setting),
        LinuxSettingOperationKind.Ini or LinuxSettingOperationKind.KeyValue => Compare(o.Text!, Value(o), setting),
        LinuxSettingOperationKind.File => Compare(o.Content!.TrimEnd('\n'), Text(o.Path!)?.TrimEnd('\n'), setting),
        LinuxSettingOperationKind.Link => new(true, _root.Find(o.Path!, follow: false)?.LinkTarget == o.Target),
        LinuxSettingOperationKind.Mode => _root.Find(o.Path!) is { } entry ? new(true, entry.Mode == Convert.ToInt32(o.Mode, 8)) : default,
        LinuxSettingOperationKind.Unit => Unit(o),
        LinuxSettingOperationKind.Dconf => _schemas.Value.Contains(o.Schema!) ? Dconf(o, setting) : default,
        LinuxSettingOperationKind.Json => Json(o, setting),
        LinuxSettingOperationKind.Xfconf => Compare(o.Text!, Xfconf(o), setting),
        LinuxSettingOperationKind.Grub => Compare(o.Text!, _grub.Value.Variables.GetValueOrDefault(o.Key!), setting),
        LinuxSettingOperationKind.KernelArgument => Argument(o, setting),
        _ => new(true, null),
    };

    private Answer Unit(LinuxSettingOperation o)
    {
        if (_services.Find((o.Scope == "user" ? LinuxUnitName.User : string.Empty) + o.Name) is not { } unit)
        {
            return default;
        }

        return new(true, o.State switch
        {
            "enabled" => unit.State == LinuxUnitState.Enabled,
            "disabled" => unit.State is LinuxUnitState.Disabled or LinuxUnitState.Masked,
            _ => unit.State == LinuxUnitState.Masked,
        });
    }

    private Answer Argument(LinuxSettingOperation o, LinuxSetting setting)
    {
        var arguments = _grub.Value.Arguments;
        if (o.Remove is { } removed)
        {
            return new(true, !arguments.Any(a => a == removed || a.StartsWith(removed + "=", StringComparison.Ordinal)));
        }

        var wanted = o.Add!.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (wanted is not [var one] || !one.Contains("{}", StringComparison.Ordinal))
        {
            return new(true, wanted.All(arguments.Contains));
        }

        return one == "{}" ? new(true, null) : arguments.Select(a => Compare(one, a, setting)).FirstOrDefault(a => a.IsApplied == true) is { IsRelevant: true } found ? found : new(true, false);
    }

    private Answer Dconf(LinuxSettingOperation o, LinuxSetting setting)
    {
        string? found = null;
        foreach (var folder in o.Db == "greeter" ? new[] { "/etc/dconf/db/gdm.d", "/usr/share/gdm/dconf" } : ["/etc/dconf/db/local.d"])
        {
            foreach (var entry in _root.List(folder).Where(e => e.Type != LinuxEntryType.Directory))
            {
                found = LinuxConfigFile.Value(Text($"{folder}/{entry.Name}"), o.Path!.Trim('/'), o.Key!) ?? found;
            }
        }

        if (o.Append)
        {
            return ListItem().Matches(found ?? string.Empty).Select(m => Compare(o.Text!, m.Value, setting)).FirstOrDefault(a => a.IsApplied == true) is { IsRelevant: true } item ? item : new(true, false);
        }

        return Compare(o.Text!, found is null || o.Text is not ['\'', .., '\''] ? found : $"'{found}'", setting);
    }

    private Answer Json(LinuxSettingOperation o, LinuxSetting setting)
    {
        try
        {
            var node = Text(o.File!) is { Length: > 0 } text ? JsonNode.Parse(text) : null;
            foreach (var name in LinuxSettingScript.Pointer(o.Pointer!))
            {
                node = (node as JsonObject)?[name];
            }

            return node is null ? new(true, false)
                : setting.Input is { Type: LinuxSettingInputType.List } && Items(o.Value, node) is { } items ? new(true, items.Count > 0, items.Count > 0 ? string.Join(", ", items) : null)
                : node.GetValueKind() == JsonValueKind.String && o.Value!.GetValueKind() == JsonValueKind.String ? Compare(o.Value.GetValue<string>(), node.GetValue<string>(), setting)
                : new(true, JsonNode.DeepEquals(node, o.Value));
        }
        catch (JsonException)
        {
            return new(true, null);
        }
    }

    /// <summary>Textes d'une liste choisie, écrits en tableau ou séparés par des virgules ; null si le modèle n'en attend pas.</summary>
    private static List<string>? Items(JsonNode? template, JsonNode node) => (template, node) switch
    {
        (JsonArray { Count: 1 } holes, JsonArray array) when LinuxSettingScript.IsHole(holes[0]) => array.OfType<JsonValue>().Where(v => v.GetValueKind() == JsonValueKind.String).Select(v => v.GetValue<string>()).ToList(),
        (JsonValue hole, JsonValue text) when LinuxSettingScript.IsHole(hole) && text.GetValueKind() == JsonValueKind.String => [.. text.GetValue<string>().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
        _ => null,
    };

    private string? Xfconf(LinuxSettingOperation o)
    {
        foreach (var folder in new[] { "/etc/xdg/xdg-xubuntu", "/etc/xdg" })
        {
            if (Text($"{folder}/xfce4/xfconf/xfce-perchannel-xml/{o.Channel}.xml") is not { Length: > 0 } text)
            {
                continue;
            }

            try
            {
                XElement? node = XDocument.Parse(text).Root;
                foreach (var part in o.Property!.Trim('/').Split('/'))
                {
                    node = node?.Elements("property").FirstOrDefault(p => (string?)p.Attribute("name") == part);
                }

                if ((string?)node?.Attribute("value") is { } value)
                {
                    return value;
                }
            }
            catch (XmlException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>Compare une valeur au modèle du catalogue, et en tire la valeur choisie.</summary>
    private static Answer Compare(string template, string? actual, LinuxSetting setting)
    {
        if (actual is null)
        {
            return new(true, false);
        }

        if (setting.Input is not { } input || !template.Contains('{', StringComparison.Ordinal) || !Hole().IsMatch(template))
        {
            return new(true, actual == template);
        }

        var pattern = Hole().Replace(Regex.Escape(template).Replace(@"\{}", "{}", StringComparison.Ordinal).Replace(@"\{/60}", "{/60}", StringComparison.Ordinal), m => m.Value == "{}" ? "(?<value>.*)" : "(?<minutes>[0-9]+)");
        if (Regex.Match(actual, "^" + pattern + "$", RegexOptions.CultureInvariant | RegexOptions.Singleline) is not { Success: true } match)
        {
            return new(true, false);
        }

        if (!match.Groups["value"].Success)
        {
            return new(true, true, int.TryParse(match.Groups["minutes"].Value, CultureInfo.InvariantCulture, out var minutes) ? (minutes * 60).ToString(CultureInfo.InvariantCulture) : null);
        }

        var value = match.Groups["value"].Value;
        return new(true, true, input.Type == LinuxSettingInputType.List ? string.Join(", ", ListItem().Matches(value).Select(m => m.Groups[1].Value)) : value);
    }

    private IReadOnlyList<string> Families()
    {
        var release = Text("/etc/os-release") ?? Text("/usr/lib/os-release");
        var names = $"{LinuxConfigFile.Value(release, null, "ID")} {LinuxConfigFile.Value(release, null, "ID_LIKE")}".Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return names.Contains("ubuntu") ? ["ubuntu", "debian"]
            : names.Contains("debian") ? ["debian"]
            : names.Contains("rhel") || names.Contains("centos") ? ["rhel"]
            : names.Contains("fedora") ? ["fedora"]
            : names.Contains("suse") || names.Contains("opensuse") ? ["suse"]
            : names.Contains("arch") ? ["arch"]
            : [];
    }

    /// <summary>Valeurs de sysctl : un fichier de même nom en masque un autre, le dernier nom l'emporte.</summary>
    private Dictionary<string, string> Sysctl()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var folder in SysctlFolders)
        {
            foreach (var entry in _root.List(folder).Where(e => e.Name.EndsWith(".conf", StringComparison.Ordinal)))
            {
                files.TryAdd(entry.Name, $"{folder}/{entry.Name}");
            }
        }

        foreach (var path in files.Values)
        {
            foreach (var line in (Text(path) ?? string.Empty).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] is not ('#' or ';')))
            {
                if (line.IndexOf('=', StringComparison.Ordinal) is var split and > 0)
                {
                    values[line[..split].Trim().TrimStart('-').Replace('/', '.')] = line[(split + 1)..].Trim();
                }
            }
        }

        return values;
    }

    private HashSet<string> Schemas()
    {
        const string folder = "/usr/share/glib-2.0/schemas";
        var schemas = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in _root.List(folder).Where(e => e.Name.EndsWith(".xml", StringComparison.Ordinal)))
        {
            schemas.UnionWith(Schema().Matches(Text($"{folder}/{entry.Name}") ?? string.Empty).Select(m => m.Groups[1].Value));
        }

        return schemas;
    }

    private (Dictionary<string, string> Variables, HashSet<string> Arguments) Grub()
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in new[] { "/etc/default/grub" }.Concat(_root.List("/etc/default/grub.d").Where(e => e.Name.EndsWith(".cfg", StringComparison.Ordinal)).Select(e => "/etc/default/grub.d/" + e.Name)))
        {
            foreach (Match line in Assignment().Matches(Text(path) ?? string.Empty))
            {
                // Argument retiré par NTLike : il ne reste que ceux que les lignes suivantes ajoutent.
                if (line.Groups[3].Success)
                {
                    foreach (var name in new[] { "GRUB_CMDLINE_LINUX", "GRUB_CMDLINE_LINUX_DEFAULT" }.Where(variables.ContainsKey))
                    {
                        variables[name] = string.Join(' ', variables[name].Split(' ', StringSplitOptions.RemoveEmptyEntries)
                            .Where(a => a != line.Groups[3].Value && !a.StartsWith(line.Groups[3].Value + "=", StringComparison.Ordinal)));
                    }

                    continue;
                }

                var value = line.Groups[2].Value.Trim().Trim('"', '\'');
                foreach (var name in variables.Keys.OrderByDescending(n => n.Length).ToList())
                {
                    value = value.Replace("$" + name, variables[name], StringComparison.Ordinal);
                }

                variables[line.Groups[1].Value] = value;
            }
        }

        var arguments = new[] { "GRUB_CMDLINE_LINUX", "GRUB_CMDLINE_LINUX_DEFAULT" }.SelectMany(n => variables.GetValueOrDefault(n, string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return (variables, arguments.ToHashSet(StringComparer.Ordinal));
    }

    private string? Text(string path)
    {
        if (!_texts.TryGetValue(path, out var text))
        {
            _texts[path] = text = _root.ReadText(path) ?? (Vendor(path) is { } vendor ? _root.ReadText(vendor) : null);
        }

        return text;
    }

    private static string Program(string desktop) => desktop switch
    {
        "gnome" => "gnome-shell",
        "kde" => "plasmashell",
        "xfce" => "xfce4-session",
        "mate" => "mate-session",
        "lxqt" => "lxqt-session",
        "budgie" => "budgie-panel",
        _ => desktop,
    };

    [GeneratedRegex(@"\{(/60)?\}", RegexOptions.CultureInvariant)]
    private static partial Regex Hole();

    [GeneratedRegex(@"'((?:[^'\\]|\\.)*)'", RegexOptions.CultureInvariant)]
    private static partial Regex ListItem();

    [GeneratedRegex("<schema [^>]*id=[\"']([^\"']+)[\"']", RegexOptions.CultureInvariant)]
    private static partial Regex Schema();

    [GeneratedRegex(@"^(?:(GRUB_[A-Z0-9_]+)=(.*)|ntlike_sans '(.*)')$", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Assignment();
}
