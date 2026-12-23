namespace Ntlike.Core.Linux.Images.Probing;

/// <summary>Petits textes d'un support qu'un plan réécrit ou consulte : menus de démarrage, catalogue des variantes, descriptions.</summary>
internal static class BootTexts
{
    /// <summary>Une liste de sommes plus longue se refait sans être montrée.</summary>
    private const int MaxChecksums = 256 * 1024;

    /// <summary>Total gardé en mémoire.</summary>
    private const long MaxTotal = 16 * 1024 * 1024;

    private const int MaxDepth = 6;

    private static readonly string[] Files =
    [
        ".disk/info", ".disk/cd_type", ".disk/mini-info", ".disk/base_installable", ".treeinfo", ".discinfo", ".cd-info", "media.1/media", "loader/loader.conf",
        "autoinstall.yaml", "autoinst.xml", "ks.cfg",
    ];

    public static IReadOnlyDictionary<string, string> Read(ImageMedia media)
    {
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        long total = 0;
        foreach (var item in Candidates(media))
        {
            if (!texts.ContainsKey(item.Path) && total + item.Size <= MaxTotal && media.ReadText(item) is { } text && !text.Contains('\0'))
            {
                texts.Add(item.Path, text);
                total += item.Size;
            }
        }

        return texts;
    }

    /// <summary>Fichiers des dossiers d'isolinux et de syslinux, où le menu cherche ses modules.</summary>
    public static IReadOnlyList<string> ListBootFiles(ImageMedia media)
    {
        var files = new List<string>();
        foreach (var folder in Folders(media))
        {
            var items = media.List(folder);
            if (folder[(folder.LastIndexOf('/') + 1)..].ToLowerInvariant() is "isolinux" or "syslinux" || HasSyslinux(items))
            {
                files.AddRange(items.Where(i => !i.IsDirectory).Select(i => i.Path));
            }
        }

        return files;
    }

    private static IEnumerable<MediaItem> Candidates(ImageMedia media)
    {
        foreach (var file in Files)
        {
            if (media.Find(file) is { IsDirectory: false } item)
            {
                yield return item;
            }
        }

        foreach (var item in media.List(string.Empty).Where(i => i.IsDirectory && i.Name.StartsWith("casper", StringComparison.OrdinalIgnoreCase)))
        {
            if (media.Find(item.Path + "/install-sources.yaml") is { IsDirectory: false } sources)
            {
                yield return sources;
            }
        }

        foreach (var folder in Folders(media))
        {
            foreach (var item in media.List(folder).Where(i => !i.IsDirectory && (i.Name.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase) || i.Name.EndsWith(".conf", StringComparison.OrdinalIgnoreCase))))
            {
                yield return item;
            }
        }

        foreach (var item in media.List("preseed").Where(i => !i.IsDirectory))
        {
            yield return item;
        }

        foreach (var suite in media.List("dists").Where(i => i.IsDirectory))
        {
            if (media.Find(suite.Path + "/Release") is { IsDirectory: false } release)
            {
                yield return release;
            }
        }

        if (media.Find("md5sum.txt") is { IsDirectory: false, Size: <= MaxChecksums } checksums)
        {
            yield return checksums;
        }
    }

    /// <summary>Dossiers où se trouvent les menus ; la racine en est un sur les petites images de l'installeur Debian.</summary>
    private static IEnumerable<string> Folders(ImageMedia media) =>
        Folders(media, string.Empty, 0).Concat(HasSyslinux(media.List(string.Empty)) ? [string.Empty] : []);

    private static bool HasSyslinux(IReadOnlyList<MediaItem> items) => items.Any(i => i.Name.ToLowerInvariant() is "isolinux.cfg" or "syslinux.cfg" or "isolinux.bin");

    /// <summary>Dossiers de démarrage du support, et leurs sous-dossiers.</summary>
    private static IEnumerable<string> Folders(ImageMedia media, string folder, int depth)
    {
        foreach (var item in media.List(folder).Where(i => i.IsDirectory))
        {
            var isBoot = depth > 0 || item.Name.ToLowerInvariant() is "boot" or "efi" or "isolinux" or "syslinux" or "loader" or "grub" or "grub2";
            if (!isBoot || depth > MaxDepth)
            {
                continue;
            }

            yield return item.Path;
            foreach (var child in Folders(media, item.Path, depth + 1))
            {
                yield return child;
            }
        }
    }
}
