using System.Text.Json.Serialization;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Imaging;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Drivers.Hardware;

/// <summary>Périphérique relevé sur un ordinateur.</summary>
public sealed record HardwareDevice
{
    public string Name { get; init; } = string.Empty;

    /// <summary>Classe (<c>Net</c>, <c>SCSIAdapter</c>) ; null sans pilote.</summary>
    public string? Class { get; init; }

    public string? ClassGuid { get; init; }

    public string? Manufacturer { get; init; }

    /// <summary>Instance (<c>PCI\VEN_8086&amp;…\3&amp;11583659&amp;0&amp;FE</c>).</summary>
    public string? InstanceId { get; init; }

    /// <summary>État, dans la langue de l'ordinateur.</summary>
    public string? Status { get; init; }

    /// <summary>Code du Gestionnaire de périphériques (28 = aucun pilote) ; 0 ou null = aucun problème connu.</summary>
    public int? Problem { get; init; }

    /// <summary>Branché au moment du relevé ; faux pour un périphérique caché.</summary>
    public bool IsPresent { get; init; } = true;

    /// <summary>Identifiants matériels, du plus précis au plus général.</summary>
    public IReadOnlyList<string> HardwareIds { get; init; } = [];

    public IReadOnlyList<string> CompatibleIds { get; init; } = [];

    /// <summary>Pilote employé (<c>oem12.inf</c>, <c>pci.inf</c>).</summary>
    public string? DriverInf { get; init; }

    public string? DriverProvider { get; init; }

    public string? DriverVersion { get; init; }

    public DateOnly? DriverDate { get; init; }

    /// <summary>Identifiants déduits de l'instance, faute de mieux dans le fichier importé.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AreIdsDerived { get; init; }

    [JsonIgnore]
    public IEnumerable<string> AllIds => HardwareIds.Concat(CompatibleIds);

    /// <summary>Identifiant à montrer et à chercher : le plus précis sans la révision.</summary>
    [JsonIgnore]
    public string? MainId => HardwareIds.FirstOrDefault(i => !i.Contains("&REV_", StringComparison.OrdinalIgnoreCase)) ?? HardwareIds.FirstOrDefault() ?? CompatibleIds.FirstOrDefault() ?? InstanceId;

    /// <summary>Nom à montrer ; l'identifiant s'il n'en a pas.</summary>
    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? MainId ?? "Périphérique inconnu" : Name;

    /// <summary>Un pilote est à chercher pour ce périphérique : ni disque, ni écran, ni périphérique logiciel.</summary>
    [JsonIgnore]
    public bool NeedsDriver => AllIds.Any() && !DeviceIds.IsSoftware(HardwareIds.FirstOrDefault() ?? CompatibleIds[0]) && InstanceId?.StartsWith(@"ROOT\", StringComparison.OrdinalIgnoreCase) != true;

    /// <summary>Contrôleur de stockage, nécessaire à Windows PE.</summary>
    [JsonIgnore]
    public bool IsStorage => HasPciClass("01") || HasPciClass("0805") || HasPciClass("0C04") || (Class is not null && StorageClasses.Contains(Class));

    /// <summary>Carte réseau filaire, nécessaire à Windows PE.</summary>
    [JsonIgnore]
    public bool IsNetwork => HasPciClass("0200")
        || (!HasAnyPciClass && !IsWireless && string.Equals(Class, "Net", StringComparison.OrdinalIgnoreCase))
        || CompatibleIds.Any(i => i.StartsWith(@"USB\Class_02&SubClass_06", StringComparison.OrdinalIgnoreCase) || i.StartsWith(@"USB\Class_02&SubClass_0d", StringComparison.OrdinalIgnoreCase));

    private static readonly HashSet<string> StorageClasses = new(StringComparer.OrdinalIgnoreCase) { "SCSIAdapter", "HDC", "SDHost" };

    /// <summary>
    /// Ni sa classe ni ses identifiants ne disent ce qu'il est (msinfo32, carte réseau USB sans pilote) : seule la classe d'un pilote qui le reconnaît le
    /// dira.
    /// </summary>
    internal bool IsKindUnknown => !HasAnyPciClass && !IsWireless
        && (string.IsNullOrWhiteSpace(Class) || Class.Equals("Unknown", StringComparison.OrdinalIgnoreCase) || (Guid.TryParse(ClassGuid, out var guid) && guid == Guid.Empty));

    /// <summary>Classe de pilote nécessaire à une image de démarrage : stockage ou réseau.</summary>
    internal static bool IsBootClass(string? driverClass) => driverClass is not null && (StorageClasses.Contains(driverClass) || driverClass.Equals("Net", StringComparison.OrdinalIgnoreCase));

    private bool HasAnyPciClass => AllIds.Any(i => i.Contains("CC_", StringComparison.OrdinalIgnoreCase));

    private bool IsWireless => Name.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase) || Name.Contains("Wireless", StringComparison.OrdinalIgnoreCase)
        || Name.Contains("WLAN", StringComparison.OrdinalIgnoreCase) || Name.Contains("802.11", StringComparison.OrdinalIgnoreCase);

    private bool HasPciClass(string code) => AllIds.Any(i => i.Contains("CC_" + code, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Disque relevé sur un ordinateur, avec ce que la règle du disque cible regarde.</summary>
public sealed record HardwareDisk
{
    public int Number { get; init; }

    public string Model { get; init; } = string.Empty;

    public long? SizeBytes { get; init; }

    /// <summary>Bus (<c>NVMe</c>, <c>SATA</c>, <c>USB</c>…) ; vide = inconnu.</summary>
    public string Bus { get; init; } = string.Empty;

    public IReadOnlyList<string> SerialNumbers { get; init; } = [];

    public DiskMediaKind Media { get; init; }

    /// <summary>USB, carte mémoire ou amovible.</summary>
    public bool IsRemovable { get; init; }

    public int PartitionCount { get; init; }

    /// <summary>Disque tel que <see cref="TargetDiskRule"/> le voit.</summary>
    public DiskFacts ToFacts() => new(Number, Model, SizeBytes) { SerialNumbers = SerialNumbers, Bus = Bus, Media = Media, IsRemovable = IsRemovable, PartitionCount = PartitionCount };
}

/// <summary>Où un relevé a été fait.</summary>
public enum HardwareOrigin
{
    /// <summary>Windows installé.</summary>
    Windows,

    /// <summary>Windows PE : les périphériques placés derrière un pilote absent (son, par exemple) manquent.</summary>
    WinPE,
}

/// <summary>Ordinateur relevé.</summary>
public sealed record HardwareComputer
{
    /// <summary>Nom de l'ordinateur.</summary>
    public string? Name { get; init; }

    /// <summary>Le relevé ne donne pas le nom : <see cref="Name"/> est celui du fichier.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsNameFromFile { get; init; }

    public string? Manufacturer { get; init; }

    public string? Model { get; init; }

    /// <summary>Nom commercial, quand le modèle est un type de machine (Lenovo).</summary>
    public string? Version { get; init; }

    public string? Sku { get; init; }

    /// <summary>Produit de la carte mère.</summary>
    public string? Board { get; init; }

    public string? SerialNumber { get; init; }

    public ImageArchitecture Architecture { get; init; }

    /// <summary>Build de Windows au moment du relevé.</summary>
    public int? Build { get; init; }

    public HardwareOrigin Origin { get; init; }

    public DateTimeOffset? CollectedAt { get; init; }

    public IReadOnlyList<HardwareDevice> Devices { get; init; } = [];

    public IReadOnlyList<HardwareDisk> Disks { get; init; } = [];

    /// <summary>Faux si cette architecture ne s'installe pas sur cet ordinateur (ARM64 face à x64 ou x86) ; vrai dans le doute.</summary>
    public bool Accepts(ImageArchitecture image) => image == ImageArchitecture.Unknown || Architecture == ImageArchitecture.Unknown
        || (image == ImageArchitecture.Arm64) == (Architecture == ImageArchitecture.Arm64);

    /// <summary>Identité pour chercher le pack du modèle ; null sans modèle.</summary>
    public ComputerIdentity? ToIdentity() => ComputerIdentity.From(Manufacturer, Model, Version, Sku, Board);

    /// <summary>« Dell Latitude 5450 », ou le nom de l'ordinateur si son modèle est inconnu.</summary>
    [JsonIgnore]
    public string ModelName => ToIdentity() is { } identity ? DriverPack.NameOf(ShortMaker(identity.Manufacturer), identity.Display) : Name ?? "Modèle inconnu";

    /// <summary>Nom court d'un constructeur connu (« Dell Inc. » donne « Dell »).</summary>
    private static string ShortMaker(string manufacturer) => DriverPackSources.Default.Find(manufacturer)?.Name ?? manufacturer;
}

/// <summary>Ordinateurs relevés d'un même modèle.</summary>
/// <param name="Name">« Dell Latitude 5450 ».</param>
/// <param name="Computers">Ordinateurs, dans l'ordre des listes.</param>
public sealed record HardwareModel(string Name, IReadOnlyList<HardwareComputer> Computers)
{
    /// <summary>Périphériques de tous ces ordinateurs, chacun une fois ; présent dès qu'il l'est sur l'un d'eux.</summary>
    public IReadOnlyList<HardwareDevice> Devices { get; } = Computers
        .SelectMany(c => c.Devices)
        .Where(d => d.AllIds.Any())
        .GroupBy(d => d.HardwareIds.FirstOrDefault() ?? d.CompatibleIds[0], StringComparer.OrdinalIgnoreCase)
        .Select(g => g.OrderByDescending(d => d.IsPresent).ThenBy(d => d.AreIdsDerived).ThenByDescending(d => d.HardwareIds.Count + d.CompatibleIds.Count).First())
        .ToList();

    /// <summary>Tous les relevés viennent de Windows PE.</summary>
    public bool IsPartial { get; } = Computers.All(c => c.Origin == HardwareOrigin.WinPE);
}

/// <summary>Liste de matériel : un ou plusieurs ordinateurs dans un fichier JSON.</summary>
public sealed record HardwareList
{
    /// <summary>Marque du format, première propriété du fichier.</summary>
    public const string FormatName = "ntlike-materiel";

    public const int CurrentVersion = 1;

    /// <summary>Extension des fichiers écrits par NTLike.</summary>
    public const string Extension = ".materiel.json";

    public string Format { get; init; } = FormatName;

    public int Version { get; init; } = CurrentVersion;

    public IReadOnlyList<HardwareComputer> Computers { get; init; } = [];

    public string ToJson() => NtlikeJson.Serialize(this);

    /// <summary>
    /// Réunit des listes. Un même ordinateur (modèle et numéro de série, sinon nom) relevé plusieurs fois ne garde que son relevé le plus récent ; un
    /// relevé de Windows passe avant celui de Windows PE. Dans le doute, les deux restent : un double ne coûte rien, un ordinateur perdu coûte ses pilotes.
    /// </summary>
    public static HardwareList Merge(IEnumerable<HardwareComputer> computers)
    {
        ArgumentNullException.ThrowIfNull(computers);
        var kept = new List<HardwareComputer>();
        foreach (var computer in computers)
        {
            var index = Key(computer) is { } key ? kept.FindIndex(k => Key(k) == key) : -1;
            if (index < 0)
            {
                kept.Add(computer);
            }
            else if ((computer.Origin, kept[index].Origin) is (HardwareOrigin.Windows, HardwareOrigin.WinPE)
                || (computer.Origin == kept[index].Origin && (computer.CollectedAt ?? DateTimeOffset.MinValue) >= (kept[index].CollectedAt ?? DateTimeOffset.MinValue)))
            {
                kept[index] = computer;
            }
        }

        return new HardwareList { Computers = kept };
    }

    /// <summary>Ordinateurs où une image de cette architecture peut s'installer.</summary>
    public HardwareList For(ImageArchitecture image) => Computers.All(c => c.Accepts(image)) ? this : this with { Computers = [.. Computers.Where(c => c.Accepts(image))] };

    /// <summary>Une entrée par modèle, triée par nom.</summary>
    public IReadOnlyList<HardwareModel> Models() => Computers
        .GroupBy(c => c.ModelName, StringComparer.OrdinalIgnoreCase)
        .Select(g => new HardwareModel(g.First().ModelName, g.ToList()))
        .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
        .ToList();

    private static string? Key(HardwareComputer computer)
    {
        var model = computer.Manufacturer?.Trim() + "|" + computer.Model?.Trim() + "|";
        return IsRealSerial(computer.SerialNumber) ? (model + computer.SerialNumber!.Trim()).ToUpperInvariant()
            : !computer.IsNameFromFile && computer.Name?.Trim() is { Length: > 0 } name ? ("nom|" + model + name).ToUpperInvariant()
            : null;
    }

    /// <summary>
    /// Faux pour ce que les constructeurs laissent en usine : un texte sans chiffre (« To be filled by O.E.M. »), un seul caractère répété, ou une suite
    /// (« 123456789 »).
    /// </summary>
    private static bool IsRealSerial(string? serial)
    {
        var text = new string([.. (serial ?? string.Empty).Where(char.IsLetterOrDigit)]);
        return text.Length > 2 && text.Any(char.IsDigit) && text.Distinct().Count() > 1 && !"012345678901234567890".Contains(text, StringComparison.Ordinal);
    }
}
