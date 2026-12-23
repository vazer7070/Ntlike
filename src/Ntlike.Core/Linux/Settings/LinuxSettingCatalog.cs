using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Linux.Settings;

/// <summary>Réglage prêt à l'emploi du catalogue Linux.</summary>
public sealed class LinuxSetting : CatalogEntry
{
    /// <summary>Coché par « Recommandés ».</summary>
    public bool Recommended { get; set; }

    /// <summary>Valeur à choisir ; null pour un réglage à cocher.</summary>
    public LinuxSettingInput? Input { get; set; }

    /// <summary>Ce que le réglage écrit ; chaque opération choisit les systèmes qu'elle concerne.</summary>
    public List<LinuxSettingOperation> Operations { get; set; } = new();

    /// <summary>Distributions concernées (<c>debian</c>, <c>ubuntu</c>, <c>fedora</c>, <c>rhel</c>, <c>suse</c>, <c>arch</c>) ; vide = toutes.</summary>
    public IReadOnlyList<string> Families => Union(o => o.Families);

    /// <summary>Bureaux concernés (<c>gnome</c>, <c>kde</c>…) ; vide = tous, ou sans bureau.</summary>
    public IReadOnlyList<string> Desktops => Union(o => o.Desktops);

    /// <summary>Vrai si une opération au moins vise cette distribution.</summary>
    public bool Concerns(IReadOnlyCollection<string> families) =>
        families.Count == 0 || Operations.Any(o => o.Families.Count == 0 || o.Families.Any(families.Contains));

    private List<string> Union(Func<LinuxSettingOperation, List<string>> names)
    {
        var operations = Operations.Where(o => o.Op != LinuxSettingOperationKind.Package).ToList();
        return operations.Any(o => names(o).Count == 0) ? [] : operations.SelectMany(names).Distinct(StringComparer.Ordinal).ToList();
    }
}

/// <summary>Nature de la valeur d'un réglage.</summary>
public enum LinuxSettingInputType
{
    Integer,

    Text,

    /// <summary>Une des valeurs de <see cref="LinuxSettingInput.Choices"/>.</summary>
    Choice,

    /// <summary>Plusieurs textes, séparés par des virgules.</summary>
    List,
}

/// <summary>Valeur attendue par un réglage.</summary>
public sealed class LinuxSettingInput
{
    public LinuxSettingInputType Type { get; set; }

    /// <summary>Valeur employée quand le preset n'en donne pas.</summary>
    public string? Default { get; set; }

    /// <summary>Exemple montré dans le champ.</summary>
    public string? Example { get; set; }

    public int? Min { get; set; }

    public int? Max { get; set; }

    /// <summary>Unité affichée (« jours »).</summary>
    public string? Unit { get; set; }

    /// <summary>Forme attendue, en expression régulière.</summary>
    public string? Pattern { get; set; }

    public List<LinuxSettingChoice> Choices { get; set; } = new();
}

/// <summary>Valeur proposée.</summary>
public sealed class LinuxSettingChoice
{
    public string Value { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;
}

/// <summary>Nature d'une opération.</summary>
public enum LinuxSettingOperationKind
{
    /// <summary>Valeur par défaut de GNOME, Cinnamon, MATE ou Budgie.</summary>
    Dconf,

    /// <summary>Clé d'un fichier à sections.</summary>
    Ini,

    /// <summary>Clé d'un fichier sans section.</summary>
    KeyValue,

    /// <summary>Paramètre du noyau en marche.</summary>
    Sysctl,

    /// <summary>État d'une unité systemd.</summary>
    Unit,

    /// <summary>Fichier entier.</summary>
    File,

    /// <summary>Valeur d'un fichier JSON.</summary>
    Json,

    /// <summary>Valeur par défaut de Xfce.</summary>
    Xfconf,

    /// <summary>Paramètre donné au noyau par le chargeur de démarrage.</summary>
    KernelArgument,

    /// <summary>Variable de GRUB.</summary>
    Grub,

    /// <summary>Paquets nécessaires.</summary>
    Package,

    /// <summary>Droits d'un fichier.</summary>
    Mode,

    /// <summary>Lien symbolique.</summary>
    Link,

    /// <summary>Commande.</summary>
    Command,
}

/// <summary>Écriture d'une clé et de sa valeur.</summary>
public enum LinuxKeyFormat
{
    /// <summary><c>CLÉ=valeur</c></summary>
    Plain,

    /// <summary><c>CLÉ="valeur"</c></summary>
    Shell,

    /// <summary><c>clé = valeur</c></summary>
    Spaced,

    /// <summary><c>clé valeur</c></summary>
    Space,

    /// <summary><c>clé: valeur</c></summary>
    Colon,

    /// <summary><c>Clé "valeur";</c></summary>
    Apt,
}

/// <summary>Opération d'un réglage. <c>{}</c> est remplacé par la valeur choisie, <c>{/60}</c> par son soixantième.</summary>
public sealed class LinuxSettingOperation
{
    public LinuxSettingOperationKind Op { get; set; }

    /// <summary>Distributions concernées ; vide = toutes.</summary>
    public List<string> Families { get; set; } = new();

    /// <summary>Bureaux concernés ; vide = tous.</summary>
    public List<string> Desktops { get; set; } = new();

    /// <summary>Élément du système sans lequel l'opération n'a pas de sens.</summary>
    public string? Exists { get; set; }

    /// <summary>Élément dont la présence l'écarte.</summary>
    public string? Missing { get; set; }

    public string? File { get; set; }

    public string? Section { get; set; }

    public string? Key { get; set; }

    /// <summary>Valeur : texte, ou n'importe quelle valeur JSON pour <see cref="LinuxSettingOperationKind.Json"/>.</summary>
    public JsonNode? Value { get; set; }

    public LinuxKeyFormat Format { get; set; }

    /// <summary>Schéma GSettings qui déclare la clé.</summary>
    public string? Schema { get; set; }

    public string? Path { get; set; }

    /// <summary><c>greeter</c> pour l'écran de connexion de GNOME.</summary>
    public string? Db { get; set; }

    /// <summary>L'utilisateur ne peut pas changer la valeur.</summary>
    public bool Lock { get; set; }

    /// <summary>La valeur s'ajoute à une liste.</summary>
    public bool Append { get; set; }

    /// <summary>Unité systemd.</summary>
    public string? Name { get; set; }

    /// <summary><c>enabled</c>, <c>disabled</c> ou <c>masked</c>.</summary>
    public string? State { get; set; }

    /// <summary><c>user</c> pour une unité des sessions.</summary>
    public string? Scope { get; set; }

    public string? Content { get; set; }

    public string? Mode { get; set; }

    /// <summary>Emplacement dans un fichier JSON (<c>/policies/Homepage/URL</c>).</summary>
    public string? Pointer { get; set; }

    public string? Channel { get; set; }

    public string? Property { get; set; }

    public string? Type { get; set; }

    /// <summary>Paramètre du noyau ajouté.</summary>
    public string? Add { get; set; }

    /// <summary>Paramètre du noyau retiré.</summary>
    public string? Remove { get; set; }

    /// <summary>Paquets ajoutés s'ils manquent.</summary>
    public List<string> Install { get; set; } = new();

    public string? Target { get; set; }

    /// <summary>Commande bash.</summary>
    public string? Run { get; set; }

    /// <summary>La commande attend le premier démarrage.</summary>
    public bool FirstBoot { get; set; }

    /// <summary>La commande a besoin d'Internet.</summary>
    public bool Network { get; set; }

    /// <summary>Texte de <see cref="Value"/>.</summary>
    internal string? Text => Value is null ? null : Value.GetValueKind() == JsonValueKind.String ? Value.GetValue<string>() : Value.ToJsonString();
}

/// <summary>Réglage et sa valeur, tels que <c>linux.settings.apply</c> les écrit : <c>identifiant</c> ou <c>identifiant=valeur</c>.</summary>
public readonly record struct LinuxSettingChoiceText(string Id, string? Value)
{
    public static LinuxSettingChoiceText Parse(string? text)
    {
        var item = text?.Trim() ?? string.Empty;
        var split = item.IndexOf('=', StringComparison.Ordinal);
        return split < 0 ? new(item, null) : new(item[..split].Trim(), item[(split + 1)..]);
    }

    public override string ToString() => Value is null ? Id : $"{Id}={Value}";
}

/// <summary>Catalogue des réglages Linux (<c>Catalog/Linux/settings.json</c>). Les identifiants sont stables.</summary>
public sealed class LinuxSettingCatalog
{
    public const string FileName = "Linux.settings.json";

    private static readonly Lazy<LinuxSettingCatalog> DefaultCatalog = new(() => FromJson(EmbeddedCatalog.ReadText(FileName)));

    private readonly Dictionary<string, LinuxSetting> _byId;

    /// <exception cref="InvalidDataException">Le catalogue est invalide.</exception>
    public LinuxSettingCatalog(IReadOnlyList<LinuxSetting> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var problems = Validate(settings);
        if (problems.Count > 0)
        {
            throw new InvalidDataException("Catalogue des réglages Linux invalide :\n" + string.Join('\n', problems));
        }

        Settings = settings;
        Categories = settings.Select(s => s.Category!).Distinct(StringComparer.Ordinal).ToList();
        _byId = settings.ToDictionary(s => s.Id, StringComparer.Ordinal);
    }

    public static LinuxSettingCatalog Default => DefaultCatalog.Value;

    /// <summary>Réglages, dans l'ordre du fichier.</summary>
    public IReadOnlyList<LinuxSetting> Settings { get; }

    public IReadOnlyList<string> Categories { get; }

    public LinuxSetting? Find(string? id) => id is null ? null : _byId.GetValueOrDefault(id);

    public static LinuxSettingCatalog FromJson(string json) => new(NtlikeJson.Deserialize<Document>(json)?.Settings ?? []);

    /// <summary>Distributions, au sens du catalogue, d'une image ; vide si elle est inconnue.</summary>
    public static IReadOnlyList<string> FamiliesOf(LinuxImageInfo? image) => image is null ? [] : image.Family switch
    {
        LinuxFamily.Debian when image.Distribution == "debian" => ["debian"],
        LinuxFamily.Debian => ["ubuntu", "debian"],
        LinuxFamily.RedHat => image.Distribution == "fedora" ? ["fedora"] : ["rhel"],
        LinuxFamily.Suse => ["suse"],
        LinuxFamily.Arch => ["arch"],
        _ => [],
    };

    /// <summary>Valeur employée : celle du preset, sinon celle du catalogue ; null si aucune des deux.</summary>
    public static string? Value(LinuxSetting setting, string? value)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return setting.Input is not { } input ? null : value is { Length: > 0 } ? value : input.Default;
    }

    /// <summary>Raison pour laquelle une valeur est impossible, ou null.</summary>
    public static string? Problem(LinuxSetting setting, string? value)
    {
        ArgumentNullException.ThrowIfNull(setting);
        if (setting.Input is not { } input)
        {
            return null;
        }

        if (value is null)
        {
            // L'exemple n'est jamais employé : un proxy ou un compte inventé casserait l'image.
            return $"à indiquer (exemple : {input.Example})";
        }

        return input.Type switch
        {
            LinuxSettingInputType.Integer when !int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _) => "un nombre entier est attendu",
            _ when input.Pattern is { } pattern && !Items(input, value).All(v => Regex.IsMatch(v, pattern, RegexOptions.CultureInvariant)) => "forme inattendue" + (input.Example is { } example ? $" (exemple : {example})" : string.Empty),
            LinuxSettingInputType.Text when input.Pattern is not null || !value.Contains('\0', StringComparison.Ordinal) => null,
            LinuxSettingInputType.Text => "caractère interdit",
            _ when value.AsSpan().IndexOfAny("\r\n\0'\"\\") >= 0 => "caractère interdit",
            _ => null,
        };
    }

    /// <summary>Éléments d'une liste, ou la valeur seule.</summary>
    internal static IReadOnlyList<string> Items(LinuxSettingInput input, string value) => input.Type == LinuxSettingInputType.List
        ? value.Split([',', ' ', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        : [value];

    private static List<string> Validate(IReadOnlyList<LinuxSetting> settings)
    {
        var problems = new List<string>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var setting in settings)
        {
            if (!Regex.IsMatch(setting.Id, "^[a-z0-9-]+(\\.[a-z0-9-]+)+$") || !ids.Add(setting.Id))
            {
                problems.Add($"{setting.Id} : identifiant impossible ou en double");
            }

            if (setting.Name.Length == 0 || string.IsNullOrEmpty(setting.Category) || setting.Operations.Count == 0)
            {
                problems.Add($"{setting.Id} : nom, catégorie ou opérations manquants");
            }

            problems.AddRange(setting.Operations.Where(o => !IsComplete(o)).Select(o => $"{setting.Id} : opération {o.Op} incomplète"));
            if (setting.Input is { } input && Problem(setting, input.Default ?? input.Example) is { } problem)
            {
                problems.Add($"{setting.Id} : valeur par défaut « {input.Default ?? input.Example} », {problem}");
            }
        }

        return problems;
    }

    private static bool IsComplete(LinuxSettingOperation o) => o.Op switch
    {
        LinuxSettingOperationKind.Dconf => o is { Schema: not null, Path: ['/', .., '/'], Key: not null, Value: not null },
        LinuxSettingOperationKind.Ini => o is { File: ['/', ..], Section: not null, Key: not null, Value: not null },
        LinuxSettingOperationKind.KeyValue => o is { File: ['/', ..], Key: not null, Value: not null },
        LinuxSettingOperationKind.Sysctl or LinuxSettingOperationKind.Grub => o is { Key: not null, Value: not null },
        LinuxSettingOperationKind.Unit => o is { Name: not null, State: "enabled" or "disabled" or "masked" },
        LinuxSettingOperationKind.File => o is { Path: ['/', ..], Content: not null },
        LinuxSettingOperationKind.Json => o is { File: ['/', ..], Pointer: ['/', ..], Value: not null },
        LinuxSettingOperationKind.Xfconf => o is { Channel: not null, Property: ['/', ..], Type: not null, Value: not null },
        LinuxSettingOperationKind.KernelArgument => o.Add is null != o.Remove is null,
        LinuxSettingOperationKind.Package => o.Install.Count > 0,
        LinuxSettingOperationKind.Mode => o is { Path: ['/', ..], Mode: not null },
        LinuxSettingOperationKind.Link => o is { Path: ['/', ..], Target: not null },
        _ => o.Run is not null,
    };

    private sealed record Document(List<LinuxSetting> Settings);
}
