using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Imaging;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Drivers.Hardware;

/// <summary>Résultat de l'import d'un fichier de matériel.</summary>
/// <param name="Computers">Ordinateurs lus ; vide si le fichier n'est pas reconnu.</param>
/// <param name="Format">Format reconnu (« pnputil », « NTLike »…) ; null s'il ne l'est pas.</param>
/// <param name="Notes">Ce qui manque ou n'est pas certain, une phrase chacun.</param>
public sealed record HardwareImport(IReadOnlyList<HardwareComputer> Computers, string? Format, IReadOnlyList<string> Notes);

/// <summary>
/// Lit une liste de matériel : fichier de NTLike, <c>pnputil /enum-devices</c> (texte de n'importe quelle langue, XML, CSV), <c>Get-PnpDevice</c>
/// exporté en CSV ou en JSON, rapport <c>.nfo</c> de msinfo32, et tout XML où des identifiants se reconnaissent (NTLite).
/// </summary>
public static partial class HardwareImporter
{
    internal const string DerivedNote = "Identifiants déduits de l'instance de chaque périphérique : ceux de classe manquent.";

    private const string NoModelNote = "Constructeur et modèle absents du fichier.";

    /// <summary>Lit le contenu d'un fichier.</summary>
    /// <param name="content">Octets du fichier (UTF-8, UTF-16 ou ANSI).</param>
    /// <param name="fileName">Nom du fichier, qui nomme l'ordinateur à défaut de mieux.</param>
    public static HardwareImport Read(byte[] content, string fileName)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(fileName);
        var text = Decode(content).TrimStart('\uFEFF');
        var name = NameOf(fileName);
        var start = text.TrimStart();
        try
        {
            var import = start.StartsWith('{') || start.StartsWith('[') ? FromJson(start, name)
                : start.StartsWith('<') ? FromXml(start, name)
                : Csv(start) is { } table ? FromRows(table, "CSV", name)
                : FromText(text, name);
            return import ?? Unknown();
        }
        catch (Exception ex) when (ex is JsonException or XmlException or FormatException or InvalidOperationException or NotSupportedException)
        {
            return Unknown();
        }
    }

    /// <summary>
    /// Texte d'un relevé. Sans marque ni UTF-8, l'invite de commandes a écrit dans sa page de code : ses accents tombent là où Windows-1252 n'a presque
    /// que de la ponctuation.
    /// </summary>
    private static string Decode(byte[] content)
    {
        var text = InfParser.Decode(content);
        if (Array.TrueForAll(content, b => b < 0x80) || !Encoding.Latin1.GetBytes(text).AsSpan().SequenceEqual(content))
        {
            return text;
        }

        var codePage = content.Count(b => b is >= 0x80 and < 0xA0) >= content.Count(b => b >= 0xC0) ? 850 : 1252;
        return (CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Encoding.Latin1).GetString(content);
    }

    private static HardwareImport Unknown() => new([], null, ["Format non reconnu."]);

    /// <summary>Nom du fichier sans ses extensions.</summary>
    private static string NameOf(string fileName)
    {
        var name = fileName[(fileName.LastIndexOfAny(['\\', '/']) + 1)..];
        var dot = name.IndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }

    private static HardwareImport Finish(string format, string name, List<HardwareDevice> devices, params string[] notes)
    {
        var computer = new HardwareComputer { Name = name, IsNameFromFile = true, Devices = devices };
        return devices.Count == 0
            ? Unknown()
            : new HardwareImport([computer], format, [NoModelNote, .. notes, .. devices.Any(d => d.AreIdsDerived) ? [DerivedNote] : Array.Empty<string>()]);
    }

    /// <summary>Complète les identifiants d'un périphérique d'après son instance ; null s'il n'en a aucun.</summary>
    private static HardwareDevice? Complete(HardwareDevice device)
    {
        if (device.HardwareIds.Count > 0 || device.CompatibleIds.Count > 0)
        {
            return device;
        }

        if (!DeviceIds.HasIdForm(device.InstanceId) && !DeviceIds.IsDeviceId(device.InstanceId))
        {
            return null;
        }

        var (hardware, compatible) = DeviceIds.FromInstance(device.InstanceId!);
        return hardware.Count + compatible.Count == 0 ? null : device with { HardwareIds = hardware, CompatibleIds = compatible, AreIdsDerived = true };
    }

    // --- JSON -------------------------------------------------------------------------------------------------------

    private static HardwareImport? FromJson(string text, string name)
    {
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object && Get(root, "format")?.ValueKind == JsonValueKind.String && Get(root, "format")!.Value.GetString() == HardwareList.FormatName)
        {
            return FromOwn(root);
        }

        // Get-PnpDevice | ConvertTo-Json : un objet seul quand il n'y a qu'un périphérique.
        var items = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToList() : [root];
        var rows = items.Where(i => i.ValueKind == JsonValueKind.Object)
            .Select(i => (IReadOnlyDictionary<string, IReadOnlyList<string>>)i.EnumerateObject().GroupBy(p => Simplify(p.Name)).ToDictionary(g => g.Key, g => Values(g.First().Value)))
            .ToList();
        return FromRows(rows, "JSON", name);
    }

    private static HardwareImport FromOwn(JsonElement root)
    {
        HardwareList list;
        try
        {
            list = JsonSerializer.Deserialize<HardwareList>(WithoutEmptyObjects(root), NtlikeJson.Options)!;
        }
        catch (JsonException ex)
        {
            return new HardwareImport([], "NTLike", [$"Valeur inattendue : {ex.Path?.TrimStart('$', '.')}"]);
        }

        List<HardwareComputer> computers = [.. (list.Computers ?? []).Where(c => c is not null).Select(Clean)];
        var notes = new List<string>();
        if (list.Version > HardwareList.CurrentVersion)
        {
            notes.Add("Fichier d'une version plus récente de NTLike : une partie peut manquer.");
        }

        if (computers.Count == 0)
        {
            notes.Add("Aucun ordinateur dans ce fichier.");
        }

        return new HardwareImport(computers, "NTLike", notes);
    }

    /// <summary>
    /// Copie sans les objets vides : dans les relevés des premières versions, Windows PowerShell 5.1 en a écrit un à la place de chaque texte et de
    /// chaque date qui manquait.
    /// </summary>
    private static byte[] WithoutEmptyObjects(JsonElement root)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            Copy(root, writer);
        }

        return stream.ToArray();

        static bool IsEmpty(JsonElement element) => element.ValueKind == JsonValueKind.Object && !element.EnumerateObject().Any();

        static void Copy(JsonElement element, Utf8JsonWriter writer)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    writer.WriteStartObject();
                    foreach (var property in element.EnumerateObject().Where(p => !IsEmpty(p.Value)))
                    {
                        writer.WritePropertyName(property.Name);
                        Copy(property.Value, writer);
                    }

                    writer.WriteEndObject();
                    break;
                case JsonValueKind.Array:
                    writer.WriteStartArray();
                    foreach (var item in element.EnumerateArray().Where(i => !IsEmpty(i)))
                    {
                        Copy(item, writer);
                    }

                    writer.WriteEndArray();
                    break;
                default:
                    element.WriteTo(writer);
                    break;
            }
        }
    }

    private static HardwareComputer Clean(HardwareComputer computer) => computer with
    {
        Devices = [.. (computer.Devices ?? []).Where(d => d is not null).Select(d => Complete(d with { Name = d.Name ?? string.Empty, HardwareIds = d.HardwareIds ?? [], CompatibleIds = d.CompatibleIds ?? [] })).OfType<HardwareDevice>()],
        Disks = [.. (computer.Disks ?? []).Where(d => d is not null).Select(d => d with { Model = d.Model ?? string.Empty, Bus = d.Bus ?? string.Empty, SerialNumbers = d.SerialNumbers ?? [] })],
    };

    private static JsonElement? Get(JsonElement element, string name) =>
        element.EnumerateObject().Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(p => (JsonElement?)p.Value).FirstOrDefault();

    private static IReadOnlyList<string> Values(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array => [.. value.EnumerateArray().SelectMany(Values)],
        JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.Object => [],
        JsonValueKind.String => [value.GetString()!],
        _ => [value.ToString()],
    };

    // --- Tables (CSV, JSON) -------------------------------------------------------------------------------------------

    /// <summary>Lignes d'un CSV dont une colonne porte l'instance ou les identifiants ; null si le texte n'en est pas un.</summary>
    private static List<IReadOnlyDictionary<string, IReadOnlyList<string>>>? Csv(string text)
    {
        // Export-Csv de Windows PowerShell 5.1 commence par « #TYPE … ».
        if (text.StartsWith("#TYPE", StringComparison.OrdinalIgnoreCase))
        {
            text = text[(text.IndexOf('\n') + 1)..];
        }

        var header = text.Split('\n', 2)[0];
        var delimiter = new[] { ',', ';', '\t' }.MaxBy(c => header.Count(h => h == c));
        if (!header.Contains(delimiter) || !Simplify(header).Contains("instanceid", StringComparison.Ordinal))
        {
            return null;
        }

        var rows = SplitCsv(text, delimiter);
        var names = rows[0].Select(Simplify).ToList();
        return [.. rows.Skip(1).Where(r => r.Any(v => v.Length > 0)).Select(r => (IReadOnlyDictionary<string, IReadOnlyList<string>>)names
            .Select((n, i) => (Name: n, Value: i < r.Count ? r[i] : string.Empty))
            .GroupBy(c => c.Name)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[g.First().Value]))];
    }

    private static List<List<string>> SplitCsv(string text, char delimiter)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var value = new StringBuilder();
        var isQuoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (isQuoted)
            {
                if (c != '"')
                {
                    value.Append(c);
                }
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    value.Append('"');
                    i++;
                }
                else
                {
                    isQuoted = false;
                }
            }
            else if (c == '"')
            {
                isQuoted = true;
            }
            else if (c == delimiter || c == '\n')
            {
                row.Add(value.ToString().Trim());
                value.Clear();
                if (c == '\n')
                {
                    rows.Add(row);
                    row = [];
                }
            }
            else if (c != '\r')
            {
                value.Append(c);
            }
        }

        row.Add(value.ToString().Trim());
        rows.Add(row);
        return rows;
    }

    private static HardwareImport? FromRows(List<IReadOnlyDictionary<string, IReadOnlyList<string>>> rows, string kind, string name)
    {
        var devices = new List<HardwareDevice>();
        foreach (var row in rows)
        {
            string? Value(params string[] names) => names.Select(n => row.GetValueOrDefault(n)?.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim()).FirstOrDefault(v => v is not null);
            IReadOnlyList<string> Ids(params string[] names) => [.. names.SelectMany(n => row.GetValueOrDefault(n) ?? []).SelectMany(SplitIds).Distinct(StringComparer.OrdinalIgnoreCase)];
            var inf = InfOf(Value("drivername", "driverinf", "infname", "infpath"));
            var device = Complete(new HardwareDevice
            {
                Name = Value("friendlyname", "devicedescription", "name", "caption", "description") ?? string.Empty,
                Class = Value("classname", "pnpclass", "class"),
                ClassGuid = Value("classguid"),
                Manufacturer = Value("manufacturername", "manufacturer"),
                InstanceId = Value("instanceid", "pnpdeviceid", "deviceid"),
                Status = Value("status"),
                Problem = ProblemOf(Value("configmanagererrorcode", "problemcode", "problem")),
                IsPresent = !string.Equals(Value("present"), "False", StringComparison.OrdinalIgnoreCase) && !IsDisconnected(Value("status")),
                HardwareIds = Ids("hardwareids", "hardwareid"),
                CompatibleIds = Ids("compatibleids", "compatibleid"),
                DriverInf = inf,
            });
            if (device is not null)
            {
                devices.Add(device);
            }
        }

        var isPnpDevice = rows.Count > 0 && rows[0].ContainsKey("configmanagererrorcode");
        return devices.Count == 0 ? null : Finish((isPnpDevice ? "Get-PnpDevice " : "pnputil ") + kind, name, devices);
    }

    /// <summary>
    /// Identifiants d'une cellule : un par ligne, ou séparés par <c>;</c>, <c>|</c> ou une virgule. Le nom du champ suffit à les reconnaître
    /// (<c>HID_DEVICE_SYSTEM_KEYBOARD</c>) ; <c>System.String[]</c> est une liste que PowerShell n'a pas écrite.
    /// </summary>
    private static IEnumerable<string> SplitIds(string cell) => cell.Split(['\n', '\r', ';', '|', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(v => DeviceIds.IsDeviceId(v) || (!v.Any(char.IsWhiteSpace) && !v.EndsWith("[]", StringComparison.Ordinal)));

    /// <summary>Code d'un problème : nombre, ou nom de l'énumération de Get-PnpDevice (<c>CM_PROB_FAILED_INSTALL</c>).</summary>
    private static int? ProblemOf(string? text) =>
        text is null ? null
        : Number().Match(text) is { Success: true } number && int.TryParse(number.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var code) ? code
        : text.ToUpperInvariant() switch
        {
            "CM_PROB_NONE" => 0,
            "CM_PROB_FAILED_INSTALL" => 28,
            "CM_PROB_PHANTOM" => 45,
            "CM_PROB_DISABLED" => 22,
            "CM_PROB_NOT_CONFIGURED" => 1,
            "CM_PROB_FAILED_START" => 10,
            _ => null,
        };

    private static bool IsDisconnected(string? status) => status is not null && (status.Equals("Disconnected", StringComparison.OrdinalIgnoreCase) || status.Equals("Unknown", StringComparison.OrdinalIgnoreCase));

    /// <summary>Nom de colonne ou de balise réduit à ses lettres (« Hardware IDs » donne <c>hardwareids</c>).</summary>
    private static string Simplify(string name) => new([.. name.Where(c => char.IsLetterOrDigit(c) || c is ',' or ';').Select(char.ToLowerInvariant)]);

    /// <summary>Nom de .inf contenu dans un texte ; null s'il n'y en a pas.</summary>
    private static string? InfOf(string? text) => text is not null && InfName().Match(text) is { Success: true } match ? match.Value.ToLowerInvariant() : null;

    // --- pnputil, texte ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Sortie de pnputil dans n'importe quelle langue : les libellés sont traduits, mais l'ordre des lignes et la forme des valeurs ne changent pas.
    /// Chaque périphérique commence par l'instance ; la première liste d'identifiants est celle du matériel, la seconde celle des compatibles.
    /// </summary>
    private static HardwareImport? FromText(string text, string name)
    {
        var devices = new List<HardwareDevice>();
        var block = new List<(string? Label, string Value)>();
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r', ' ', '\t')).Where(l => l.Length > 0).ToList();
        var instanceLabel = lines.Where(l => !char.IsWhiteSpace(l[0])).Select(l => TextLine().Match(l)).FirstOrDefault(m => m.Success && IsInstance(m.Groups[2].Value.Trim()))?.Groups[1].Value.Trim();
        if (instanceLabel is null)
        {
            return null;
        }

        void Flush()
        {
            if (block.Count > 0 && DeviceOf(block) is { } device)
            {
                devices.Add(device);
            }

            block.Clear();
        }

        foreach (var line in lines)
        {
            var isNested = char.IsWhiteSpace(line[0]);

            // Une valeur seule en retrait continue la liste ouverte, même avec un « : » (HID_DEVICE_UP:0001_U:0006).
            var match = TextLine().Match(isNested && !line.Trim().Any(char.IsWhiteSpace) ? string.Empty : line);
            var label = match.Success ? match.Groups[1].Value.Trim() : null;
            var value = match.Success ? match.Groups[2].Value.Trim() : line.Trim();
            if (!isNested && label == instanceLabel)
            {
                Flush();
            }

            if (block.Count > 0 || label == instanceLabel)
            {
                block.Add((isNested && label is not null ? "\t" + label : label, value));
            }
        }

        Flush();
        return devices.Count == 0 ? null : Finish("pnputil", name, devices);
    }

    private static bool IsInstance(string value) => DeviceIds.IsDeviceId(value) && value.Count(c => c == '\\') >= 2;

    private static HardwareDevice? DeviceOf(List<(string? Label, string Value)> block)
    {
        var lists = new List<List<string>>();
        var flat = new List<string>();
        var driver = new List<string>();
        var matching = new List<List<string>>();
        List<string>? list = null;
        foreach (var (label, value) in block.Skip(1))
        {
            if (label is null)
            {
                if (DeviceIds.IsDeviceId(value) || !value.Any(char.IsWhiteSpace))
                {
                    list?.Add(value);
                }

                continue;
            }

            if (label.StartsWith('\t'))
            {
                // Pilotes correspondants (/drivers) : leurs lignes sont en retrait.
                if (InfName().IsMatch(value) && (driver.Count == 0 || !InfName().IsMatch(driver[^1])))
                {
                    driver = [];
                    matching.Add(driver);
                }

                driver.Add(value);
                list = null;
                continue;
            }

            // Après le nom du périphérique, seule une liste d'identifiants a cette forme ; les compatibles suivent aussitôt les matériels.
            if (DeviceIds.IsDeviceId(value) || (flat.Count > 0 && DeviceIds.HasIdForm(value)) || (list is not null && lists.Count == 1 && value.Length > 0 && !value.Any(char.IsWhiteSpace)))
            {
                list = [value];
                lists.Add(list);
            }
            else
            {
                list = null;
                flat.Add(value);
            }
        }

        var guid = flat.FindIndex(v => Guid.TryParse(v, out _));
        var inf = flat.FirstOrDefault(v => InfName().Match(v) is { Success: true } m && m.Length == v.Length)?.ToLowerInvariant();
        var installed = matching.Find(m => inf is not null && m.Any(v => v.Equals(inf, StringComparison.OrdinalIgnoreCase)));
        var version = installed?.Select(v => DateAndVersion().Match(v)).FirstOrDefault(m => m.Success);

        // Nom, classe, GUID, fabricant, état : ces lignes se suivent dans cet ordre autour du GUID de la classe, que sa forme désigne.
        var device = new HardwareDevice
        {
            InstanceId = block[0].Value,
            Name = flat.Count > 0 ? flat[0] : string.Empty,
            Class = guid > 1 ? flat[guid - 1] : null,
            ClassGuid = guid >= 0 ? flat[guid] : null,
            Manufacturer = guid >= 0 && flat.Count > guid + 1 ? flat[guid + 1] : null,
            Status = guid >= 0 && flat.Count > guid + 2 ? flat[guid + 2] : null,
            Problem = flat.Select(v => ProblemCode().Match(v)).FirstOrDefault(m => m.Success) is { } problem ? int.Parse(problem.Groups[1].Value, CultureInfo.InvariantCulture) : null,
            DriverInf = inf,
            DriverVersion = version?.Groups[2].Value,
            DriverDate = version is null ? null : InfDates.Parse(version.Groups[1].Value),
            HardwareIds = lists.Count > 0 ? lists[0] : [],
            CompatibleIds = lists.Count > 1 ? lists[1] : [],
        };
        return Complete(device with { IsPresent = !IsDisconnected(device.Status) && !IsDisconnectedTranslated(device.Status) });
    }

    /// <summary>« Déconnecté », « Getrennt »… : le mot de pnputil pour un périphérique caché, dans les langues les plus courantes.</summary>
    private static bool IsDisconnectedTranslated(string? status) => status is not null
        && new[] { "Déconnecté", "Getrennt", "Desconectado", "Disconnesso", "Verbinding verbroken", "Desligado", "Odłączono" }.Contains(status, StringComparer.OrdinalIgnoreCase);

    // --- XML ----------------------------------------------------------------------------------------------------------

    private static HardwareImport? FromXml(string text, string name)
    {
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var root = XDocument.Load(reader).Root!;
        return root.Name.LocalName.Equals("MsInfo", StringComparison.OrdinalIgnoreCase) ? FromSystemInformation(root, name)
            : root.Name.LocalName.Equals("PnpUtil", StringComparison.OrdinalIgnoreCase) ? FromElements(root, name, "pnputil XML")
            : FromElements(root, name, "XML", "Structure non documentée : seuls les identifiants reconnus sont lus.");
    }

    /// <summary>
    /// Éléments qui décrivent un périphérique : le plus petit qui contient une instance ou des identifiants. Les noms de balises ne sont pas
    /// documentés : ils sont comparés sans casse ni ponctuation, et les identifiants se reconnaissent à leur forme.
    /// </summary>
    private static HardwareImport? FromElements(XElement root, string name, string format, params string[] notes)
    {
        var devices = new List<HardwareDevice>();
        void Visit(XElement element)
        {
            var isDevice = element.Attributes().Any(a => DeviceIds.IsDeviceId(a.Value) || (Simplify(a.Name.LocalName) == "instanceid" && DeviceIds.HasIdForm(a.Value))) || element.Elements().Any(e => !e.HasElements && DeviceIds.IsDeviceId(e.Value.Trim()) && !IsListItem(e));
            if (!isDevice)
            {
                foreach (var child in element.Elements())
                {
                    Visit(child);
                }

                return;
            }

            var values = element.DescendantsAndSelf()
                .SelectMany(e => e.Attributes().Select(a => (Name: Simplify((DeviceIds.IsDeviceId(a.Value) && e != element ? e.Name : a.Name).LocalName), Value: a.Value.Trim()))
                    .Concat(e.HasElements ? [] : [(Name: Simplify(e.Name.LocalName), Value: e.Value.Trim())]))
                .Where(v => v.Value.Length > 0)
                .ToList();
            string? Value(params string[] names) => names.Select(n => values.FirstOrDefault(v => v.Name == n).Value).FirstOrDefault(v => v is not null);

            // « MatchingDeviceId » est l'identifiant d'un pilote (/drivers), pas du périphérique.
            var ids = values.Where(v => !v.Name.StartsWith("matching", StringComparison.Ordinal)).SelectMany(v => SplitIds(v.Value)
                .Where(i => DeviceIds.IsDeviceId(i) || v.Name.StartsWith("hardwareid", StringComparison.Ordinal) || v.Name.StartsWith("compatibleid", StringComparison.Ordinal))
                .Select(i => (v.Name, Value: i))).ToList();
            var instance = Value("instanceid", "deviceinstanceid", "pnpdeviceid") ?? ids.FirstOrDefault(i => IsInstance(i.Value)).Value;
            var others = ids.Where(i => i.Value != instance).ToList();
            var inf = InfOf(Value("drivername", "driverinf", "inf", "infname"));
            var device = Complete(new HardwareDevice
            {
                Name = Value("devicedescription", "friendlyname", "name", "description", "caption") ?? string.Empty,
                Class = Value("classname", "class"),
                ClassGuid = Value("classguid"),
                Manufacturer = Value("manufacturername", "manufacturer"),
                InstanceId = instance,
                Status = Value("status"),
                Problem = ProblemOf(Value("problemcode", "problem")),
                IsPresent = !IsDisconnected(Value("status")) && !string.Equals(Value("present"), "false", StringComparison.OrdinalIgnoreCase),
                HardwareIds = [.. others.Where(i => !i.Name.StartsWith("compatible", StringComparison.Ordinal)).Select(i => i.Value).Distinct(StringComparer.OrdinalIgnoreCase)],
                CompatibleIds = [.. others.Where(i => i.Name.StartsWith("compatible", StringComparison.Ordinal)).Select(i => i.Value).Distinct(StringComparer.OrdinalIgnoreCase)],
                DriverInf = inf,
            });
            if (device is not null)
            {
                devices.Add(device);
            }
        }

        Visit(root);
        return devices.Count == 0 ? null : Finish(format, name, devices, notes);

        // <HardwareIds><HardwareId>…</HardwareId></HardwareIds> : l'élément qui contient la liste n'est pas le périphérique.
        static bool IsListItem(XElement e) => e.Parent is { } parent && parent.Elements().All(o => !o.HasElements && o.Name == e.Name) && Simplify(parent.Name.LocalName).EndsWith('s');
    }

    // --- msinfo32 -----------------------------------------------------------------------------------------------------

    /// <summary>Libellés de la page « Résumé système » de msinfo32, en anglais et en français.</summary>
    private static readonly Dictionary<string, string> SummaryLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["System Name"] = "name",
        ["Nom du système"] = "name",
        ["Nom système"] = "name",
        ["System Manufacturer"] = "manufacturer",
        ["Fabricant"] = "manufacturer",
        ["Fabricant du système"] = "manufacturer",
        ["System Model"] = "model",
        ["Modèle"] = "model",
        ["Modèle du système"] = "model",
        ["Modèle système"] = "model",
        ["System SKU"] = "sku",
        ["Référence (SKU) du système"] = "sku",
        ["Référence du système"] = "sku",
        ["SKU du système"] = "sku",
        ["BaseBoard Product"] = "board",
        ["Produit de la carte de base"] = "board",
    };

    private static HardwareImport? FromSystemInformation(XElement root, string name)
    {
        var devices = new List<HardwareDevice>();
        var summary = new Dictionary<string, string>();
        var first = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "Category");
        foreach (var data in first?.Elements().Where(e => e.Name.LocalName == "Data") ?? [])
        {
            var cells = Cells(data);
            if (cells.Count >= 2 && SummaryLabels.GetValueOrDefault(cells[0]) is { } key)
            {
                summary.TryAdd(key, cells[1]);
            }
        }

        foreach (var category in root.Descendants().Where(e => e.Name.LocalName == "Category" && e != first))
        {
            var group = new List<List<string>>();
            void Flush()
            {
                if (group.FirstOrDefault(r => r.Any(IsInstance)) is { } row
                    && Complete(new HardwareDevice { InstanceId = row.First(IsInstance), Name = row.Count > 2 ? row[0] : group[0].Count > 1 ? group[0][1] : string.Empty }) is { } device
                    && !devices.Any(d => string.Equals(d.InstanceId, device.InstanceId, StringComparison.OrdinalIgnoreCase)))
                {
                    devices.Add(device);
                }

                group.Clear();
            }

            foreach (var data in category.Elements().Where(e => e.Name.LocalName == "Data"))
            {
                var cells = Cells(data);

                // Un périphérique tient en deux colonnes sur plusieurs lignes (groupe terminé par une ligne vide), ou en une ligne de plusieurs colonnes.
                if (cells.All(c => c.Length == 0))
                {
                    Flush();
                    continue;
                }

                if (cells.Count > 2)
                {
                    Flush();
                    group.Add(cells);
                    Flush();
                    continue;
                }

                group.Add(cells);
            }

            Flush();
        }

        if (devices.Count == 0)
        {
            return null;
        }

        var computer = new HardwareComputer
        {
            Name = summary.GetValueOrDefault("name") ?? name,
            IsNameFromFile = !summary.ContainsKey("name"),
            Manufacturer = summary.GetValueOrDefault("manufacturer"),
            Model = summary.GetValueOrDefault("model"),
            Sku = summary.GetValueOrDefault("sku"),
            Board = summary.GetValueOrDefault("board"),
            Devices = devices,
        };
        return new HardwareImport([computer], "msinfo32", [DerivedNote, "msinfo32 ne donne qu'une partie des périphériques.", .. computer.Model is null ? [NoModelNote] : Array.Empty<string>()]);

        static List<string> Cells(XElement data) => [.. data.Elements().Select(e => e.Value.Trim())];
    }

    [GeneratedRegex(@"\b[\w.\-]+\.inf\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InfName();

    [GeneratedRegex(@"^\d{1,3}\b", RegexOptions.CultureInvariant)]
    private static partial Regex Number();

    /// <summary>« 28 (0x1C) [CM_PROB_FAILED_INSTALL] ».</summary>
    [GeneratedRegex(@"^(\d{1,3}) \(0x[0-9A-F]+\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProblemCode();

    [GeneratedRegex(@"^(\d{1,4}[/.\-]\d{1,2}[/.\-]\d{1,4}) (\d+(?:\.\d+){1,3})$", RegexOptions.CultureInvariant)]
    private static partial Regex DateAndVersion();

    /// <summary>« Libellé :   valeur » ; un nom de lecteur ou une instance ne sont pas des libellés.</summary>
    [GeneratedRegex(@"^\s*([^:\\]{2,60}?)\s*[:：]\s*(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex TextLine();
}
