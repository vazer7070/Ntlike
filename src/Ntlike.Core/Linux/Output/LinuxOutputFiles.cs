using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Images.Disks;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Output;

/// <summary>Résultats demandés pour une image et chemins de leurs fichiers.</summary>
internal static class LinuxOutputFiles
{
    /// <summary>
    /// Archives à faire. Un système racine ouvert seul garde son format quand le preset ne demande ni archive ni disque : c'est lui, modifié,
    /// que l'utilisateur attend.
    /// </summary>
    public static IReadOnlyList<LinuxArchiveFormat> Archives(LinuxImageInfo image, LinuxOutputOptions options, string source) =>
        options.Archive.Enabled ? options.Archive.Formats
        : image.Kind == LinuxImageKind.RootFileSystem && !options.Disk.Enabled ? [ArchiveOf(image, source)]
        : [];

    /// <summary>Formats de disque à faire ; ceux d'un disque ouvert sont les siens quand rien n'est demandé.</summary>
    public static IReadOnlyList<LinuxDiskFormat> Disks(LinuxImageInfo image, LinuxOutputOptions options) =>
        options.Disk.Enabled ? options.Disk.Formats
        : image.Kind == LinuxImageKind.Disk && !options.Archive.Enabled ? [DiskOf(image)]
        : [];

    /// <summary>Le résultat est une copie modifiée du disque ouvert, avec ses partitions.</summary>
    public static bool IsCopy(LinuxImageInfo image, LinuxOutputOptions options) => image.Kind == LinuxImageKind.Disk && !(options.Disk is { Enabled: true, Rebuild: true });

    public static string DiskPath(LinuxPlanContext context, LinuxTarget target, LinuxDiskFormat format)
    {
        var formats = Disks(context.Image, context.Options.Output);
        var extension = (format == LinuxDiskFormat.VhdFixed && formats.Contains(LinuxDiskFormat.Vhd) ? "-fixe" : string.Empty) + Extension(format);
        return Path(context, target, context.Options.Output.Disk.Path, extension, formats.Count);
    }

    public static string ArchivePath(LinuxPlanContext context, LinuxTarget target, LinuxArchiveFormat format) => Path(
        context, target, context.Options.Output.Archive.Path, Extension(format), Archives(context.Image, context.Options.Output, context.Common.Request.SourcePath).Count);

    /// <summary>Contenu de l'ISO livré à part.</summary>
    public static string ContentPath(LinuxPlanContext context)
    {
        var content = context.Options.Output.Content;
        var extension = content.Format switch { LinuxContentFormat.TarGz => ".tar.gz", LinuxContentFormat.TarZst => ".tar.zst", LinuxContentFormat.Zip => ".zip", _ => string.Empty };
        var path = LinuxMedia.OutputPath(context, content.Path, "-contenu" + extension);
        return extension.Length == 0 || string.IsNullOrEmpty(content.Path) ? path : Named(path, extension);
    }

    public static string Extension(LinuxDiskFormat format) => format switch
    {
        LinuxDiskFormat.Vhdx => ".vhdx",
        LinuxDiskFormat.Vmdk => ".vmdk",
        LinuxDiskFormat.Vdi => ".vdi",
        LinuxDiskFormat.Raw => ".raw",
        LinuxDiskFormat.Vhd or LinuxDiskFormat.VhdFixed => ".vhd",
        _ => ".qcow2",
    };

    public static string Extension(LinuxArchiveFormat format) => format switch
    {
        LinuxArchiveFormat.TarXz => ".tar.xz",
        LinuxArchiveFormat.TarZst => ".tar.zst",
        LinuxArchiveFormat.Tar => ".tar",
        LinuxArchiveFormat.Wsl => ".wsl",
        LinuxArchiveFormat.SquashFs => ".squashfs",
        LinuxArchiveFormat.Folder => ".rootfs",
        _ => ".tar.gz",
    };

    /// <summary>Avec plusieurs systèmes, leur identifiant s'ajoute au nom.</summary>
    private static string Path(LinuxPlanContext context, LinuxTarget target, string? chosen, string extension, int formats)
    {
        var path = LinuxMedia.OutputPath(context, chosen, extension);
        var isOne = Targets(context).Count < 2;
        if (string.IsNullOrEmpty(chosen))
        {
            return isOne ? path : path[..^extension.Length] + "-" + target.Id + extension;
        }

        // Un dossier garde le nom choisi.
        if (isOne && formats < 2 && extension == Extension(LinuxArchiveFormat.Folder))
        {
            return path;
        }

        return Named(path, extension, isOne ? string.Empty : "-" + target.Id);
    }

    /// <summary>
    /// L'extension suit le format : ajoutée au nom qui n'en a pas, mise à la place de celle d'un autre format ; une extension inconnue fait partie
    /// du nom.
    /// </summary>
    private static string Named(string path, string extension, string suffix = "")
    {
        var name = WinPath.GetFileName(path);
        var known = Extensions.FirstOrDefault(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase) && name.Length > e.Length);
        var stem = known is null ? path : path[..^known.Length];
        return $"{stem}{suffix}{(known is not null && (Same(known, extension) || Synonyms.Any(s => Same(s.Extension, extension) && Same(s.Other, known))) ? path[^known.Length..] : extension)}";

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static readonly (string Extension, string Other)[] Synonyms = [(".raw", ".img"), (".tar.gz", ".tgz"), (".tar.xz", ".txz"), (".squashfs", ".sfs")];

    private static readonly string[] Extensions =
        [".tar.gz", ".tar.xz", ".tar.zst", ".tar", ".tgz", ".txz", ".zip", ".wsl", ".squashfs", ".sfs", ".rootfs", ".qcow2", ".vhdx", ".vhd", ".vmdk", ".vdi", ".raw", ".img"];

    /// <summary>Systèmes mis en disque et en archive.</summary>
    public static IReadOnlyList<LinuxTarget> Targets(LinuxPlanContext context)
    {
        var names = context.Options.Output.Variants;
        return context.Targets.Where(t => t.Kind == LinuxTargetKind.Installed && (t.Layers.Count > 0 || context.Image.Kind == LinuxImageKind.Disk) && IsNamed(t, names)).ToList();
    }

    public static bool IsNamed(LinuxTarget target, IReadOnlyCollection<string> names) => names.Count == 0 || names.Any(name =>
        string.Equals(target.Id, name.Trim(), StringComparison.OrdinalIgnoreCase) || string.Equals(target.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)
        || (target.Variant is { } variant && LinuxTargets.IsNamed(variant, name.Trim())));

    /// <summary>Dossiers et fichiers du support qui servent au démarrage par le réseau : noyaux, initramfs et systèmes.</summary>
    public static IReadOnlyList<string> NetworkPaths(LinuxImageInfo image)
    {
        var paths = LinuxBootMenus.Read(image).SelectMany(e => e.Initrds.Append(e.Kernel ?? string.Empty)).Concat(image.Layers.Select(l => l.Path ?? string.Empty))
            .Select(p => p.TrimStart('/')).Where(p => p.Length > 0)
            .Select(p => p.LastIndexOf('/') is > 0 and var at ? p[..at] : p).Append(".disk").Append(".treeinfo").Distinct(StringComparer.Ordinal).ToList();
        return [.. paths.Where(p => !paths.Any(o => o != p && p.StartsWith(o + "/", StringComparison.Ordinal))).Order(StringComparer.Ordinal)];
    }

    /// <summary>Format d'un système racine ouvert seul.</summary>
    public static LinuxArchiveFormat ArchiveOf(LinuxImageInfo image, string source)
    {
        ArgumentNullException.ThrowIfNull(image);
        var name = WinPath.GetFileName(source ?? string.Empty);
        return image.Layers.FirstOrDefault()?.Format switch
        {
            LinuxLayerFormat.Archive => image.Edition == "wsl" ? LinuxArchiveFormat.Wsl
                : EndsWith("xz") ? LinuxArchiveFormat.TarXz
                : EndsWith("zst") ? LinuxArchiveFormat.TarZst
                : EndsWith("tar") ? LinuxArchiveFormat.Tar
                : LinuxArchiveFormat.TarGz,
            LinuxLayerFormat.Directory => LinuxArchiveFormat.Folder,
            _ => LinuxArchiveFormat.SquashFs,
        };

        bool EndsWith(string extension) => name.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
    }

    private static LinuxDiskFormat DiskOf(LinuxImageInfo image) => image.Disk?.Format switch
    {
        DiskFormat.Vhdx => LinuxDiskFormat.Vhdx,
        DiskFormat.Vhd => LinuxDiskFormat.Vhd,
        DiskFormat.Vmdk => LinuxDiskFormat.Vmdk,
        DiskFormat.Vdi => LinuxDiskFormat.Vdi,
        DiskFormat.Raw => LinuxDiskFormat.Raw,
        _ => LinuxDiskFormat.Qcow2,
    };
}
