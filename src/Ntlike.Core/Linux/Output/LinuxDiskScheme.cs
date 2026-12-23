using System.Globalization;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Linux.Output;

/// <summary>Partitions d'un disque produit, telles que les attend <c>ntl_disk_make</c> (<c>host/disk.sh</c>).</summary>
/// <param name="Lines">Une partition ou un volume par ligne.</param>
/// <param name="Group">Groupe LVM ; null sans volume.</param>
/// <param name="IsEncrypted">La dernière partition est chiffrée.</param>
internal sealed record LinuxDiskScheme(IReadOnlyList<string> Lines, string? Group, bool IsEncrypted)
{
    /// <summary>Partitions du preset dont le système de fichiers est à créer.</summary>
    private IReadOnlyList<LinuxPartition> Formatted { get; init; } = [];

    private const string DefaultGroup = "system";

    /// <summary>Systèmes de fichiers qu'un disque produit peut avoir.</summary>
    public static IReadOnlyList<string> FileSystems { get; } = ["ext4", "xfs", "btrfs"];

    /// <summary>Taille des partitions fixes, en Mo.</summary>
    public int FixedMegabytes => Lines.Sum(l => int.TryParse(l.Split('|')[1], NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : 0);

    public static LinuxDiskScheme Of(LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var disk = options.Output.Disk;
        var isInstall = disk.Partitions == LinuxDiskPartitions.Install;
        var storage = LinuxStorage.Of(options.Install);
        if (!isInstall || storage.IsAsked)
        {
            storage = LinuxStorage.Of(new LinuxInstallOptions { FileSystem = disk.FileSystem, SwapMegabytes = Math.Max(0, disk.SwapMegabytes) });
        }

        var lines = new List<string>();
        if (disk.Boot != LinuxDiskBoot.Uefi)
        {
            lines.Add("bios|1||||");
        }

        if (disk.Boot != LinuxDiskBoot.Bios)
        {
            var efi = storage.Volumes.FirstOrDefault(v => v.Kind == LinuxVolumeKind.Efi);
            lines.Add(Line("esp", efi?.Megabytes ?? LinuxStorage.DefaultEfi, "vfat", efi?.Mount is { Length: > 0 } mount ? mount : "/boot/efi", efi?.Partition, "ESP", null));
        }

        // GRUB ne lit pas une racine chiffrée, ni toujours un volume LVM : /boot reste à part. Seul le groupe LVM est chiffré : tout le reste y va.
        var others = storage.Volumes.Where(v => v.Kind is not (LinuxVolumeKind.BiosBoot or LinuxVolumeKind.Efi))
            .Select(v => storage.IsEncrypted && v.Kind != LinuxVolumeKind.Boot ? v with { IsLogical = true } : v).ToList();
        if ((storage.IsEncrypted || others.Any(v => v is { IsLogical: true, Mount: "/" })) && others.All(v => v.Mount != "/boot"))
        {
            lines.Add(Line("part", LinuxStorage.DefaultBoot, "ext4", "/boot", null, "boot", null));
        }

        var names = new HashSet<string>(StringComparer.Ordinal);

        // Ce qui prend le reste en dernier, la racine après tout : au démarrage, c'est elle qui s'agrandit.
        foreach (var volume in others.OrderBy(v => v.IsLogical && v.Mount != "/boot").ThenBy(v => v.Megabytes is null).ThenBy(v => v.Mount == "/"))
        {
            var isLogical = volume.IsLogical && volume.Mount != "/boot";
            var name = Name(volume);
            var system = volume.Kind == LinuxVolumeKind.Swap ? "swap" : FileSystemOf(volume.FileSystem);
            lines.Add(Line(isLogical ? "lv" : "part", volume.Megabytes, system, volume.Kind == LinuxVolumeKind.Swap ? "swap" : volume.Mount, volume.Partition, name, isLogical ? name : null));
        }

        return new LinuxDiskScheme(lines, lines.Any(l => l.StartsWith("lv|", StringComparison.Ordinal)) ? LinuxShell.Slug(storage.Group ?? DefaultGroup) : null, storage.IsEncrypted)
        {
            Formatted = [.. others.Where(v => v.Kind != LinuxVolumeKind.Swap).Select(v => v.Partition).OfType<LinuxPartition>()],
        };

        string Name(LinuxVolume volume)
        {
            var name = LinuxShell.Slug(volume.Name);
            var unique = name;
            for (var n = 2; !names.Add(unique); n++)
            {
                unique = name + n.ToString(CultureInfo.InvariantCulture);
            }

            return unique;
        }
    }

    public bool Uses(LinuxPartition partition) => Formatted.Any(p => ReferenceEquals(p, partition));

    /// <summary>ext4 à la place d'un système de fichiers qu'un disque produit ne peut pas avoir (zfs).</summary>
    public static string FileSystemOf(string? name) => FileSystems.FirstOrDefault(f => f == name?.Trim()) ?? "ext4";

    /// <summary>Un « | » dans une étiquette ou une option décalerait les champs.</summary>
    private static string Line(string kind, int? megabytes, string system, string mount, LinuxPartition? partition, string label, string? volume) => string.Join(
        '|',
        kind,
        megabytes?.ToString(CultureInfo.InvariantCulture),
        system,
        Clean(mount),
        Clean(partition?.Options?.Trim()),
        LinuxShell.Slug(partition?.Label is { Length: > 0 } own ? own : label, 16),
        volume);

    private static string? Clean(string? text) => text is null ? null : string.Concat(text.Where(c => c > ' ' && c is not ('|' or '"' or '\'')));
}
