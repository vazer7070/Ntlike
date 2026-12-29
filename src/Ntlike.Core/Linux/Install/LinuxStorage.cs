using System.Globalization;
using System.Text;
using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Install;

/// <summary>Rôle d'un volume.</summary>
public enum LinuxVolumeKind
{
    /// <summary>Code de GRUB pour un démarrage BIOS sur un disque GPT.</summary>
    BiosBoot,

    Efi,

    Boot,

    Swap,

    /// <summary>Racine et autres systèmes de fichiers.</summary>
    Data,
}

/// <summary>Partition ou volume logique à créer.</summary>
/// <param name="Kind">Rôle.</param>
/// <param name="Mount">Point de montage ; vide pour l'espace d'échange et le code de GRUB.</param>
/// <param name="Megabytes">Taille en Mo ; null = tout le reste.</param>
public sealed record LinuxVolume(LinuxVolumeKind Kind, string Mount, int? Megabytes)
{
    /// <summary>Système de fichiers ; <c>swap</c>, <c>vfat</c> pour la partition EFI, vide pour le code de GRUB.</summary>
    public string FileSystem { get; init; } = string.Empty;

    /// <summary>Volume logique du groupe LVM.</summary>
    public bool IsLogical { get; init; }

    /// <summary>Chiffré : par son propre conteneur, ou par celui du groupe LVM.</summary>
    public bool IsEncrypted { get; init; }

    /// <summary>Numéro du disque, à partir de 1.</summary>
    public int Disk { get; init; } = 1;

    /// <summary>Partition du preset, ou null si NTLike l'ajoute.</summary>
    public LinuxPartition? Partition { get; init; }

    /// <summary>Nom du volume logique : celui du preset, sinon d'après son point de montage.</summary>
    public string Name
    {
        get => _name ?? (Partition?.Name is { Length: > 0 } name ? name
            : Kind == LinuxVolumeKind.Swap ? "swap"
            : Mount is "/" or "" ? "root"
            : Mount.Trim('/').Replace('/', '-'));
        init => _name = value;
    }

    private readonly string? _name;

    /// <summary>Octets d'une étiquette que ce système de fichiers accepte ; null sans limite utile. « mkfs.xfs » s'arrête au lieu de la couper.</summary>
    public int? LabelLimit => FileSystem switch { "xfs" => 12, "ext2" or "ext3" or "ext4" or "jfs" => 16, "vfat" => 11, "swap" => 15, _ => null };

    /// <summary>Étiquette du preset, coupée à cette limite ; null sans étiquette.</summary>
    public string? Label
    {
        get
        {
            var label = Partition?.Label?.Trim() ?? string.Empty;
            while (Encoding.UTF8.GetByteCount(label) > LabelLimit)
            {
                label = label[..^(label.Length > 1 && char.IsLowSurrogate(label[^1]) ? 2 : 1)].TrimEnd();
            }

            return label.Length > 0 ? label : null;
        }
    }
}

/// <summary>Disques et volumes que demande <c>linux.install</c> : un seul calcul pour les réponses de tous les installeurs et pour l'interface.</summary>
public sealed record LinuxStorage
{
    /// <summary>Taille par défaut de la partition EFI, en Mo.</summary>
    public const int DefaultEfi = 512;

    /// <summary>Taille par défaut de <c>/boot</c>, en Mo.</summary>
    public const int DefaultBoot = 1024;

    /// <summary>Taille du <c>/boot</c> d'une racine ZFS, et de son espace d'échange si le preset n'en dit rien : celles de l'installeur d'Ubuntu, en Mo.</summary>
    private const int ZfsBoot = 2048, ZfsSwap = 4096;

    /// <summary>L'installeur pose la question.</summary>
    public bool IsAsked { get; init; }

    /// <summary>Disques, le principal d'abord.</summary>
    public IReadOnlyList<LinuxDiskRule> Disks { get; init; } = [];

    public LinuxRaid Raid { get; init; }

    /// <summary>Le système doit démarrer quand un disque manque.</summary>
    public bool IsRedundant => Raid is LinuxRaid.Raid1 or LinuxRaid.Raid5 or LinuxRaid.Raid6 or LinuxRaid.Raid10;

    /// <summary>
    /// Partitions de démarrage que demande chaque disque d'un RAID redondant ; vide sans lui. Les installeurs de SUSE n'en feraient que sur un disque.
    /// </summary>
    internal IReadOnlyList<LinuxVolume> EachBoot => IsRedundant ? Volumes.Where(v => v.Kind is LinuxVolumeKind.BiosBoot or LinuxVolumeKind.Efi).ToList() : [];

    /// <summary>
    /// Options de montage du preset, séparées par des virgules ; vide sans elles. La partition EFI d'un RAID redondant reçoit en plus « nofail », pour que le
    /// système démarre aussi quand son disque manque.
    /// </summary>
    internal string MountOptions(LinuxVolume volume)
    {
        var options = (volume.Partition?.Options ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return string.Join(',', options.Length > 0 && IsRedundant && volume.Kind == LinuxVolumeKind.Efi && !options.Any(o => o is "nofail" or "noauto") ? [.. options, "nofail"] : options);
    }

    public bool IsEncrypted { get; init; }

    /// <summary>Un groupe LVM reçoit les volumes <see cref="LinuxVolume.IsLogical"/>.</summary>
    public bool HasGroup => Volumes.Any(v => v.IsLogical);

    public string? Group { get; init; }

    /// <summary>Garde les partitions existantes.</summary>
    public bool KeepsExisting { get; init; }

    /// <summary>Partitions et volumes, dans l'ordre du disque.</summary>
    public IReadOnlyList<LinuxVolume> Volumes { get; init; } = [];

    /// <summary>La disposition est celle que tout installeur sait faire seul : une racine sur un disque, en ext4, sans taille imposée.</summary>
    public bool IsPlain { get; init; }

    /// <summary>La racine est un volume ZFS étendu à tous les disques.</summary>
    public bool IsPool { get; init; }

    /// <summary>« / » ou <c>/boot</c> que le chargeur de démarrage d'Anaconda ne lit pas : l'installation s'arrêterait. Null si tout convient.</summary>
    internal LinuxVolume? Unreadable { get; init; }

    /// <summary>Taille minimale du disque principal, en Mo : la somme des tailles données et 5 Go pour ce qui prend le reste.</summary>
    public long MinimumMegabytes => Volumes.Where(v => v.Disk == 1).Sum(v => (long)(v.Megabytes ?? 5000));

    /// <param name="options">Réglages d'une installation.</param>
    /// <param name="installer">Installeur : celui de Debian et ubiquity ne chiffrent que le groupe LVM, où tout volume à chiffrer va alors ; Anaconda veut parfois un <c>/boot</c>.</param>
    /// <param name="distribution">Distribution de l'image, ou null.</param>
    public static LinuxStorage Of(LinuxInstallOptions options, LinuxInstaller installer = LinuxInstaller.None, string? distribution = null)
    {
        var storage = Layout(options, installer);
        if (installer != LinuxInstaller.Anaconda || options.Bootloader?.Trim() == "none" || (storage.Volumes.FirstOrDefault(v => v.Kind == LinuxVolumeKind.Boot) ?? storage.Volumes.FirstOrDefault(v => v.Mount == "/")) is not { } start || IsReadable(start))
        {
            return storage;
        }

        if (start.Kind == LinuxVolumeKind.Boot || options.BootMegabytes is not null)
        {
            return storage with { Unreadable = start };
        }

        var first = storage.Volumes.TakeWhile(v => v.Kind is LinuxVolumeKind.BiosBoot or LinuxVolumeKind.Efi).ToList();
        return storage with { Volumes = [.. first, new LinuxVolume(LinuxVolumeKind.Boot, "/boot", DefaultBoot) { FileSystem = "ext4" }, .. storage.Volumes.Skip(first.Count)] };

        // « stage2 » de la classe GRUB2 d'Anaconda : une partition, un RAID 1 ou un sous-volume btrfs, en clair. /boot est toujours en RAID 1.
        bool IsReadable(LinuxVolume volume) => volume is { IsLogical: false, IsEncrypted: false }
            && (volume.Kind == LinuxVolumeKind.Boot || storage.Raid is LinuxRaid.None or LinuxRaid.Raid1)
            && (volume.FileSystem is "ext2" or "ext3" or "ext4" or "xfs" || (volume.FileSystem == "btrfs" && distribution != "rhel"));
    }

    private static LinuxStorage Layout(LinuxInstallOptions options, LinuxInstaller installer)
    {
        ArgumentNullException.ThrowIfNull(options);
        var isEncrypted = options.DiskPassphrase is { IsEmpty: false };
        var disks = new[] { options.Disk }.Concat(options.MoreDisks.Where(d => !string.IsNullOrWhiteSpace(d))).Select(LinuxDiskRule.Parse).ToList();
        var group = string.IsNullOrWhiteSpace(options.VolumeGroup) ? null : options.VolumeGroup.Trim();
        var storage = new LinuxStorage
        {
            IsAsked = options.Layout == LinuxDiskLayout.Ask,
            Disks = disks,
            Raid = disks.Count > 1 ? options.Raid : LinuxRaid.None,
            IsEncrypted = isEncrypted,
            Group = group,
            KeepsExisting = options.KeepExisting || (options.Layout == LinuxDiskLayout.Custom && options.Partitions.Any(p => p.Keep || !string.IsNullOrWhiteSpace(p.Device))),
        };
        if (storage.IsAsked)
        {
            return storage;
        }

        var isCustom = options.Layout == LinuxDiskLayout.Custom && options.Partitions.Count > 0;
        var root = string.IsNullOrWhiteSpace(options.FileSystem) ? "ext4" : options.FileSystem.Trim();

        // L'installeur d'Ubuntu pose ZFS seul, ou sur les partitions que NTLike décrit ; son GRUB veut alors aussi /boot en ZFS.
        var isUbuntu = installer is LinuxInstaller.Subiquity or LinuxInstaller.DesktopProvision;
        var isPlainZfs = isUbuntu && root == "zfs" && disks.Count == 1 && !isCustom;
        var isPool = isUbuntu && root == "zfs" && disks.Count > 1 && storage.Raid == LinuxRaid.None && !isCustom && !isEncrypted;
        var hasGroup = isEncrypted || (options.Layout == LinuxDiskLayout.Lvm && !isPool) || (isCustom && (group is not null || options.Partitions.Any(p => p.Lvm == true))) || (disks.Count > 1 && storage.Raid == LinuxRaid.None && !isCustom && !isPool);
        var encryptsGroupOnly = isEncrypted && (installer is LinuxInstaller.DebianInstaller or LinuxInstaller.Ubiquity);
        var volumes = new List<LinuxVolume>();
        if (options.Firmware != LinuxFirmware.Uefi)
        {
            volumes.Add(new LinuxVolume(LinuxVolumeKind.BiosBoot, string.Empty, 1));
        }

        if (options.Firmware != LinuxFirmware.Bios && !HasMount("/boot/efi"))
        {
            volumes.Add(new LinuxVolume(LinuxVolumeKind.Efi, "/boot/efi", options.EfiMegabytes ?? DefaultEfi) { FileSystem = "vfat" });
        }

        var boot = options.BootMegabytes ?? (isEncrypted ? DefaultBoot : 0);
        if (boot > 0 && !HasMount("/boot"))
        {
            volumes.Add(new LinuxVolume(LinuxVolumeKind.Boot, "/boot", boot) { FileSystem = "ext4" });
        }

        var hasZfsRoot = isUbuntu && !isPlainZfs && (isCustom ? options.Partitions.Any(p => p.Mount?.Trim() == "/" && (string.IsNullOrWhiteSpace(p.FileSystem) ? root : p.FileSystem.Trim()) == "zfs") : root == "zfs");
        if (hasZfsRoot)
        {
            volumes = volumes.ConvertAll(v => v.Kind == LinuxVolumeKind.Boot ? v with { FileSystem = "zfs" } : v);
            if (boot <= 0 && !HasMount("/boot"))
            {
                volumes.Add(new LinuxVolume(LinuxVolumeKind.Boot, "/boot", ZfsBoot) { FileSystem = "zfs" });
            }
        }

        // Aucun fichier d'échange ne tient sur ZFS.
        var swap = options.SwapMegabytes ?? (hasZfsRoot && !isCustom ? ZfsSwap : 0);
        if (hasZfsRoot && isCustom && swap > 0 && !options.Partitions.Any(p => p.Mount?.Trim() is "swap" or "none"))
        {
            volumes.Add(new LinuxVolume(LinuxVolumeKind.Swap, string.Empty, swap) { FileSystem = "swap", IsEncrypted = isEncrypted });
        }

        if (!isCustom)
        {
            if (swap > 0)
            {
                volumes.Add(new LinuxVolume(LinuxVolumeKind.Swap, string.Empty, swap) { FileSystem = "swap", IsLogical = hasGroup, IsEncrypted = isEncrypted });
            }

            volumes.Add(new LinuxVolume(LinuxVolumeKind.Data, "/", null) { FileSystem = root, IsLogical = hasGroup, IsEncrypted = isEncrypted });
            return storage with
            {
                Volumes = volumes,
                IsPool = isPool,
                IsPlain = isPlainZfs || root is "ext4" or "zfs" && disks.Count == 1 && options is { Firmware: LinuxFirmware.Automatic, EfiMegabytes: null, BootMegabytes: null, VolumeGroup: null or "" },
            };
        }

        foreach (var partition in options.Partitions)
        {
            var mount = (partition.Mount ?? string.Empty).Trim();
            var kind = mount is "swap" or "none" ? LinuxVolumeKind.Swap : mount == "/boot/efi" ? LinuxVolumeKind.Efi : mount == "/boot" ? LinuxVolumeKind.Boot : LinuxVolumeKind.Data;
            var isNew = string.IsNullOrWhiteSpace(partition.Device);

            // La partition EFI et /boot sont lus par le chargeur de démarrage, avant LVM et le chiffrement.
            var isPlain = kind is not (LinuxVolumeKind.Data or LinuxVolumeKind.Swap);
            volumes.Add(new LinuxVolume(kind, kind == LinuxVolumeKind.Swap ? string.Empty : mount, partition.Megabytes is > 0 ? partition.Megabytes : null)
            {
                FileSystem = kind switch
                {
                    LinuxVolumeKind.Swap => "swap",
                    LinuxVolumeKind.Efi => "vfat",
                    LinuxVolumeKind.Boot when hasZfsRoot => "zfs",
                    _ => string.IsNullOrWhiteSpace(partition.FileSystem) ? (kind == LinuxVolumeKind.Boot ? "ext4" : root) : partition.FileSystem.Trim(),
                },
                IsLogical = !isPlain && isNew && (encryptsGroupOnly || (partition.Lvm ?? (hasGroup && (isEncrypted || group is not null)))),

                // Chiffrer un contenu gardé l'effacerait.
                IsEncrypted = isEncrypted && !isPlain && (isNew || !partition.Keep),
                Disk = Math.Clamp(partition.Disk, 1, disks.Count),
                Partition = partition,
            });
        }

        // Une partition existante garde sa place ; ce qui prend le reste passe à la fin de son disque ou de son groupe.
        // Deux volumes du même nom arrêteraient l'installeur.
        var names = new HashSet<string>(StringComparer.Ordinal);
        return storage with { Volumes = volumes.OrderBy(v => v.IsLogical).ThenBy(v => v.IsLogical ? 0 : v.Disk).ThenBy(v => v.Megabytes is null).Select(Named).ToList() };

        LinuxVolume Named(LinuxVolume volume)
        {
            if (!volume.IsLogical && volume.FileSystem != "zfs")
            {
                return volume;
            }

            var name = volume.Name;
            for (var number = 2; !names.Add(name); number++)
            {
                name = string.Create(CultureInfo.InvariantCulture, $"{volume.Name}-{number}");
            }

            return name == volume.Name ? volume : volume with { Name = name };
        }

        bool HasMount(string path) => isCustom && options.Partitions.Any(p => p.Mount?.Trim() == path);
    }
}
