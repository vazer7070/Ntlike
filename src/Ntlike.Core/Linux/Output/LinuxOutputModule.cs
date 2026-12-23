using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Linux.Output;

/// <summary>Résultats (<c>linux.output</c>). Les étapes viennent de <see cref="LinuxRootOutputs"/> et du type d'image.</summary>
public sealed partial class LinuxOutputModule : LinuxModule
{
    private const string Disk = "linux.output.disk";
    private const string Archive = "linux.output.archive";
    private const string Content = "linux.output.content";

    public override string Section => "output";

    public static string NameOf(LinuxDiskFormat format) => format switch
    {
        LinuxDiskFormat.Vhdx => "VHDX",
        LinuxDiskFormat.Vmdk => "VMDK",
        LinuxDiskFormat.Vdi => "VDI",
        LinuxDiskFormat.Raw => "brut",
        LinuxDiskFormat.Vhd => "VHD",
        LinuxDiskFormat.VhdFixed => "VHD fixe",
        _ => "qcow2",
    };

    public static string NameOf(LinuxArchiveFormat format) => format switch
    {
        LinuxArchiveFormat.TarXz => "Archive tar.xz",
        LinuxArchiveFormat.TarZst => "Archive tar.zst",
        LinuxArchiveFormat.Tar => "Archive tar",
        LinuxArchiveFormat.Wsl => "Distribution WSL",
        LinuxArchiveFormat.SquashFs => "Squashfs",
        LinuxArchiveFormat.Folder => "Dossier du système",
        _ => "Archive tar.gz",
    };

    /// <summary>Extension des fichiers de ce format.</summary>
    public static string ExtensionOf(LinuxDiskFormat format) => LinuxOutputFiles.Extension(format);

    /// <summary>Extension des fichiers de ce format.</summary>
    public static string ExtensionOf(LinuxArchiveFormat format) => LinuxOutputFiles.Extension(format);

    public override IEnumerable<string> Describe(LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var output = options.Output;
        return
        [
            .. output.Disk.Enabled ? ["disque " + string.Join(", ", output.Disk.Formats.Select(NameOf))] : Array.Empty<string>(),
            .. output.Archive.Enabled ? output.Archive.Formats.Select(f => char.ToLowerInvariant(NameOf(f)[0]) + NameOf(f)[1..]) : [],
            .. output.Content.Enabled ? ["contenu de l'ISO"] : Array.Empty<string>(),
        ];
    }

    public override void Check(LinuxCheckContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var output = context.Options.Output;
        var image = context.Image;
        if (output.Disk.Enabled)
        {
            CheckDisk(context, output.Disk);
        }

        if (output.Archive.Enabled && output.Archive.Formats.Contains(LinuxArchiveFormat.Wsl))
        {
            var wsl = output.Archive.Wsl;
            if (wsl.Name?.Trim() is { Length: > 0 } name && !WslName().IsMatch(name))
            {
                context.Warn("NTL-LOUT-107", Archive + ".wsl.name", $"Windows peut refuser le nom « {name} ».", "Lettres sans accent, chiffres, « . », « _ » et « - ».");
            }

            if (wsl.Icon?.Trim() is { Length: > 0 } icon && !icon.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
            {
                context.Warn("NTL-LOUT-108", Archive + ".wsl.icon", "Windows n'affiche qu'une icône .ico.");
            }
        }

        if (output.Content is { Enabled: true, SplitMegabytes: < 0 })
        {
            context.Error("NTL-LOUT-109", Content + ".splitMegabytes", "Taille impossible.");
        }

        if (image is null)
        {
            return;
        }

        if (!image.HasRoot)
        {
            foreach (var (isEnabled, path) in new[] { (output.Disk.Enabled, Disk), (output.Archive.Enabled, Archive) })
            {
                if (isEnabled)
                {
                    context.Warn("NTL-LOUT-105", path + ".enabled", "Cette image installe son système : ni disque ni archive.");
                }
            }

            return;
        }

        if (output.Content.Enabled && image is { Kind: LinuxImageKind.RootFileSystem or LinuxImageKind.Disk })
        {
            context.Warn("NTL-LOUT-112", Content + ".enabled", "Cette image n'est pas une ISO : aucun contenu à livrer.");
        }

        if (output.Disk.Enabled || output.Archive.Enabled)
        {
            var systems = LinuxTargets.Of(image, context.Options.Image).Where(t => t.Kind == LinuxTargetKind.Installed).ToList();
            for (var i = 0; i < output.Variants.Count; i++)
            {
                if (systems.Count > 0 && !systems.Any(t => LinuxOutputFiles.IsNamed(t, [output.Variants[i]])))
                {
                    context.Warn(
                        "NTL-LOUT-106", PresetPath.Index("linux.output.variants", i), $"Système absent de l'image : {output.Variants[i]}.",
                        "Dans l'image : " + string.Join(", ", systems.Select(t => t.Variant?.Id ?? t.Id)) + ".");
                }
            }
        }

        var identity = context.Options.Identity;
        var hasRoot = identity.RootPassword is { IsEmpty: false } || identity.RootSshKeys.Count > 0;
        if (output.Disk.Enabled && image.Installer != LinuxInstaller.None && !hasRoot && !identity.Accounts.Any(LinuxAccounts.IsOrdinary))
        {
            context.Warn("NTL-LOUT-113", Disk + ".enabled", "Aucun compte : personne ne pourra ouvrir de session sur ce disque.");
        }
    }

    private static void CheckDisk(LinuxCheckContext context, LinuxDiskOutput disk)
    {
        if (disk.Gigabytes is < 1 or > 65536)
        {
            context.Error("NTL-LOUT-101", Disk + ".gigabytes", "Taille impossible.", "De 1 à 65536 Go.");
        }

        if (context.Image is { } image && LinuxOutputFiles.IsCopy(image, context.Options.Output))
        {
            CheckCopy(context, disk);
            return;
        }

        if (disk.SwapMegabytes < 0)
        {
            context.Error("NTL-LOUT-102", Disk + ".swapMegabytes", "Taille impossible.");
        }

        var install = context.Options.Install;
        var scheme = LinuxDiskScheme.Of(context.Options);
        if (disk.Partitions == LinuxDiskPartitions.Simple)
        {
            CheckFileSystem(context, disk.FileSystem, Disk + ".fileSystem");
        }
        else
        {
            var storage = LinuxStorage.Of(install);
            var lost = new[]
            {
                storage.IsAsked ? "choix laissé à l'installeur : partitions simples" : null,
                storage.Disks.Count > 1 ? "un seul disque" : null,
                storage.Raid != LinuxRaid.None ? "sans RAID" : null,
                storage.KeepsExisting ? "partitions existantes refaites" : null,
                install.Tpm ? "sans TPM" : null,
            }.OfType<string>().ToList();
            if (lost.Count > 0)
            {
                context.Warn("NTL-LOUT-104", Disk + ".partitions", "Le disque ne reprend pas toute l'installation.", $"Il est fait ainsi : {string.Join(", ", lost)}.");
            }

            CheckFileSystem(context, install.FileSystem, "linux.install.fileSystem");
            for (var i = 0; i < install.Partitions.Count; i++)
            {
                if (scheme.Uses(install.Partitions[i]))
                {
                    CheckFileSystem(context, install.Partitions[i].FileSystem, PresetPath.Index("linux.install.partitions", i) + ".fileSystem");
                }
            }

            if (scheme.IsEncrypted)
            {
                context.Info("NTL-LOUT-110", Disk + ".partitions", "Chiffré, le fichier du disque prend toute sa taille.");
            }
        }

        if (disk.Gigabytes is { } size && size * 1024L < scheme.FixedMegabytes + 1024)
        {
            context.Error("NTL-LOUT-111", Disk + ".gigabytes", $"Disque trop petit : ses partitions prennent {scheme.FixedMegabytes.ToString(CultureInfo.InvariantCulture)} Mo.");
        }
    }

    /// <summary>Réglages d'un disque neuf, sans effet sur la copie d'un disque.</summary>
    private static void CheckCopy(LinuxCheckContext context, LinuxDiskOutput disk)
    {
        var isInstall = disk.Partitions == LinuxDiskPartitions.Install;
        var lost = new[]
        {
            isInstall && context.Options.Install.DiskPassphrase is { IsEmpty: false } ? "chiffrement" : null,
            isInstall ? "partitions de l'installation" : null,
            !isInstall && LinuxDiskScheme.FileSystemOf(disk.FileSystem) != "ext4" ? disk.FileSystem.Trim() : null,
            !isInstall && disk.SwapMegabytes != 0 ? "partition d'échange" : null,
            disk.Boot switch { LinuxDiskBoot.Uefi => "UEFI seul", LinuxDiskBoot.Bios => "BIOS seul", _ => null },
        }.OfType<string>().ToList();
        if (lost.Count > 0)
        {
            context.Warn("NTL-LOUT-114", Disk + ".rebuild", "La copie garde les partitions de l'image.", $"Sans effet : {string.Join(", ", lost)}. Il faut refaire les partitions.");
        }
    }

    private static void CheckFileSystem(LinuxCheckContext context, string? name, string path)
    {
        if (!string.IsNullOrWhiteSpace(name) && LinuxDiskScheme.FileSystemOf(name) != name.Trim())
        {
            context.Warn("NTL-LOUT-103", path, $"Pas de « {name.Trim()} » sur un disque produit : ext4 à la place.");
        }
    }

    [GeneratedRegex("^[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex WslName();
}
