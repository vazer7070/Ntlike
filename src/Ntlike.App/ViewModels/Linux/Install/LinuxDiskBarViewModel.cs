using System.Globalization;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;

namespace Ntlike.App.ViewModels.Linux.Install;

/// <summary>Partie d'un disque.</summary>
/// <param name="Title">Point de montage ou rôle.</param>
/// <param name="Size">Taille affichée.</param>
/// <param name="Weight">Largeur relative.</param>
/// <param name="Kind">Rôle, qui donne la couleur.</param>
public sealed record LinuxDiskPart(string Title, string Size, double Weight, LinuxVolumeKind Kind)
{
    /// <summary>Volume logique.</summary>
    public bool IsLogical { get; init; }

    /// <summary>Contenu gardé.</summary>
    public bool IsKept { get; init; }

    public string ToolTip { get; init; } = string.Empty;
}

/// <summary>Disque tel que l'installation le laissera, en une barre.</summary>
/// <param name="Title">Disque et façon de le choisir.</param>
/// <param name="Parts">Parties, dans l'ordre du disque.</param>
public sealed record LinuxDiskBarViewModel(string Title, IReadOnlyList<LinuxDiskPart> Parts)
{
    /// <summary>Barres d'un partitionnement ; vide si l'installeur pose la question.</summary>
    /// <param name="options">Réglages.</param>
    /// <param name="installer">Installeur de l'image ouverte.</param>
    /// <param name="distribution">Sa distribution.</param>
    public static IReadOnlyList<LinuxDiskBarViewModel> Of(LinuxInstallOptions options, LinuxInstaller installer = LinuxInstaller.None, string? distribution = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var storage = LinuxStorage.Of(options, installer, distribution);
        if (storage.IsAsked)
        {
            return [];
        }

        // Un RAID ou un groupe LVM sans place imposée emploie tous ses disques d'un bloc.
        var isOne = storage.Raid != LinuxRaid.None || storage.Disks.Count == 1 || storage.Volumes.All(v => v.Disk == 1);
        return isOne
            ? [new LinuxDiskBarViewModel(TitleOf(storage), PartsOf(storage, storage.Volumes))]
            : [.. storage.Disks.Select((d, i) => new LinuxDiskBarViewModel(Describe(d), PartsOf(storage, storage.Volumes.Where(v => v.Disk == i + 1))))];
    }

    /// <summary>Façon de choisir un disque, en français.</summary>
    public static string Describe(LinuxDiskRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return rule.Choice switch
        {
            LinuxDiskChoice.Largest => "Le plus grand disque",
            LinuxDiskChoice.Smallest => "Le plus petit disque",
            LinuxDiskChoice.Ssd => "Le plus grand SSD",
            LinuxDiskChoice.HardDisk => "Le plus grand disque à plateaux",
            LinuxDiskChoice.First => "Le premier disque",
            LinuxDiskChoice.Path => rule.Value,
            _ => $"Disque « {rule.Value} »",
        };
    }

    /// <summary>Taille en Mo, Go ou To.</summary>
    public static string Describe(int? megabytes)
    {
        return megabytes switch
        {
            null => "Le reste",
            >= 1024 * 1024 => Format(1024 * 1024, "To"),
            >= 1024 => Format(1024, "Go"),
            _ => $"{megabytes} Mo",
        };

        string Format(int unit, string name) => (megabytes!.Value / (double)unit).ToString("0.#", CultureInfo.GetCultureInfo("fr-FR")) + " " + name;
    }

    private static string TitleOf(LinuxStorage storage)
    {
        var disks = string.Join(" + ", storage.Disks.Select(Describe));
        return storage.Raid == LinuxRaid.None ? disks : $"{storage.Raid.ToString().ToUpperInvariant().Replace("RAID", "RAID ", StringComparison.Ordinal)} : {disks}";
    }

    private static List<LinuxDiskPart> PartsOf(LinuxStorage storage, IEnumerable<LinuxVolume> volumes)
    {
        var parts = volumes.Select(v => new LinuxDiskPart(Name(v), v.Kind == LinuxVolumeKind.BiosBoot ? string.Empty : Describe(v.Megabytes), Weight(v), v.Kind)
        {
            IsLogical = v.IsLogical,
            IsKept = v.Partition is { Keep: true },
            ToolTip = string.Join(", ", new[]
            {
                v.Kind == LinuxVolumeKind.BiosBoot ? "Démarrage BIOS, 1 Mo" : v.FileSystem,
                v.IsLogical ? "LVM" + (storage.Group is { } group ? " " + group : string.Empty) : null,
                v.IsEncrypted ? "chiffré" : null,
                v.Partition is { Keep: true } ? "contenu gardé" : null,
            }.Where(t => !string.IsNullOrEmpty(t))),
        }).ToList();
        if (storage.KeepsExisting)
        {
            parts.Insert(0, new LinuxDiskPart("Existant", "Gardé", 30, LinuxVolumeKind.Data) { IsKept = true, ToolTip = "Partitions déjà sur le disque" });
        }

        return parts;
    }

    private static string Name(LinuxVolume volume) => volume.Kind switch
    {
        LinuxVolumeKind.BiosBoot => "BIOS",
        LinuxVolumeKind.Efi => "EFI",
        LinuxVolumeKind.Swap => "Échange",
        _ => volume.Mount,
    };

    /// <summary>Les tailles vont de 1 Mo à plusieurs To : seul leur ordre de grandeur se voit.</summary>
    private static double Weight(LinuxVolume volume) => volume.Kind == LinuxVolumeKind.BiosBoot ? 0 : volume.Megabytes is { } size ? 6 + (3 * Math.Log2(1 + (size / 512.0))) : 40;
}
