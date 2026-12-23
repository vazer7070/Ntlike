using System.Security.Cryptography;
using System.Text;

namespace Ntlike.Core.Linux.Hosts;

/// <summary>Paquet Debian ou Ubuntu dont les étapes ont besoin sur le système qui construit.</summary>
/// <param name="Package">Paquet ; un nom inconnu du dépôt est ignoré à l'installation.</param>
/// <param name="Programs">Programmes qu'il apporte et dont la présence se vérifie.</param>
public sealed record LinuxToolPackage(string Package, params string[] Programs);

/// <summary>Programmes du système qui construit : une seule liste, contrôlée sur les trois hôtes et installée par apt.</summary>
public static class LinuxTools
{
    /// <summary>Paquets installés dans la distribution NTLike et, après confirmation, sur une machine Debian ou Ubuntu.</summary>
    public static IReadOnlyList<LinuxToolPackage> Packages { get; } =
    [
        // Système
        new("util-linux", "unshare", "setpriv", "flock", "losetup", "mountpoint"),
        new("procps", "pkill"),
        new("mawk", "awk"),
        new("ca-certificates"),
        new("curl", "curl"),
        new("gnupg", "gpg"),
        new("file", "file"),
        new("rsync", "rsync"),
        new("attr", "setfattr"),
        new("acl", "setfacl"),
        new("libcap2-bin", "setcap"),
        new("psmisc", "fuser"),
        new("udev", "udevadm"),
        new("kmod", "depmod"),
        new("openssl", "openssl"),
        new("whois", "mkpasswd"),
        new("iproute2", "ip"),
        new("jq", "jq"),
        new("python3", "python3"),
        new("python3-yaml"),

        // ISO, couches, archives
        new("xorriso", "xorriso"),
        new("isomd5sum", "implantisomd5"),
        new("squashfs-tools", "mksquashfs", "unsquashfs"),
        new("erofs-utils", "mkfs.erofs"),
        new("mtools", "mcopy"),
        new("dosfstools", "mkfs.vfat"),
        new("cpio", "cpio"),
        new("gzip", "gzip"),
        new("xz-utils", "xz"),
        new("zstd", "zstd"),
        new("lz4", "lz4"),
        new("bzip2", "bzip2"),
        new("pigz", "pigz"),
        new("unzip", "unzip"),
        new("zip", "zip"),
        new("7zip", "7z"),
        new("binutils", "objcopy"),
        new("initramfs-tools-core", "unmkinitramfs"),
        new("pv", "pv"),

        // Paquets
        new("dpkg-dev", "dpkg-scanpackages"),
        new("apt-utils", "apt-ftparchive"),
        new("debootstrap", "debootstrap"),
        new("rpm", "rpm"),
        new("createrepo-c", "createrepo_c"),
        new("dnf", "dnf"),
        new("pacman-package-manager", "pacman"),
        new("arch-install-scripts", "pacstrap"),
        new("libarchive-tools", "bsdtar"),
        new("dpkg", "dpkg-deb"),

        // Démarrage
        new("grub-common", "grub-mkstandalone"),
        new("grub-pc-bin"),
        new("grub-efi-amd64-bin"),
        new("grub-efi-arm64-bin"),
        new("isolinux"),
        new("syslinux-common"),
        new("syslinux-utils", "isohybrid"),
        new("sbsigntool", "sbsign"),
        new("osslsigncode", "osslsigncode"),
        new("mokutil", "mokutil"),

        // Disques
        new("gdisk", "sgdisk"),
        new("parted", "parted"),
        new("fdisk", "sfdisk"),
        new("e2fsprogs", "mkfs.ext4"),
        new("xfsprogs", "mkfs.xfs"),
        new("btrfs-progs", "mkfs.btrfs"),
        new("lvm2", "lvm"),
        new("cryptsetup-bin", "cryptsetup"),
        new("qemu-utils", "qemu-img"),
        new("partclone", "partclone.extfs", "partclone.ntfs"),
        new("ntfs-3g", "ntfsresize"),

        // Images d'un autre processeur : setup.sh ne garde que le second s'il existe
        new("qemu-user"),
        new("qemu-user-static"),
    ];

    public static IReadOnlyList<string> Programs { get; } = Packages.SelectMany(p => p.Programs).ToList();

    /// <summary>Version de la distribution : change avec la liste ou le script d'installation.</summary>
    public static string Stamp { get; } = Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes(LinuxShell.Template("setup.sh") + string.Join(' ', Packages.Select(p => p.Package)))))[..16];

    /// <summary>Paquets qui apportent ces programmes.</summary>
    public static IReadOnlyList<string> PackagesOf(IEnumerable<string> programs)
    {
        var wanted = programs.ToHashSet(StringComparer.Ordinal);
        return Packages.Where(p => p.Programs.Any(wanted.Contains)).Select(p => p.Package).ToList();
    }
}
