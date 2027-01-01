using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Tests.TestSupport;

/// <summary>Ce qu'un Windows dit d'une valeur de registre que NTLike écrit.</summary>
internal enum PolicyVerdict
{
    /// <summary>Une stratégie écrit cette valeur, ce type et cette donnée.</summary>
    Known,

    /// <summary>Aucune stratégie de ce Windows n'écrit cette valeur.</summary>
    Unknown,

    /// <summary>La valeur existe, sous l'autre ruche, ou la donnée est celle que Windows supprime d'habitude.</summary>
    Doubtful,

    /// <summary>Une stratégie écrit cette valeur, mais d'un autre type ou avec d'autres données.</summary>
    Wrong,
}

/// <summary>Une valeur qu'une stratégie écrit : une donnée précise, un intervalle, ou n'importe quel texte.</summary>
internal sealed record PolicyValue(string File, string Policy, string Key, string Name, RegistryValueType Type)
{
    public string? Data { get; init; }

    public (ulong Least, ulong Most)? Range { get; init; }

    public bool Accepts(RegistryOperation operation) => operation.Type == Type
        && (Data is not null ? Same(Data, operation.Data ?? string.Empty) : Range is not { } range || (Number(operation.Data) is { } number && number >= range.Least && number <= range.Most));

    public string Expected => $"{Type} {Data ?? (Range is { } r ? $"{r.Least} à {r.Most}" : "libre")}";

    private bool Same(string expected, string actual) =>
        Type is RegistryValueType.DWord or RegistryValueType.QWord ? Number(expected) == Number(actual) : expected == actual;

    internal static ulong? Number(string? text) =>
        text is not null && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ulong.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hexadecimal) ? hexadecimal : null
            : ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
}

/// <summary>Stratégies d'un Windows, lues dans ses fichiers ADMX (<c>%windir%\PolicyDefinitions</c>).</summary>
internal sealed class PolicyDefinitions
{
    private const string AnyName = "*";

    private readonly ILookup<string, PolicyValue> _values;

    private PolicyDefinitions(IEnumerable<PolicyValue> values) => _values = values.ToLookup(v => v.Key + "\\" + v.Name, StringComparer.OrdinalIgnoreCase);

    public int Count => _values.Count;

    public static PolicyDefinitions Read(string folder) =>
        new(Directory.GetFiles(folder, "*.admx").Order(StringComparer.OrdinalIgnoreCase).SelectMany(f => Parse(Path.GetFileName(f), XDocument.Load(f))));

    public static PolicyDefinitions Of(string file, string xml) => new(Parse(file, XDocument.Parse(xml)));

    /// <returns>Le verdict, et ce que Windows attend quand la valeur est fausse ou douteuse.</returns>
    public (PolicyVerdict Verdict, string Detail) Compare(RegistryOperation operation)
    {
        var known = Find(operation.Key, operation.Name);
        if (known.Count == 0)
        {
            var other = operation.Key.StartsWith("HKLM", StringComparison.OrdinalIgnoreCase) ? "HKCU" + operation.Key[4..] : "HKLM" + operation.Key[4..];
            return Find(other, operation.Name) is [var elsewhere, ..] ? (PolicyVerdict.Doubtful, $"{elsewhere.File}, {elsewhere.Policy} : seulement {other[..4]}") : (PolicyVerdict.Unknown, string.Empty);
        }

        if (known.FirstOrDefault(v => v.Accepts(operation)) is { } same)
        {
            return (PolicyVerdict.Known, $"{same.File}, {same.Policy}");
        }

        var expected = $"{known[0].File}, {known[0].Policy} : {string.Join(" ou ", known.Select(v => v.Expected).Distinct())}";
        // 0 au lieu d'une valeur absente : la stratégie est désactivée dans les deux cas.
        return known.Any(v => v.Type == operation.Type) && PolicyValue.Number(operation.Data) == 0 ? (PolicyVerdict.Doubtful, expected) : (PolicyVerdict.Wrong, expected);
    }

    /// <summary>Les valeurs dont la stratégie, la clé ou le nom contient le motif : à lire avant d'ajouter un réglage.</summary>
    public IEnumerable<string> Search(string pattern) =>
        from values in _values
        from policy in values.GroupBy(v => (v.File, v.Policy))
        where Regex.IsMatch($"{policy.Key.Policy} {values.Key}", pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
        let expected = policy.Select(v => v.Expected).Distinct().ToList()
        select $"{policy.Key.File}, {policy.Key.Policy} : {values.Key} = {string.Join(" ou ", expected.Count > 6 ? [.. expected.Take(3), "…", expected[^1]] : expected)}";

    private List<PolicyValue> Find(string key, string? name) => [.. _values[key + "\\" + name], .. _values[key + "\\" + AnyName]];

    private static IEnumerable<PolicyValue> Parse(string file, XDocument document)
    {
        foreach (var policy in Descendants(document.Root!, "policy"))
        {
            var key = Text(policy, "key") ?? string.Empty;
            foreach (var hive in Text(policy, "class") switch { "Machine" => new[] { "HKLM" }, "User" => ["HKCU"], _ => ["HKLM", "HKCU"] })
            {
                foreach (var value in ValuesOf(policy, key))
                {
                    yield return value with { File = file, Policy = Text(policy, "name") ?? string.Empty, Key = $@"{hive}\{value.Key}" };
                }
            }
        }
    }

    private static IEnumerable<PolicyValue> ValuesOf(XElement policy, string key)
    {
        if (Text(policy, "valueName") is { Length: > 0 } name)
        {
            yield return Exact(Child(policy, "enabledValue"), key, name) ?? Number(key, name, "1");
            if (Exact(Child(policy, "disabledValue"), key, name) is { } disabled)
            {
                yield return disabled;
            }
        }

        foreach (var value in Lists(policy, key, "enabledList", "disabledList"))
        {
            yield return value;
        }

        foreach (var element in Child(policy, "elements")?.Elements() ?? [])
        {
            var elementKey = Text(element, "key") ?? key;
            var elementName = Text(element, "valueName") ?? string.Empty;
            var expands = Text(element, "expandable") is "true" or "1";
            switch (element.Name.LocalName)
            {
                case "enum":
                    foreach (var item in element.Elements().Where(e => e.Name.LocalName == "item"))
                    {
                        if (Exact(Child(item, "value"), elementKey, elementName) is { } value)
                        {
                            yield return value;
                        }

                        foreach (var other in Lists(item, elementKey, "valueList"))
                        {
                            yield return other;
                        }
                    }

                    break;
                case "boolean":
                    yield return Exact(Child(element, "trueValue"), elementKey, elementName) ?? Number(elementKey, elementName, "1");
                    if (Exact(Child(element, "falseValue"), elementKey, elementName) is { } no)
                    {
                        yield return no;
                    }

                    foreach (var other in Lists(element, elementKey, "trueList", "falseList"))
                    {
                        yield return other;
                    }

                    break;
                case "decimal" or "longDecimal":
                    var least = PolicyValue.Number(Text(element, "minValue")) ?? 0;
                    var most = PolicyValue.Number(Text(element, "maxValue")) ?? 9999;
                    yield return Text(element, "storeAsText") is "true" or "1"
                        ? new PolicyValue(string.Empty, string.Empty, elementKey, elementName, RegistryValueType.String)
                        : new PolicyValue(string.Empty, string.Empty, elementKey, elementName, element.Name.LocalName == "decimal" ? RegistryValueType.DWord : RegistryValueType.QWord) { Range = (least, most) };
                    break;
                case "text":
                    yield return new PolicyValue(string.Empty, string.Empty, elementKey, elementName, expands ? RegistryValueType.ExpandString : RegistryValueType.String);
                    break;
                case "multiText":
                    yield return new PolicyValue(string.Empty, string.Empty, elementKey, elementName, RegistryValueType.MultiString);
                    break;
                case "list":
                    yield return new PolicyValue(string.Empty, string.Empty, elementKey, AnyName, expands ? RegistryValueType.ExpandString : RegistryValueType.String);
                    break;
            }
        }
    }

    private static IEnumerable<PolicyValue> Lists(XElement parent, string key, params string[] names) =>
        from list in parent.Elements()
        where names.Contains(list.Name.LocalName)
        from item in list.Elements()
        let value = Exact(Child(item, "value"), Text(item, "key") ?? Text(list, "defaultKey") ?? key, Text(item, "valueName") ?? string.Empty)
        where value is not null
        select value;

    private static PolicyValue Number(string key, string name, string data) => new(string.Empty, string.Empty, key, name, RegistryValueType.DWord) { Data = data };

    /// <returns>Null quand la stratégie supprime la valeur.</returns>
    private static PolicyValue? Exact(XElement? holder, string key, string name) => holder?.Elements().FirstOrDefault() is not { } value ? null : value.Name.LocalName switch
    {
        "decimal" => Number(key, name, Text(value, "value") ?? "0"),
        "longDecimal" => Number(key, name, Text(value, "value") ?? "0") with { Type = RegistryValueType.QWord },
        "string" => new PolicyValue(string.Empty, string.Empty, key, name, RegistryValueType.String) { Data = value.Value },
        _ => null,
    };

    private static IEnumerable<XElement> Descendants(XElement root, string name) => root.Descendants().Where(e => e.Name.LocalName == name);

    private static XElement? Child(XElement parent, string name) => parent.Elements().FirstOrDefault(e => e.Name.LocalName == name);

    private static string? Text(XElement element, string attribute) => (string?)element.Attribute(attribute);
}
