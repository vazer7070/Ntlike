using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;

namespace Ntlike.App.Services.Unattend;

/// <summary>Type d'une partition créée par le programme d'installation.</summary>
public enum PartitionKind
{
    Efi,
    Msr,
    Primary,
    Recovery,
    Extended,
    Logical,
}

/// <summary>Partition d'un découpage manuel.</summary>
/// <param name="SizeMb">Taille en Mo ; null = reste du disque.</param>
/// <param name="Format"><c>NTFS</c>, <c>FAT32</c>, ou null (non formatée).</param>
/// <param name="TypeId">Identifiant de type (<c>TypeID</c>) d'une partition principale, conservé tel quel.</param>
/// <param name="IsWindows">Partition qui reçoit Windows.</param>
public sealed record ManualPartition(
    PartitionKind Kind,
    int? SizeMb = null,
    string? Format = null,
    string? Label = null,
    string? Letter = null,
    string? TypeId = null,
    bool IsActive = false,
    bool IsWindows = false);

/// <summary>
/// Découpage manuel d'un disque, enregistré dans le preset comme un fragment de la passe windowsPE (<c>DiskConfiguration</c> et
/// <c>InstallTo</c>) : le preset n'a pas de propriété pour les partitions libres.
/// </summary>
public sealed record PartitionPlan(int DiskId, bool WipeDisk, IReadOnlyList<ManualPartition> Partitions)
{
    public const string FragmentName = "Partitions";

    private const string RecoveryGptType = "DE94BBA4-06D1-4D40-A16A-BFD50179D6AC";

    private const string RecoveryMbrType = "0x27";

    private const int MsrSizeMb = 16;

    private static readonly XNamespace Ns = FragmentXml.Namespace;

    private static readonly XNamespace Wcm = FragmentXml.WcmNamespace;

    /// <summary>Une partition EFI ou MSR n'existe que sur un disque GPT.</summary>
    private bool IsGpt => Partitions.Any(p => p.Kind is PartitionKind.Efi or PartitionKind.Msr);

    /// <summary>Partitions d'une disposition automatique, à modifier librement ; UEFI avec récupération si aucune n'est choisie.</summary>
    public static PartitionPlan From(UnattendOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var windows = new ManualPartition(PartitionKind.Primary, null, "NTFS", "Windows", "C", IsWindows: true);
        var recovery = new ManualPartition(PartitionKind.Recovery, options.RecoveryPartitionSizeMb, "NTFS", "Recovery");
        var system = new ManualPartition(PartitionKind.Primary, options.SystemPartitionSizeMb, "NTFS", "System", IsActive: true);
        var efi = new ManualPartition(PartitionKind.Efi, options.EfiPartitionSizeMb, "FAT32", "System");
        var msr = new ManualPartition(PartitionKind.Msr, MsrSizeMb);
        return new PartitionPlan(options.DiskId, options.WipeDisk, options.DiskLayout switch
        {
            DiskLayoutKind.UefiGpt => [efi, msr, windows],
            DiskLayoutKind.BiosMbr => [system, windows],
            DiskLayoutKind.BiosMbrWithRecovery => [recovery, system, windows],
            _ => [recovery, efi, msr, windows],
        });
    }

    /// <summary>Le fragment découpe un disque (il est alors modifiable dans l'onglet « Disque », ou seulement en XML).</summary>
    public static bool IsDiskFragment(UnattendFragment fragment)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        return Disks(fragment) is { Count: > 0 };
    }

    /// <summary>Lit un fragment, ou null s'il contient autre chose que ce que l'éditeur de partitions sait écrire.</summary>
    public static PartitionPlan? TryRead(UnattendFragment fragment)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        if (Disks(fragment) is not [var disk])
        {
            return null;
        }

        try
        {
            var plan = Read(disk);

            // Tout réglage que l'éditeur ne connaît pas serait perdu à la première modification.
            return XNode.DeepEquals(Canonical(FragmentXml.Load(plan.ToXml())), Canonical(FragmentXml.Load(fragment.Xml))) ? plan : null;
        }
        catch (Exception ex) when (ex is XmlException or FormatException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>Contenu du fragment.</summary>
    public string ToXml()
    {
        var create = new XElement(Ns + "CreatePartitions");
        var modify = new XElement(Ns + "ModifyPartitions");
        for (var i = 0; i < Partitions.Count; i++)
        {
            var partition = Partitions[i];
            create.Add(Item(
                "CreatePartition",
                Number("Order", i + 1),
                Text("Type", TypeName(partition.Kind)),
                partition.SizeMb is { } size ? Number("Size", size) : Text("Extend", "true")));
            var typeId = partition.Kind == PartitionKind.Recovery ? (IsGpt ? RecoveryGptType : RecoveryMbrType) : partition.TypeId;
            if (partition.Kind is PartitionKind.Msr or PartitionKind.Extended
                || (partition.Format is null && partition.Label is null && partition.Letter is null && typeId is null && !partition.IsActive))
            {
                continue;
            }

            modify.Add(Item(
                "ModifyPartition",
                Number("Order", modify.Elements().Count() + 1),
                Number("PartitionID", i + 1),
                Optional("Format", partition.Format),
                Optional("Label", partition.Label),
                Optional("Letter", partition.Letter),
                Optional("TypeID", typeId),
                partition.IsActive ? Text("Active", "true") : null));
        }

        var windows = Partitions.TakeWhile(p => !p.IsWindows).Count() + 1;
        var component = new XElement(
            Ns + "component",
            new XAttribute("name", "Microsoft-Windows-Setup"),
            new XAttribute(XNamespace.Xmlns + "wcm", Wcm.NamespaceName),
            new XElement(
                Ns + "DiskConfiguration",
                Text("WillShowUI", "OnError"),
                Item("Disk", Number("DiskID", DiskId), Text("WillWipeDisk", WipeDisk ? "true" : "false"), create.HasElements ? create : null, modify.HasElements ? modify : null)),
            windows > Partitions.Count
                ? null
                : new XElement(
                    Ns + "ImageInstall",
                    new XElement(Ns + "OSImage", new XElement(Ns + "InstallTo", Number("DiskID", DiskId), Number("PartitionID", windows)))));
        foreach (var element in component.DescendantsAndSelf())
        {
            element.Name = element.Name.LocalName;
        }

        return component.ToString().ReplaceLineEndings("\r\n");
    }

    private static List<XElement>? Disks(UnattendFragment fragment)
    {
        if (fragment.Pass != UnattendPass.WindowsPE || string.IsNullOrWhiteSpace(fragment.Xml))
        {
            return null;
        }

        try
        {
            return FragmentXml.Load(fragment.Xml).Descendants().Where(e => e.Name.LocalName == "Disk" && e.Parent?.Name.LocalName == "DiskConfiguration").ToList();
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static PartitionPlan Read(XElement disk)
    {
        var target = disk.Ancestors().Last().Descendants().FirstOrDefault(e => e.Name.LocalName == "InstallTo");
        var windows = target is null ? 0 : Integer(target, "PartitionID") ?? 0;
        var created = Children(disk, "CreatePartitions");
        var modified = Children(disk, "ModifyPartitions");
        var partitions = new List<ManualPartition>();
        for (var i = 0; i < created.Count; i++)
        {
            var id = i + 1;
            var settings = modified.FirstOrDefault(m => Integer(m, "PartitionID") == id);
            string? Setting(string name) => settings is null ? null : Value(settings, name);

            var typeId = Setting("TypeID");
            var recovery = typeId is not null && (typeId.Equals(RecoveryGptType, StringComparison.OrdinalIgnoreCase) || typeId.Equals(RecoveryMbrType, StringComparison.OrdinalIgnoreCase));
            var kind = Value(created[i], "Type")?.ToUpperInvariant() switch
            {
                "EFI" => PartitionKind.Efi,
                "MSR" => PartitionKind.Msr,
                "EXTENDED" => PartitionKind.Extended,
                "LOGICAL" => PartitionKind.Logical,
                "PRIMARY" when recovery => PartitionKind.Recovery,
                "PRIMARY" => PartitionKind.Primary,
                _ => throw new FormatException("Type de partition inconnu."),
            };
            partitions.Add(new ManualPartition(
                kind,
                Integer(created[i], "Size"),
                Setting("Format"),
                Setting("Label"),
                Setting("Letter"),
                recovery ? null : typeId,
                IsTrue(Setting("Active")),
                id == windows));
        }

        return new PartitionPlan(Integer(disk, "DiskID") ?? 0, IsTrue(Value(disk, "WillWipeDisk")), partitions);
    }

    /// <summary>Même contenu sans tenir compte des espaces de noms ni des identifiants d'architecture.</summary>
    private static XElement Canonical(XElement element) =>
        new(
            element.Name.LocalName,
            element.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.LocalName is "name" or "action").Select(a => new XAttribute(a.Name.LocalName, a.Value)),
            element.HasElements ? element.Elements().Select(Canonical) : element.Value.Trim().ToUpperInvariant());

    private static string TypeName(PartitionKind kind) => kind switch
    {
        PartitionKind.Efi => "EFI",
        PartitionKind.Msr => "MSR",
        PartitionKind.Extended => "Extended",
        PartitionKind.Logical => "Logical",
        _ => "Primary",
    };

    private static List<XElement> Children(XElement disk, string list) =>
        disk.Elements().FirstOrDefault(e => e.Name.LocalName == list)?.Elements().OrderBy(e => Integer(e, "Order") ?? int.MaxValue).ToList() ?? [];

    private static string? Value(XElement parent, string name) =>
        parent.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() is { Length: > 0 } value ? value : null;

    private static int? Integer(XElement parent, string name) =>
        Value(parent, name) is { } value ? int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture) : null;

    private static bool IsTrue(string? value) => value is not null && value.Equals("true", StringComparison.OrdinalIgnoreCase);

    private static XElement Item(string name, params object?[] content) => new(Ns + name, new XAttribute(Wcm + "action", "add"), content);

    private static XElement Text(string name, string value) => new(Ns + name, value);

    private static XElement Number(string name, int value) => Text(name, value.ToString(CultureInfo.InvariantCulture));

    private static XElement? Optional(string name, string? value) => string.IsNullOrWhiteSpace(value) ? null : Text(name, value.Trim());
}
