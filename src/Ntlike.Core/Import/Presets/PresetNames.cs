using System.Collections.Frozen;
using System.Text.RegularExpressions;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Import;

/// <summary>Réglage d'un preset.</summary>
/// <param name="Path">Chemin, <c>[]</c> à la place du numéro d'un élément de liste.</param>
/// <param name="Name">Nom seul compréhensible.</param>
/// <param name="Label">Texte écrit à côté du champ sur la page.</param>
public sealed record PresetSetting(string Path, string Name, string Label);

/// <summary>
/// Nom de chaque réglage d'un preset et texte de chacune de ses valeurs, tels que les pages les montrent
/// (<c>PresetNames.txt</c>). Les parties ont le leur dans <see cref="PresetParts"/>.
/// </summary>
public static partial class PresetNames
{
    internal const string Resource = "Ntlike.Core.PresetNames.txt";

    private static readonly Lazy<Table> Loaded = new(Read);

    internal static Table All => Loaded.Value;

    /// <summary>
    /// Nom d'un réglage : <c>unattend.timeZone</c> donne « Fuseau horaire ». Une liste a son nom au pluriel, un de ses éléments
    /// (<c>commands[2]</c>) au singulier. Le chemin lui-même s'il est inconnu.
    /// </summary>
    public static string Of(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var bracket = path.EndsWith(']') ? path.LastIndexOf('[') : -1;
        if (bracket < 0)
        {
            return Find(path)?.Name ?? path;
        }

        return Find(path[..bracket]) is { } list ? list.ElementName(int.TryParse(path[(bracket + 1)..^1], out var index) ? index : 0) : path;
    }

    /// <summary>
    /// Tous les réglages, dans l'ordre des pages, sans ceux qui décrivent le preset. Le réglage d'un élément de liste porte le nom de
    /// l'élément : « Compte : mot de passe » (<c>unattend.localAccounts[].password</c>).
    /// </summary>
    public static IReadOnlyList<PresetSetting> Settings => AllSettings.Value;

    private static readonly Lazy<IReadOnlyList<PresetSetting>> AllSettings = new(() => All.Entries.Values
        .OrderBy(e => e.Order)
        .Where(e => !PresetParts.IsHeader(e.Path))
        .Select(e =>
        {
            var bracket = e.Path.LastIndexOf("[].", StringComparison.Ordinal);
            var list = bracket < 0 ? null : All.Entries.GetValueOrDefault(e.Path[..bracket]);
            return new PresetSetting(e.Path, list is null ? e.Name : $"{(list.One ?? list.Name).Replace(" #", string.Empty, StringComparison.Ordinal)} : {Lower(e.Name)}", e.Text);
        })
        .ToList());

    /// <summary>Texte d'une valeur sur la page, ou null si elle n'en a pas.</summary>
    public static string? Of(Enum value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var names = value.ToString().Split(", ").Select(n => All.Values.GetValueOrDefault($"{value.GetType().Name}.{n}")).ToList();
        return names.Contains(null) ? null : string.Join(", ", names);
    }

    /// <summary>Textes des choix d'un réglage ; vide s'il ne propose pas de choix nommés.</summary>
    /// <param name="path">Chemin, avec ou sans le numéro des éléments.</param>
    public static IReadOnlyList<string> Choices(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var template = Template(path);
        var type = PresetContract.ResolveType(template.Replace("[]", "[0]", StringComparison.Ordinal)) ?? typeof(string);
        type = PresetContract.TypeInfo(type).ElementType ?? Nullable.GetUnderlyingType(type) ?? type;
        var named = type.IsEnum ? Enum.GetNames(type).Select(n => All.Values.GetValueOrDefault($"{type.Name}.{n}")).OfType<string>() : [];
        return [.. named.Concat(OwnValues.Value[template]).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Valeurs propres à un réglage, sans les nombres ni les oui et non.</summary>
    private static readonly Lazy<ILookup<string, string>> OwnValues = new(() => All.Values
        .Select(v => (Key: v.Key.Split('=', 2), Text: v.Value))
        .Where(v => v.Key.Length == 2 && !bool.TryParse(v.Key[1], out _) && !v.Key[1].All(char.IsAsciiDigit))
        .ToLookup(v => v.Key[0], v => v.Text, StringComparer.Ordinal));

    /// <summary>Range des réglages dans l'ordre des pages ; ceux d'une même liste gardent le leur.</summary>
    /// <param name="settings">Réglages.</param>
    /// <param name="path">Chemin de chacun.</param>
    public static IReadOnlyList<T> InPageOrder<T>(IEnumerable<T> settings, Func<T, string> path) => settings.OrderBy(s => OrderOf(path(s))).ToList();

    internal static Entry? Find(string path) => All.Entries.GetValueOrDefault(Template(path));

    /// <summary>Chemin sans le numéro des éléments : <c>commands[2].name</c> donne <c>commands[].name</c>.</summary>
    internal static string Template(string path) => Index().Replace(path, "[]");

    /// <summary>« Bureau à distance » donne « bureau à distance » ; un sigle et un nom propre restent tels quels.</summary>
    internal static string Lower(string name) => name.Length > 1 && char.IsUpper(name[0]) && !char.IsUpper(name[1]) && !ProperNoun().IsMatch(name) ? char.ToLowerInvariant(name[0]) + name[1..] : name;

    private static int OrderOf(string path)
    {
        var bracket = path.IndexOf('[', StringComparison.Ordinal);
        return Find(bracket < 0 ? path : path[..bracket])?.Order ?? int.MaxValue;
    }

    private static Table Read()
    {
        using var stream = typeof(PresetNames).Assembly.GetManifestResourceStream(Resource) ?? throw new InvalidOperationException(Resource);
        using var reader = new StreamReader(stream);
        return Table.Parse(reader.ReadToEnd());
    }

    [GeneratedRegex(@"\[\d+\]", RegexOptions.CultureInvariant)]
    private static partial Regex Index();

    [GeneratedRegex(@"^(Windows|Microsoft|WinPE|WinRE|BitLocker|Ansible|Kerberos|Active Directory|Hyper-V)\b", RegexOptions.CultureInvariant)]
    private static partial Regex ProperNoun();

    [GeneratedRegex(@"^(?<name>.+) \((?<unit>Mo|Go|minutes|secondes)\)$", RegexOptions.CultureInvariant)]
    private static partial Regex WithUnit();

    /// <summary>Un réglage de la table.</summary>
    /// <param name="Path">Chemin, <c>[]</c> à la place du numéro d'un élément.</param>
    /// <param name="Order">Place dans les pages.</param>
    /// <param name="Text">Nom tel que la page l'écrit, unité comprise.</param>
    /// <param name="One">Liste : nom d'un élément ; <c>#</c> tient la place de son numéro.</param>
    /// <param name="Changes">Liste de retraits : nom de plusieurs changements (« Retraits »).</param>
    /// <param name="Change">Nom d'un seul (« Retrait »).</param>
    internal sealed record Entry(string Path, int Order, string Text, string? One, string? Changes, string? Change)
    {
        /// <summary>Nom sans unité : elle accompagne la valeur.</summary>
        public string Name { get; } = WithUnit().Match(Text) is { Success: true } match ? match.Groups["name"].Value : Text;

        /// <summary>« Mo », « Go », « min », « s », ou null.</summary>
        public string? Unit { get; } = WithUnit().Match(Text).Groups["unit"].Value switch
        {
            "" => null,
            "minutes" => "min",
            "secondes" => "s",
            var unit => unit,
        };

        /// <summary>Ses éléments se reconnaissent à leur rang.</summary>
        public bool IsNumbered => One?.Contains('#', StringComparison.Ordinal) == true;

        public string ElementName(int index) => (One ?? Name).Replace("#", (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    /// <param name="Entries">Réglages, par chemin.</param>
    /// <param name="Values">Texte des valeurs : <c>ComputerNameMode.Random</c>, ou <c>chemin=valeur</c> pour un seul réglage.</param>
    internal sealed record Table(FrozenDictionary<string, Entry> Entries, FrozenDictionary<string, string> Values)
    {
        public static Table Parse(string text)
        {
            var (entries, values) = (new Dictionary<string, Entry>(StringComparer.Ordinal), new Dictionary<string, string>(StringComparer.Ordinal));
            var section = string.Empty;
            foreach (var line in text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0 && !l.StartsWith("# ", StringComparison.Ordinal)))
            {
                if (line[0] == '[' && line[^1] == ']')
                {
                    section = line[1..^1];
                    continue;
                }

                var split = line.IndexOf(" = ", StringComparison.Ordinal);
                if (split < 0)
                {
                    throw new InvalidDataException($"{Resource} : « {line} ».");
                }

                var (key, value) = (line[..split], line[(split + 3)..]);
                if (section.StartsWith('='))
                {
                    values.Add($"{section[1..]}.{key}", value);
                    continue;
                }

                var path = section == PresetParts.HeaderId ? key : key == "." ? section : key.StartsWith('[') ? section + key : $"{section}.{key}";
                if (path.Contains('=', StringComparison.Ordinal))
                {
                    values.Add(path, value);
                    continue;
                }

                var names = value.Split(" | ");
                entries.Add(path, new Entry(path, entries.Count, names[0], names.ElementAtOrDefault(1), names.ElementAtOrDefault(2), names.ElementAtOrDefault(3)));
            }

            return new Table(entries.ToFrozenDictionary(StringComparer.Ordinal), values.ToFrozenDictionary(StringComparer.Ordinal));
        }
    }
}
