using System.Text.RegularExpressions;

namespace Ntlike.Core.Drivers.Hardware;

/// <summary>Identifiants Plug-and-Play : reconnaissance, bus, identifiants déduits d'une instance.</summary>
public static partial class DeviceIds
{
    /// <summary>
    /// Énumérateurs de Windows lui-même : aucun pilote n'est à chercher pour eux (disques, volumes, écrans, files d'impression, périphériques
    /// logiciels).
    /// </summary>
    private static readonly HashSet<string> SoftwareBuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "ROOT", "SWD", "SW", "HTREE", "UMB", "STORAGE", "SCSI", "USBSTOR", "IDE", "NVME", "DISPLAY", "MONITOR", "PRINTENUM", "WSDPRINT", "BTH", "BTHENUM",
        "BTHLE", "BTHLEDEVICE", "BTHHFENUM", "TERMINPUT_BUS", "MMDEVAPI", "RDPBUS", "TS_USB_HUB_ENUMERATOR", "LPTENUM", "FDC", "SUBDEVINFERRED",
    };

    /// <summary>Bus que l'ordinateur énumère sans pilote ajouté : un périphérique de ces bus est toujours dans la liste.</summary>
    private static readonly HashSet<string> HardwareBuses = new(StringComparer.OrdinalIgnoreCase) { "PCI", "USB", "ACPI", "ACPI_HAL", "PNP", string.Empty };

    /// <summary>Bus placés derrière un pilote, reconnus dans un fichier importé.</summary>
    private static readonly HashSet<string> OtherBuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "HID", "HDAUDIO", "INTELAUDIO", "SOUNDWIRE", "SWC", "VMBUS", "SD", "PCMCIA", "USBPRINT", "UCMUCSI", "XENBUS", "XENVIF",
    };

    /// <summary>Le texte est un identifiant de périphérique ou une instance (<c>PCI\VEN_8086&amp;DEV_15F3</c>), et non un chemin.</summary>
    public static bool IsDeviceId(string? text) =>
        text is { Length: > 3 and < 400 } && DeviceId().IsMatch(text)
        && (HardwareBuses.Contains(Bus(text)) || SoftwareBuses.Contains(Bus(text)) || OtherBuses.Contains(Bus(text)) || VendorField().IsMatch(text));

    /// <summary>
    /// Le texte a la forme d'un identifiant, quel que soit son bus (<c>EBDRV\L2ND&amp;PCI_163D14E4</c>, <c>*MSFT0101</c>). À réserver aux champs dont le
    /// nom ou la place dit déjà ce qu'ils contiennent.
    /// </summary>
    public static bool HasIdForm(string? text) => text is { Length: > 1 and < 400 } && !text.Any(char.IsWhiteSpace) && (text[0] == '*' || DeviceId().IsMatch(text));

    /// <summary>Bus d'un identifiant (<c>PCI</c>) ; vide pour <c>*PNP0C0A</c>.</summary>
    public static string Bus(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        var separator = id.IndexOf('\\');
        return separator < 0 ? string.Empty : id[..separator];
    }

    /// <summary>Périphérique créé par Windows ou par un logiciel : il n'attend aucun pilote du constructeur.</summary>
    public static bool IsSoftware(string id) => SoftwareBuses.Contains(Bus(id));

    /// <summary>
    /// Le bus n'existe qu'une fois un autre pilote installé (<c>HDAUDIO</c>, <c>INTELAUDIO</c>, <c>SWC</c>…) : une liste relevée sans ce pilote n'en
    /// montre pas les périphériques.
    /// </summary>
    public static bool IsBehindDriver(string id) => !HardwareBuses.Contains(Bus(id)) && !IsSoftware(id);

    /// <summary>L'identifiant désigne une classe de matériel, pas un modèle (<c>PCI\CC_0300</c>, <c>USB\Class_08</c>, <c>*PNP0C0A</c>).</summary>
    public static bool IsClassLevel(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        bool Has(string field) => id.Contains(field, StringComparison.OrdinalIgnoreCase);
        var name = id[(id.IndexOf('\\') + 1)..].TrimStart('*');
        return Bus(id).ToUpperInvariant() switch
        {
            "PCI" or "HDAUDIO" or "INTELAUDIO" => !Has("DEV_"),
            "USB" => !Has("PID_"),
            "HID" => !Has("PID_") && !Has("DEV_"),
            "" when name.StartsWith("HID_DEVICE", StringComparison.OrdinalIgnoreCase) => true,
            "" or "ACPI" => name.StartsWith("PNP", StringComparison.OrdinalIgnoreCase) || name.StartsWith("CLS_", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    /// <summary>
    /// Identifiants qu'une instance donne avec certitude, du plus précis au plus général. Ceux de classe (<c>CC_…</c>, <c>Class_…</c>) n'y sont pas.
    /// </summary>
    public static (IReadOnlyList<string> Hardware, IReadOnlyList<string> Compatible) FromInstance(string instanceId)
    {
        ArgumentNullException.ThrowIfNull(instanceId);
        var parts = instanceId.Trim().Split('\\');
        if (parts.Length < 2 || parts[1].Length == 0)
        {
            return ([], []);
        }

        var bus = parts[0].ToUpperInvariant();
        var device = parts[1];
        var fields = device.Split('&');
        string? Field(string name) => fields.FirstOrDefault(f => f.StartsWith(name, StringComparison.OrdinalIgnoreCase));
        string Id(params string?[] values) => bus + "\\" + string.Join('&', values.Where(v => v is not null));
        switch (bus)
        {
            case "PCI" when Field("VEN_") is { } vendor && Field("DEV_") is { } product:
                return (
                    Distinct(device.Contains("SUBSYS_", StringComparison.OrdinalIgnoreCase)
                        ? [Id(vendor, product, Field("SUBSYS_"), Field("REV_")), Id(vendor, product, Field("SUBSYS_"))]
                        : []),
                    Distinct([Id(vendor, product, Field("REV_")), Id(vendor, product), Id(vendor)]));
            case "HDAUDIO" or "INTELAUDIO" when Field("VEN_") is { } vendor && Field("DEV_") is { } product:
                return (
                    Distinct([
                        Id(Field("FUNC_"), Field("CTLR_"), vendor, product, Field("SUBSYS_"), Field("REV_")),
                        Id(Field("FUNC_"), Field("CTLR_"), vendor, product, Field("SUBSYS_")),
                    ]),
                    Distinct([Id(Field("FUNC_"), Field("CTLR_"), vendor, product, Field("REV_")), Id(Field("FUNC_"), Field("CTLR_"), vendor, product)]));
            case "USB" when Field("VID_") is { } vendor && Field("PID_") is { } product:
                return (Distinct([Id(vendor, product, Field("REV_"), Field("MI_")), Id(vendor, product, Field("MI_"))]), []);
            case "ACPI":
                // « ACPI\VEN_INT&DEV_34C5 » et « ACPI\INT34C5 » sont le même périphérique, que les .inf écrivent aussi « *INT34C5 ».
                var name = Field("VEN_") is { } maker && Field("DEV_") is { } number ? maker[4..] + number[4..] : device;
                return (Distinct([.. name == device ? Array.Empty<string>() : [Id(device)], Id(name), "*" + name]), []);
            default:
                return ([Id(device)], []);
        }
    }

    /// <summary>Champs qu'une instance ne montre pas toujours : classe, révision, sous-système.</summary>
    private static readonly HashSet<string> OptionalFields = new(StringComparer.OrdinalIgnoreCase) { "CC", "DT", "CLASS", "SUBCLASS", "PROT", "MS", "UP", "REV", "SUBSYS" };

    /// <summary>
    /// L'identifiant d'un .inf peut être celui d'un périphérique dont seule l'instance est connue : même bus, mêmes champs, et rien ne dit que ceux que
    /// l'instance ne montre pas (<c>CC_0104</c>) diffèrent.
    /// </summary>
    /// <param name="instance">Champs de l'instance (<see cref="FieldsOf"/>).</param>
    /// <param name="bus">Bus de l'instance.</param>
    /// <param name="id">Identifiant du .inf.</param>
    internal static bool MayServe(IReadOnlyList<string> instance, string bus, string id)
    {
        var other = Bus(id);
        if (other.Length == 0)
        {
            return IsClassLevel(id) && bus.Equals(id.StartsWith("HID_", StringComparison.OrdinalIgnoreCase) ? "HID" : "ACPI", StringComparison.OrdinalIgnoreCase);
        }

        static string Kind(string field) => field.IndexOfAny(['_', ':']) is > 0 and var end ? field[..end] : field;
        return other.Equals(bus, StringComparison.OrdinalIgnoreCase) && (bus.Equals("ACPI", StringComparison.OrdinalIgnoreCase)
            ? IsClassLevel(id)
            : FieldsOf(id).All(f => instance.Contains(f, StringComparer.OrdinalIgnoreCase)
                || (OptionalFields.Contains(Kind(f)) && !instance.Any(i => Kind(i).Equals(Kind(f), StringComparison.OrdinalIgnoreCase)))));
    }

    /// <summary>Champs d'un identifiant ou d'une instance (<c>VEN_8086</c>, <c>DEV_15FB</c>).</summary>
    internal static string[] FieldsOf(string id)
    {
        var parts = id.Split('\\');
        return (parts.Length > 1 ? parts[1] : parts[0]).Split('&', StringSplitOptions.RemoveEmptyEntries);
    }

    private static IReadOnlyList<string> Distinct(IEnumerable<string> ids) => ids.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    [GeneratedRegex(@"^(?:\*[A-Z]{3}[0-9A-F]{4}|[A-Z][A-Z0-9_]{1,30}\\[^\\\s][^\\]*(?:\\[^\\]+)*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceId();

    [GeneratedRegex(@"(?:VEN|VID|DEV|PID)_[0-9A-F]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VendorField();
}
