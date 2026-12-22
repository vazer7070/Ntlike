using Ntlike.Core.Linux.Images.Disks;
using Ntlike.Core.Linux.Images.FileSystems;

namespace Ntlike.Core.Linux.Images.Probing;

/// <summary>Reconnaît le disque d'un système Linux. Un disque de Windows, sans aucun système de fichiers Linux, n'en est pas un.</summary>
internal static class DiskProbe
{
    public static LinuxImageInfo? Read(ImageSource file)
    {
        var format = VirtualDisk.FormatOf(file);
        using var disk = VirtualDisk.Open(file);
        var partitions = PartitionTable.Read(disk);
        var places = partitions.Count > 0
            ? partitions.Where(p => p.Offset < disk.Length).Select(p => (Name: $"partition-{p.Number}", p.Offset, Length: Math.Min(p.Length, disk.Length - p.Offset))).ToList()
            : [(Name: "disk", Offset: 0L, disk.Length)];
        var systems = places.Select(p => (Place: p, FileSystem: Identify(disk.Slice(p.Offset, p.Length)))).Where(s => s.FileSystem is not null).ToList();
        if (systems.Count == 0)
        {
            return null;
        }

        var image = new LinuxImageInfo { Kind = LinuxImageKind.Disk, Disk = new LinuxDiskInfo(format, disk.Length) { Partitions = partitions } };

        // Le système racine est la plus grande partition qui en a un ; /boot et /home n'ont pas d'os-release.
        foreach (var (place, fileSystem) in systems.Where(s => s.FileSystem == "ext4").OrderByDescending(s => s.Place.Length))
        {
            try
            {
                using var root = LayerOpener.Open([new LinuxLayer(place.Name, place.Offset, place.Length)], l => disk.Slice(l.Offset, l.Size));
                if (root.Find("/etc/os-release") is null && root.Find("/usr/lib/os-release") is null)
                {
                    continue;
                }

                return RootIdentity.Describe(image with { Layers = [new LinuxLayer(place.Name, place.Offset, place.Length) { Format = LinuxLayerFormat.FileSystem }] }, root);
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or EndOfStreamException)
            {
                // Partition illisible : le disque reste reconnu.
            }
        }

        return image;
    }

    /// <summary>Système de fichiers propre à Linux, ou null.</summary>
    private static string? Identify(ImageSource part)
    {
        if (part.Length < 128 * 1024)
        {
            return null;
        }

        var head = part.Read(0, 4096).AsSpan();
        return Ext4.IsExt(part) ? "ext4"
            : head.StartsWith("XFSB"u8) ? "xfs"
            : part.Read(0x10040, 8).AsSpan().SequenceEqual("_BHRfS_M"u8) ? "btrfs"
            : head[512..].StartsWith("LABELONE"u8) ? "lvm"
            : head.StartsWith("LUKS\u00ba\u00be"u8[..4]) ? "luks"
            : null;
    }
}
