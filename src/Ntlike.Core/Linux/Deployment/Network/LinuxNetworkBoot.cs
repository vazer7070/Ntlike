using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Deployment.Network;

/// <summary>Fichiers du support dont le poste a besoin une fois le noyau démarré.</summary>
public enum LinuxNetworkFiles
{
    /// <summary>L'ISO entière, téléchargée en mémoire.</summary>
    WholeImage,

    /// <summary>Tous les fichiers de l'image, un par un.</summary>
    Tree,

    /// <summary>Rien de l'image : l'installeur prend ses paquets sur un miroir.</summary>
    None,
}

/// <summary>Entrée du menu d'une image, prête pour iPXE.</summary>
/// <param name="Title">Titre du menu.</param>
/// <param name="Kernel">Chemin du noyau sous l'adresse servie.</param>
/// <param name="Initrds">Chemins des initrd.</param>
/// <param name="Arguments">Paramètres du noyau ; <c>${ntl-url}</c> est l'adresse servie.</param>
/// <param name="Installed">Paramètres donnés au système installé, après « --- ».</param>
/// <param name="IsDefault">Entrée que l'image démarre seule.</param>
public sealed record LinuxNetworkEntry(string Title, string Kernel, IReadOnlyList<string> Initrds, IReadOnlyList<string> Arguments, IReadOnlyList<string> Installed, bool IsDefault);

/// <summary>Miroir et proxy du preset, que l'installeur Debian doit employer aussi par le réseau.</summary>
/// <remarks>Classe et non enregistrement : <c>ToString</c> ne montre pas le mot de passe du proxy.</remarks>
/// <param name="url">Adresse du miroir ; null = celui de la distribution.</param>
/// <param name="proxy">Adresse complète du proxy, ou null.</param>
public sealed class LinuxNetworkMirror(string? url, string? proxy)
{
    public string? Url { get; } = url;

    public string? Proxy { get; } = proxy;
}

/// <summary>Traduit les menus de démarrage d'une image pour une installation par le réseau, sans rien lire ni écrire.</summary>
public static partial class LinuxNetworkBoot
{
    /// <summary>Nom de l'ISO à l'adresse servie.</summary>
    public const string ImageName = "image.iso";

    /// <summary>Dossier du noyau et de l'initrd prévus pour le réseau, quand ceux de l'image ne conviennent pas.</summary>
    public const string BootFolder = "netboot";

    /// <summary>Adresse servie, dans le script iPXE.</summary>
    public const string Url = "${ntl-url}";

    /// <summary>« hd:LABEL=…:/ntlike/auto.ks », « device://dev/disk/…/auto.xml », « /run/archiso/bootmnt/ntlike/auto.sh » : fichier du support, et pas de la session live.</summary>
    [GeneratedRegex(@"^(?:(?:hd:[^/]*:|cdrom:|cd:|usb:|file:)(?://)?|(?:device|label):(?://)?[^/]*)(?:/run/(?:install/repo|initramfs/live)|/mnt/install/repo|/cdrom|/run/archiso/bootmnt)?(?!/*run/)(/.+)$|^/run/archiso/bootmnt(/.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex OnMedia();

    /// <summary>Vrai si cette image s'installe ou démarre par le réseau.</summary>
    public static bool IsSupported(LinuxImageInfo image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return image.Kind is not (LinuxImageKind.RootFileSystem or LinuxImageKind.Disk);
    }

    /// <summary>Ce que le poste lit après le démarrage.</summary>
    public static LinuxNetworkFiles FilesOf(LinuxImageInfo image, LinuxNetworkSource source)
    {
        ArgumentNullException.ThrowIfNull(image);
        return image.Kind switch
        {
            LinuxImageKind.DebianInstaller => LinuxNetworkFiles.None,
            LinuxImageKind.Casper when source == LinuxNetworkSource.Http => LinuxNetworkFiles.WholeImage,
            _ => LinuxNetworkFiles.Tree,
        };
    }

    /// <summary>Vrai si le système passe par NFS : les autres installeurs ne lisent leur support que par le web.</summary>
    public static bool UsesNfs(LinuxImageInfo image, LinuxNetworkSource source) =>
        source == LinuxNetworkSource.Nfs && image.Kind is (LinuxImageKind.Casper or LinuxImageKind.DebianLive or LinuxImageKind.Archiso);

    /// <summary>Entrées de l'image qui la démarrent, dans l'ordre de ses menus ; l'une d'elles est par défaut.</summary>
    /// <param name="image">Image servie, avec ses menus.</param>
    /// <param name="options">Choix de <c>deployment.pxe.linux</c>.</param>
    /// <param name="nfs">Partage <c>serveur:/dossier</c>, avec NFS.</param>
    /// <param name="mirror">Miroir et proxy du preset, pour l'installeur Debian.</param>
    public static IReadOnlyList<LinuxNetworkEntry> Entries(LinuxImageInfo image, LinuxNetworkOptions options, string? nfs, LinuxNetworkMirror? mirror = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(options);
        var entries = LinuxBootMenus.Read(image).Where(e => e.StartsImage).ToList();
        if (entries.Count == 0)
        {
            return [];
        }

        var wanted = options.Entry is { Length: > 0 } name
            ? entries.FirstOrDefault(e => Wildcard.IsMatch(e.Title, name.Trim()))
            : entries.FirstOrDefault(e => e.IsDefault);
        wanted ??= entries[0];
        return entries.Select(e => Adapt(image, e, options, nfs, mirror) with { IsDefault = ReferenceEquals(e, wanted) }).ToList();
    }

    private static LinuxNetworkEntry Adapt(LinuxImageInfo image, LinuxMenuEntry entry, LinuxNetworkOptions options, string? nfs, LinuxNetworkMirror? mirror)
    {
        var words = entry.Parameters.Where(p => !p.StartsWith("initrd=", StringComparison.Ordinal) && !p.StartsWith("BOOT_IMAGE=", StringComparison.Ordinal)).ToList();
        var (kernel, initrds) = (Trim(entry.Kernel!), entry.Initrds.Select(Trim).ToList());
        var isNfs = UsesNfs(image, options.Source) && nfs is not null;

        // La carte qui vient de démarrer, quand le poste en a plusieurs.
        List<string> added = ["BOOTIF=01-${netX/mac:hexhyp}"];
        switch (image.Kind)
        {
            case LinuxImageKind.Casper:
                // cloud-init prendrait « url= » pour l'adresse de sa configuration et téléchargerait l'ISO une seconde fois.
                added.AddRange(isNfs ? ["ip=dhcp", "netboot=nfs", "nfsroot=" + nfs] : ["ip=dhcp", $"url={Url}/{ImageName}", "cloud-config-url=/dev/null"]);
                break;
            case LinuxImageKind.DebianLive:
                added.AddRange(isNfs ? ["ip=dhcp", "netboot=nfs", "nfsroot=" + nfs] : ["ip=dhcp", $"fetch={Url}/{LiveFile(image) ?? "live/filesystem.squashfs"}"]);
                if (!isNfs)
                {
                    // Seul le système est téléchargé : live-config prend à son adresse le programme que le support aurait montré.
                    for (var i = 0; i < words.Count; i++)
                    {
                        words[i] = words[i] is "hooks=medium" or "live-config.hooks=medium" ? $"{Key(words[i])}={Url}/{DebianLiveMedia.StartHook}" : words[i];
                    }
                }

                break;
            case LinuxImageKind.DebianInstaller:
                // L'initrd du support ne sait pas lire le réseau ; celui du réseau reçoit les réponses et les étapes en plus.
                kernel = BootFolder + "/linux";
                initrds = [BootFolder + "/initrd.gz", .. initrds.Skip(1), BootFolder + "/" + PayloadName];
                Remove(words, ["cdrom-detect/*", "file=/cdrom/*", "preseed/file=/cdrom/*"]);
                added.AddRange(DebianMirror(image, mirror));
                break;
            case LinuxImageKind.Anaconda:
                Remove(words, ["inst.stage2=*", "inst.repo=*", "repo=*", "method=*"]);
                added.AddRange(["ip=dhcp", (HasRepository(image) ? "inst.repo=" : "inst.stage2=") + Url]);
                break;
            case LinuxImageKind.LiveOs:
                Replace(words, "root", $"live:{Url}/{LiveFile(image) ?? "LiveOS/squashfs.img"}");
                added.Add("ip=dhcp");
                break;
            case LinuxImageKind.SuseInstaller when image.Installer == LinuxInstaller.Agama:
                Replace(words, "root", $"live:{Url}/{image.InstallerPath ?? "LiveOS/squashfs.img"}");
                added.Add("ip=dhcp");
                if (image.Edition != "online" && words.All(w => !w.StartsWith("inst.install_url=", StringComparison.Ordinal)))
                {
                    added.Add($"inst.install_url={Url}/install");
                }

                break;
            case LinuxImageKind.SuseInstaller:
                Remove(words, ["install=*"]);
                added.AddRange(["netsetup=dhcp", "install=" + Url]);
                break;
            case LinuxImageKind.Archiso:
                Remove(words, ["archisolabel=*", "archisodevice=*", "archisosearchuuid=*", "archisosearchfilename=*", "img_dev=*", "img_loop=*"]);
                added.AddRange(["ip=dhcp", isNfs ? "archiso_nfs_srv=" + nfs : $"archiso_http_srv={Url}/"]);
                break;
        }

        // Casper et NFS montrent l'image à sa place habituelle ; les autres ne la montent pas.
        if (image.Kind != LinuxImageKind.Casper && !isNfs)
        {
            for (var i = 0; i < words.Count; i++)
            {
                words[i] = FromMedia(words[i]);
            }
        }

        Remove(words, options.RemoveKernelParameters);
        added.RemoveAll(a => options.RemoveKernelParameters.Any(p => Wildcard.IsMatch(a, p)));
        added.AddRange(options.KernelParameters.SelectMany(KernelLine.Split));
        var keys = added.Where(a => a.Contains('=')).Select(Key).Where(k => k != "console").ToHashSet(StringComparer.Ordinal);
        words.RemoveAll(w => w.Contains('=') && keys.Contains(Key(w)));
        return new LinuxNetworkEntry(entry.Title, kernel, initrds, [.. words, .. added], entry.InstalledParameters, false);
    }

    /// <summary>Archive des réponses et des étapes jointes à l'initrd de l'installeur Debian.</summary>
    public const string PayloadName = "ntlike.gz";

    /// <summary>Le miroir du réseau remplace le dépôt du support, que l'installeur ne voit pas.</summary>
    /// <remarks>Ces paramètres l'emportent sur les réponses : ils doivent dire la même chose qu'elles.</remarks>
    private static IEnumerable<string> DebianMirror(LinuxImageInfo image, LinuxNetworkMirror? mirror)
    {
        var url = LinuxInstallSources.Mirror(image, mirror?.Url);
        yield return "interface=auto";
        yield return "apt-setup/use_mirror=true";
        yield return "apt-setup/no_mirror=false";
        yield return "mirror/country=manual";
        if (mirror?.Url is not null)
        {
            yield return "mirror/protocol=" + url.Scheme;
        }

        yield return $"mirror/{url.Scheme}/hostname={url.Authority}";
        yield return $"mirror/{url.Scheme}/directory={url.AbsolutePath}";

        // Le mot de passe d'un proxy reste dans les réponses ; sans elles, l'installeur demande l'adresse.
        if (mirror?.Proxy is not { } proxy || !Uri.TryCreate(proxy, UriKind.Absolute, out var address) || address.UserInfo.Length == 0)
        {
            yield return $"mirror/{url.Scheme}/proxy={mirror?.Proxy}";
        }
    }

    private static string FromMedia(string word)
    {
        var at = word.IndexOf('=', StringComparison.Ordinal);
        return at > 0 && word[..at] != "root" && OnMedia().Match(word[(at + 1)..]) is { Success: true } match ? $"{word[..at]}={Url}{match.Groups[1].Value}{match.Groups[2].Value}" : word;
    }

    /// <summary>Le support porte des paquets, et pas seulement l'installeur.</summary>
    private static bool HasRepository(LinuxImageInfo image) => image.Texts.Where(t => t.Key.EndsWith("treeinfo", StringComparison.OrdinalIgnoreCase)).Any(t => t.Value.Contains("repository", StringComparison.Ordinal));

    private static string? LiveFile(LinuxImageInfo image) => image.Layers.FirstOrDefault(l => l.Path is not null)?.Path?.TrimStart('/');

    private static string Trim(string path) => path[(path.StartsWith('(') ? path.IndexOf(')', StringComparison.Ordinal) + 1 : 0)..].TrimStart('/');

    private static string Key(string word) => word[..word.IndexOf('=', StringComparison.Ordinal)];

    private static void Remove(List<string> words, IReadOnlyList<string> patterns) => words.RemoveAll(w => patterns.Any(p => Wildcard.IsMatch(w, p)));

    private static void Replace(List<string> words, string key, string value)
    {
        words.RemoveAll(w => w.StartsWith(key + "=", StringComparison.Ordinal));
        words.Insert(0, $"{key}={value}");
    }
}
