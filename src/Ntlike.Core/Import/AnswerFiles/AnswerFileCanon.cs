using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Import;

/// <summary>
/// Sens d'un fichier de réponses, sous forme de chemins et de valeurs : l'ordre des éléments sans rang, les numéros des listes, la
/// forme des mots de passe, l'écriture de <c>reg add</c> et les valeurs par défaut documentées par Microsoft n'y comptent pas.
/// </summary>
internal static partial class AnswerFileCanon
{
    /// <summary>Valeurs écrites ou non sans rien changer (documentation Microsoft de chaque réglage).</summary>
    private static readonly Dictionary<string, string> Defaults = new(StringComparer.Ordinal)
    {
        ["WillShowUI"] = "OnError",
        ["AcceptEula"] = "false",
        ["HideEULAPage"] = "false",
        ["HideLocalAccountScreen"] = "false",
        ["HideOEMRegistrationScreen"] = "false",
        ["HideOnlineAccountScreens"] = "false",
        ["HideWirelessSetupInOOBE"] = "false",
        ["PersistAllDeviceInstalls"] = "false",
        ["DoNotCleanUpNonPresentDevices"] = "false",
        ["RequiresUserInput"] = "false",
        ["WillWipeDisk"] = "false",
        ["UnsecureJoin"] = "false",
        ["ComputerName"] = "*",
    };

    /// <summary>Attributs de <c>component</c> que tout composant de Windows porte.</summary>
    private static readonly Dictionary<string, string> ComponentAttributes = new(StringComparer.Ordinal)
    {
        ["publicKeyToken"] = UnattendXml.PublicKeyToken,
        ["language"] = "neutral",
        ["versionScope"] = "nonSxS",
    };

    /// <summary>Attribut que NTLike écrit de lui-même sur tout composant.</summary>
    public static bool IsCommon(XAttribute attribute) => ComponentAttributes.GetValueOrDefault(attribute.Name.LocalName) == attribute.Value;

    private static readonly string[] CommandElements = ["Path", "CommandLine"];

    /// <summary>Chemins et valeurs de tout le fichier.</summary>
    public static SortedDictionary<string, string> Flatten(AnswerFileModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var values = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var component in model.Components)
        {
            Walk(component.Element, Location(component, model.Architecture), values);
        }

        var index = 0;
        foreach (var element in model.RootElements)
        {
            values[$"unattend/{element.Name.LocalName}[{++index}]"] = Compact(element);
        }

        return values;
    }

    /// <summary>Début du chemin d'un composant : <c>passe/composant</c>, suivi de son architecture si ce n'est pas celle du fichier.</summary>
    public static string Location(AnswerFileComponent component, string architecture) =>
        $"{component.Pass}/{component.Name}" + (component.Architecture.Length == 0 || component.Architecture == architecture ? string.Empty : $"|{component.Architecture}");

    /// <summary>Sens d'un élément ou d'un groupe d'éléments de même nom.</summary>
    public static SortedDictionary<string, string> Flatten(IEnumerable<XElement> elements)
    {
        var values = new SortedDictionary<string, string>(StringComparer.Ordinal);
        Group(elements.ToList(), string.Empty, values);
        return values;
    }

    /// <summary>
    /// Vrai si <paramref name="candidate"/> dit la même chose que <paramref name="original"/>. Une description ajoutée à une commande
    /// ne change rien.
    /// </summary>
    public static bool Same(IReadOnlyDictionary<string, string> original, IReadOnlyDictionary<string, string> candidate) =>
        original.All(o => candidate.TryGetValue(o.Key, out var value) && value == o.Value)
        && candidate.Keys.All(k => original.ContainsKey(k) || IsAddedDescription(k));

    public static bool Same(XElement original, XElement candidate) => Same(Flatten([original]), Flatten([candidate]));

    public static bool IsAddedDescription(string path) => path.EndsWith("]/Description", StringComparison.Ordinal);

    /// <summary>Le nom désigne un élément de liste sans clé, dont l'ordre compte.</summary>
    private static bool HasOrder(XElement element) => element.Element(UnattendXml.Ns + "Order") is not null;

    private static void Walk(XElement element, string path, SortedDictionary<string, string> values)
    {
        var isComponent = element.Name.LocalName == "component";
        foreach (var attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.Namespace != UnattendXml.Wcm))
        {
            if (isComponent && (attribute.Name.LocalName is "name" or "processorArchitecture" || IsCommon(attribute)))
            {
                continue;
            }

            values[$"{path}/@{attribute.Name.LocalName}"] = attribute.Value;
        }

        if (Password(element) is { } password)
        {
            if (password.Length > 0)
            {
                values[path] = password;
            }

            return;
        }

        if (!element.HasElements)
        {
            var value = Leaf(element);
            if (value.Length > 0 ? Defaults.GetValueOrDefault(element.Name.LocalName) != value : element.Name.LocalName == "Key" && element.Parent?.Name.LocalName == "ProductKey")
            {
                values[path] = value;
            }

            return;
        }

        foreach (var group in element.Elements().GroupBy(e => e.Name))
        {
            Group(group.ToList(), path + "/", values);
        }
    }

    private static void Group(List<XElement> items, string prefix, SortedDictionary<string, string> values)
    {
        if (items.Count == 0)
        {
            return;
        }

        var name = items[0].Name.LocalName;
        var key = name == "ModifyPartition" ? "PartitionID" : UnattendFragments.KeyOf(name);
        var ordered = items.Any(HasOrder) ? items.OrderBy(i => int.TryParse(Child(i, "Order"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var order) ? order : int.MaxValue) : items.AsEnumerable();
        var index = 0;
        foreach (var item in ordered)
        {
            string path;
            if (key is not null && Child(item, key) is { } id)
            {
                path = $"{prefix}{name}[{key}={id.ToLowerInvariant()}]";
                for (var copy = 2; values.Keys.Any(k => k.StartsWith(path + "/", StringComparison.Ordinal)); copy++)
                {
                    path = $"{prefix}{name}[{key}={id.ToLowerInvariant()}#{copy}]";
                }

                if (name == "ModifyPartition" && item.Elements().All(e => e.Name.LocalName is "Order" or "PartitionID"))
                {
                    continue;
                }
            }
            else
            {
                index++;
                path = HasOrder(item) || IsList(item) ? $"{prefix}{name}[{index}]" : index == 1 ? prefix + name : $"{prefix}{name}[{index}]";
            }

            Walk(WithoutOrder(item), path, values);
        }
    }

    /// <summary>Élément d'une liste connue : il garde un rang même seul.</summary>
    private static bool IsList(XElement item) => item.Name.LocalName is "PathAndCredentials" or "IpAddress";

    private static XElement WithoutOrder(XElement item)
    {
        if (!HasOrder(item))
        {
            return item;
        }

        var copy = new XElement(item);
        copy.Element(UnattendXml.Ns + "Order")!.Remove();
        return copy;
    }

    /// <summary>Mot de passe en clair d'un élément <c>Value</c>/<c>PlainText</c>, précédé d'une marque ; vide sans mot de passe ; null si ce n'en est pas un.</summary>
    private static string? Password(XElement element)
    {
        if (ReadPassword(element) is not { } read)
        {
            return null;
        }

        return read.Length == 0 ? string.Empty : "pw:" + read;
    }

    /// <summary>Mot de passe d'un élément qui porte <c>Value</c> et, s'il est masqué, <c>PlainText=false</c> ; null si la forme est inconnue.</summary>
    public static string? ReadPassword(XElement element) => ReadPassword(element, out _);

    public static string? ReadPassword(XElement element, out bool isHidden)
    {
        isHidden = false;
        if (element.Element(UnattendXml.Ns + "Value") is not { HasElements: false } value
            || !element.Name.LocalName.EndsWith("Password", StringComparison.Ordinal)
            || element.Elements().Any(e => e.Name.LocalName is not ("Value" or "PlainText")))
        {
            return null;
        }

        var plain = Child(element, "PlainText")?.ToLowerInvariant();
        if (value.Value.Length == 0)
        {
            return string.Empty;
        }

        var kind = element.Name.LocalName == "AdministratorPassword" ? UnattendPasswordKind.AdministratorPassword : UnattendPasswordKind.Password;
        if (plain is not ("true" or "1") && UnattendPassword.TryDecode(value.Value.Trim(), kind, out var decoded))
        {
            isHidden = true;
            return decoded;
        }

        // « PlainText=false » sans l'encodage attendu : la valeur n'est pas interprétée.
        return plain is "false" or "0" ? null : value.Value;
    }

    private static string Leaf(XElement element)
    {
        var name = element.Name.LocalName;
        var value = element.Value.Trim();
        if (CommandElements.Contains(name, StringComparer.Ordinal) && element.Parent?.Name.LocalName.EndsWith("Command", StringComparison.Ordinal) == true)
        {
            return Command(value);
        }

        if (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            return value.ToLowerInvariant();
        }

        if (Defaults.GetValueOrDefault(name) == "false")
        {
            return value switch { "0" => "false", "1" => "true", _ => value };
        }

        return name switch
        {
            // Le groupe du Bureau à distance se désigne par sa ressource ou par son nom.
            "Group" when value is "Remote Desktop" or "@FirewallAPI.dll,-28752" => "@FirewallAPI.dll,-28752",
            "TypeID" or "InputLocale" => value.ToLowerInvariant(),
            "Format" or "Type" when element.Parent?.Name.LocalName.EndsWith("Partition", StringComparison.Ordinal) == true => value.ToUpperInvariant(),
            _ => value,
        };
    }

    /// <summary>Commande, avec une seule écriture pour <c>reg add</c> et pour l'activation du compte Administrateur.</summary>
    internal static string Command(string value)
    {
        if (value == UnattendGenerator.FormerEnableAdministratorCommand)
        {
            return UnattendGenerator.EnableAdministratorCommand;
        }

        var words = RegistryWord().Matches(value).Select(m => m.Value.Trim('"')).ToList();
        if (words.Count < 3 || words[0].ToLowerInvariant() is not ("reg" or "reg.exe") || !words[1].Equals("add", StringComparison.OrdinalIgnoreCase) || value.AsSpan().IndexOfAny("&|<>") >= 0)
        {
            return value;
        }

        var key = words[2].Replace("HKEY_LOCAL_MACHINE", "HKLM", StringComparison.OrdinalIgnoreCase).ToUpperInvariant();
        string? name = null, type = null, data = null;
        var force = false;
        for (var i = 3; i < words.Count; i++)
        {
            switch (words[i].ToLowerInvariant())
            {
                case "/f":
                    force = true;
                    break;
                case "/v" when i + 1 < words.Count:
                    name = words[++i];
                    break;
                case "/t" when i + 1 < words.Count:
                    type = words[++i].ToUpperInvariant();
                    break;
                case "/d" when i + 1 < words.Count:
                    data = words[++i];
                    break;
                default:
                    return value;
            }
        }

        if (type == "REG_DWORD" && data is not null && long.TryParse(data.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? data[2..] : data, data.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? NumberStyles.HexNumber : NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            data = number.ToString(CultureInfo.InvariantCulture);
        }

        return $"reg add {key} /v {name} /t {type} /d {data}{(force ? " /f" : string.Empty)}";
    }

    private static string? Child(XElement element, string name) =>
        ((string?)element.Element(UnattendXml.Ns + name))?.Trim() is { Length: > 0 } value ? value : null;

    private static string Compact(XElement element)
    {
        var copy = new XElement(element);
        copy.DescendantsAndSelf().Attributes().Where(a => a.IsNamespaceDeclaration).Remove();
        foreach (var data in copy.DescendantNodes().OfType<XCData>().ToList())
        {
            data.ReplaceWith(new XText(data.Value));
        }

        return copy.ToString(SaveOptions.DisableFormatting).ReplaceLineEndings("\n");
    }

    [GeneratedRegex("\"[^\"]*\"|\\S+", RegexOptions.CultureInvariant)]
    private static partial Regex RegistryWord();
}
