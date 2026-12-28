using System.Globalization;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Images;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Ntlike.Core.Linux.Install;

/// <summary>Contrôle un fichier autoinstall : YAML, clés connues, types et valeurs. Ce que Subiquity refuserait est une erreur ; ce qu'il ignorerait, un avertissement.</summary>
internal static class AutoinstallValidator
{
    private const string Text = "texte", Flag = "true ou false", Number = "nombre", List = "liste", Map = "table", Commands = "liste de commandes", Any = "";

    /// <summary>Clés et leur contenu : type, ou valeurs séparées par « | ». « ! » : obligatoire dans sa table.</summary>
    private static readonly Dictionary<string, string> Keys = new(StringComparer.Ordinal)
    {
        ["version"] = Number, ["interactive-sections"] = List, ["early-commands"] = Commands, ["reporting"] = Map, ["error-commands"] = Commands,
        ["user-data"] = Map, ["packages"] = List, ["debconf-selections"] = Text, ["locale"] = Text, ["refresh-installer"] = Map, ["kernel"] = Map,
        ["kernel-crash-dumps"] = Map, ["keyboard"] = Map, ["zdevs"] = List, ["source"] = Map, ["network"] = Map, ["ubuntu-pro"] = Map, ["ubuntu-advantage"] = Map,
        ["proxy"] = Text, ["apt"] = Map, ["storage"] = Map, ["identity"] = Map, ["ssh"] = Map, ["snaps"] = List, ["active-directory"] = Map, ["codecs"] = Map,
        ["drivers"] = Map, ["oem"] = Map, ["timezone"] = Text, ["updates"] = "security|all", ["late-commands"] = Commands, ["shutdown"] = "reboot|poweroff",
        ["refresh-installer/update"] = Flag, ["refresh-installer/channel"] = Text, ["kernel/package"] = Text, ["kernel/flavor"] = Text,
        ["kernel-crash-dumps/enabled"] = Any, ["keyboard/layout"] = "!" + Text, ["keyboard/variant"] = Text, ["keyboard/toggle"] = Text,
        ["source/search_drivers"] = Flag, ["source/id"] = Text, ["ubuntu-pro/token"] = Text, ["ubuntu-advantage/token"] = Text,
        ["identity/realname"] = Text, ["identity/username"] = "!" + Text, ["identity/hostname"] = "!" + Text, ["identity/password"] = "!" + Text, ["identity/groups"] = Any,
        ["ssh/install-server"] = Flag, ["ssh/authorized-keys"] = List, ["ssh/allow-pw"] = Flag,
        ["active-directory/admin-name"] = Text, ["active-directory/domain-name"] = Text,
        ["codecs/install"] = Flag, ["drivers/install"] = Flag, ["oem/install"] = "!true|false|auto",
        ["storage/layout"] = Map, ["storage/config"] = List, ["storage/swap"] = Map, ["storage/grub"] = Map, ["storage/version"] = Number, ["storage/" + AutoinstallStorage.HelperKey] = Map,
        ["storage/layout/name"] = "!lvm|direct|zfs|btrfs|hybrid|dd", ["storage/layout/mode"] = "reformat_disk|use_gap", ["storage/layout/match"] = Any, ["storage/layout/password"] = Text,
        ["storage/layout/recovery-key"] = Any, ["storage/layout/sizing-policy"] = "scaled|all", ["storage/layout/ptable"] = "gpt|msdos", ["storage/layout/encrypted"] = Flag,
        ["storage/layout/reset-partition"] = Any, ["storage/layout/reset-partition-only"] = Flag,
    };

    /// <summary>Tables où Subiquity refuse une clé inconnue.</summary>
    private static readonly HashSet<string> Closed = new(StringComparer.Ordinal) { "refresh-installer", "kernel-crash-dumps", "keyboard", "identity", "active-directory" };

    /// <summary>Actions de <c>storage/config</c> et ce que chacune doit nommer.</summary>
    private static readonly Dictionary<string, string[]> Actions = new(StringComparer.Ordinal)
    {
        ["disk"] = [], ["partition"] = ["device", "size"], ["format"] = ["volume", "fstype"], ["mount"] = ["device", "path"], ["raid"] = ["name", "raidlevel", "devices"],
        ["dm_crypt"] = ["volume"], ["lvm_volgroup"] = ["name", "devices"], ["lvm_partition"] = ["volgroup", "name"], ["zpool"] = ["pool", "vdevs"], ["zfs"] = ["pool", "volume"],
        ["bcache"] = [], ["nvme_controller"] = [], ["device"] = [], ["dasd"] = [],
    };

    /// <summary>Clés d'une action qui nomment une autre action.</summary>
    private static readonly string[] References = ["device", "volume", "devices", "spare_devices", "volgroup", "vdevs"];

    public static IReadOnlyList<LinuxAnswerProblem> Validate(string text, LinuxImageInfo? image)
    {
        ArgumentNullException.ThrowIfNull(text);
        var problems = new List<LinuxAnswerProblem>();
        var stream = new YamlStream();
        try
        {
            stream.Load(new StringReader(text));
        }
        catch (YamlException e)
        {
            return [new LinuxAnswerProblem((int)e.Start.Line, "YAML incorrect : " + e.Message)];
        }

        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode root)
        {
            return [new LinuxAnswerProblem(0, "Fichier vide ou sans clé.")];
        }

        if (Child(root, "autoinstall") is { } wrapped)
        {
            if (wrapped is not YamlMappingNode inner)
            {
                return [new LinuxAnswerProblem(Line(wrapped), "« autoinstall » attend une table.")];
            }

            root = inner;
        }

        if (Child(root, "version") is not { } version)
        {
            problems.Add(new LinuxAnswerProblem(0, "« version: 1 » est absent."));
        }
        else if (Value(version) != "1")
        {
            problems.Add(new LinuxAnswerProblem(Line(version), "« version » doit être 1."));
        }

        Check(root, string.Empty, problems);
        if (Child(root, "identity") is null && Child(root, "user-data") is null && image?.Installer != LinuxInstaller.DesktopProvision
            && !Items(Child(root, "interactive-sections")).Any(i => Value(i) is "identity" or "*"))
        {
            problems.Add(new LinuxAnswerProblem(0, "Aucun compte : « identity » ou « user-data » est nécessaire.") { IsError = image is not null });
        }

        if (Child(Child(root, "identity"), "username") is { } user && Value(user) is { Length: > 0 } name && InstallerNames.Problem(name, isSubiquity: true) is { } refusal)
        {
            problems.Add(new LinuxAnswerProblem(Line(user), "identity.username : " + refusal));
        }

        if (image is { Variants.Count: > 0 } && Child(Child(root, "source"), "id") is { } id && image.Variants.All(v => v.Id != Value(id)))
        {
            problems.Add(new LinuxAnswerProblem(Line(id), $"Variante absente de l'image : {Value(id)}."));
        }

        if (Child(Child(root, "storage"), "config") is YamlSequenceNode config)
        {
            CheckActions(config, problems);
        }

        return problems.OrderBy(p => p.Line).ToList();
    }

    private static void Check(YamlMappingNode map, string parent, List<LinuxAnswerProblem> problems)
    {
        foreach (var (keyNode, value) in map.Children)
        {
            var key = Value(keyNode) ?? string.Empty;
            var path = parent + key;
            if (!Keys.TryGetValue(path, out var kind))
            {
                // Les tables qui ne sont pas décrites ici (network, apt, reporting) viennent de netplan et de curtin.
                if (parent.Length == 0 || Keys.Keys.Any(k => k.StartsWith(parent, StringComparison.Ordinal)))
                {
                    problems.Add(new LinuxAnswerProblem(Line(keyNode), $"Clé inconnue : {path.Replace('/', '.')}.") { IsError = Closed.Contains(parent.TrimEnd('/')) });
                }

                continue;
            }

            kind = kind.TrimStart('!');
            var isRight = Value(value) is null or "" or "null" or "~" && value is YamlScalarNode { Style: ScalarStyle.Plain } ? kind is Any or Text : kind switch
            {
                Any => true,
                Text => value is YamlScalarNode,
                Flag => value is YamlScalarNode { Style: ScalarStyle.Plain, Value: "true" or "false" or "yes" or "no" or "on" or "off" or "True" or "False" or "Yes" or "No" },
                Number => int.TryParse(Value(value), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _),
                List => value is YamlSequenceNode,
                Map => value is YamlMappingNode,
                Commands => value is YamlSequenceNode commands && commands.Children.All(c => c is YamlScalarNode || (c is YamlSequenceNode words && words.Children.All(w => w is YamlScalarNode))),
                _ => kind.Split('|').Contains(Value(value), StringComparer.Ordinal),
            };
            if (!isRight)
            {
                problems.Add(new LinuxAnswerProblem(Line(value), $"{path.Replace('/', '.')} : {kind.Replace("|", ", ", StringComparison.Ordinal)} attendu."));
            }
            else if (value is YamlMappingNode child)
            {
                Check(child, path + "/", problems);
            }
        }

        foreach (var (name, _) in Keys.Where(k => k.Value.StartsWith('!') && k.Key.StartsWith(parent, StringComparison.Ordinal) && parent.Length > 0 && !k.Key[parent.Length..].Contains('/', StringComparison.Ordinal)))
        {
            if (Child(map, name[parent.Length..]) is null)
            {
                problems.Add(new LinuxAnswerProblem(Line(map), $"{name.Replace('/', '.')} est absent."));
            }
        }
    }

    private static void CheckActions(YamlSequenceNode config, List<LinuxAnswerProblem> problems)
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in config.Children)
        {
            if (node is not YamlMappingNode action || Value(Child(action, "type")) is not { } type || Value(Child(action, "id")) is not { } id)
            {
                problems.Add(new LinuxAnswerProblem(Line(node), "storage.config : « type » et « id » sont nécessaires."));
                continue;
            }

            if (!Actions.TryGetValue(type, out var needed))
            {
                problems.Add(new LinuxAnswerProblem(Line(node), $"storage.config : type inconnu : {type}."));
                continue;
            }

            foreach (var key in needed.Where(k => Child(action, k) is null))
            {
                problems.Add(new LinuxAnswerProblem(Line(node), $"storage.config : {id} : « {key} » est absent."));
            }

            foreach (var reference in (Value(Child(action, "type")) == "zfs" ? ["pool"] : References).Select(r => Child(action, r)).OfType<YamlNode>().SelectMany(n => n is YamlSequenceNode ? Items(n) : [n]))
            {
                if (Value(reference) is { } name && !known.Contains(name))
                {
                    problems.Add(new LinuxAnswerProblem(Line(reference), $"storage.config : {id} nomme « {name} », absent ou placé après."));
                }
            }

            if (!known.Add(id))
            {
                problems.Add(new LinuxAnswerProblem(Line(node), $"storage.config : « {id} » est donné deux fois."));
            }
        }
    }

    private static YamlNode? Child(YamlNode? node, string key) => node is YamlMappingNode map ? map.Children.FirstOrDefault(c => Value(c.Key) == key).Value : null;

    private static IEnumerable<YamlNode> Items(YamlNode? node) => node is YamlSequenceNode list ? list.Children : [];

    private static string? Value(YamlNode? node) => (node as YamlScalarNode)?.Value;

    private static int Line(YamlNode node) => (int)node.Start.Line;
}
