using Ntlike.Core.Linux.Images;

namespace Ntlike.Tests.Shared;

/// <summary>Images Linux d'exemple, avec les valeurs relevées dans les images officielles (contenu des textes réduit).</summary>
internal static class LinuxSamples
{
    /// <summary>Ubuntu Server 26.04.1 : deux variantes, menu GRUB, catalogue.</summary>
    public static LinuxImageInfo UbuntuServer() => new()
    {
        Kind = LinuxImageKind.Casper,
        Family = LinuxFamily.Debian,
        Distribution = "ubuntu",
        Name = "Ubuntu Server 26.04.1 LTS",
        Version = "26.04.1",
        Codename = "resolute",
        Edition = "server",
        Architecture = "amd64",
        Date = "20260826",
        Installer = LinuxInstaller.Subiquity,
        Label = "Ubuntu-Server 26.04.1 LTS amd64",
        Layers =
        [
            Layer("ubuntu-server-minimal", 40_960, 1_335_115_776),
            Layer("ubuntu-server-minimal.ubuntu-server", 1_335_300_096, 156_299_264),
            Layer("ubuntu-server-minimal.ubuntu-server.installer", 1_491_709_952, 27_041_792),
            Layer("ubuntu-server-minimal.ubuntu-server.installer.generic", 1_518_800_896, 98_304),
        ],
        Variants =
        [
            new LinuxVariant { Id = "ubuntu-server-minimal", Name = "Ubuntu Server (minimized)", Layers = ["ubuntu-server-minimal"], Size = 2_447_507_456 },
            new LinuxVariant
            {
                Id = "ubuntu-server",
                Name = "Ubuntu Server",
                Layers = ["ubuntu-server-minimal", "ubuntu-server-minimal.ubuntu-server"],
                Size = 3_055_915_008,
                IsDefault = true,
            },
        ],
        LiveLayers =
        [
            "ubuntu-server-minimal", "ubuntu-server-minimal.ubuntu-server", "ubuntu-server-minimal.ubuntu-server.installer",
            "ubuntu-server-minimal.ubuntu-server.installer.generic",
        ],
        Texts = new Dictionary<string, string>
        {
            [".disk/info"] = "Ubuntu-Server 26.04.1 LTS \"Resolute Raccoon\" - Release amd64 (20260826)",
            ["boot/grub/grub.cfg"] = "set timeout=30\n\nmenuentry \"Try or Install Ubuntu Server\" {\n\tset gfxpayload=keep\n\tlinux\t/casper/vmlinuz  ---\n\tinitrd\t/casper/initrd\n}\n",
            ["casper/install-sources.yaml"] = """
                version: 2
                kernel:
                  default: linux-generic
                sources:
                - default: false
                  id: ubuntu-server-minimal
                  locale_support: none
                  name:
                    en: Ubuntu Server (minimized)
                  path: ubuntu-server-minimal.squashfs
                  size: 2447507456
                  type: fsimage
                  variant: server
                - default: true
                  id: ubuntu-server
                  locale_support: locale-only
                  name:
                    en: Ubuntu Server
                  path: ubuntu-server-minimal.ubuntu-server.squashfs
                  size: 3055915008
                  type: fsimage-layered
                  variant: server

                """,
        },
    };

    /// <summary>Ubuntu Desktop 24.04.5 : deux variantes et des langues en couches.</summary>
    public static LinuxImageInfo UbuntuDesktop() => new()
    {
        Kind = LinuxImageKind.Casper,
        Family = LinuxFamily.Debian,
        Distribution = "ubuntu",
        Name = "Ubuntu 24.04.5 LTS",
        Version = "24.04.5",
        Codename = "noble",
        Edition = "desktop",
        Architecture = "amd64",
        Date = "20260914",
        Installer = LinuxInstaller.DesktopProvision,
        Label = "Ubuntu 24.04.5 LTS amd64",
        Layers =
        [
            Layer("minimal", 40_960, 2_238_521_344),
            Layer("minimal.en", 2_238_564_352, 16_838_656),
            Layer("minimal.fr", 2_255_405_056, 16_834_560),
            Layer("minimal.standard", 2_272_241_664, 561_098_752),
            Layer("minimal.standard.en", 2_833_342_464, 2_826_240),
            Layer("minimal.standard.fr", 2_836_170_752, 2_822_144),
            Layer("minimal.standard.live", 2_838_994_944, 1_220_841_472),
        ],
        Variants =
        [
            new LinuxVariant
            {
                Id = "ubuntu-desktop-minimal",
                Name = "Ubuntu Desktop (minimized)",
                Layers = ["minimal"],
                Languages = new Dictionary<string, string> { ["en"] = "minimal.en", ["fr"] = "minimal.fr" },
                Size = 4_826_120_192,
                IsDefault = true,
            },
            new LinuxVariant
            {
                Id = "ubuntu-desktop",
                Name = "Ubuntu Desktop",
                Layers = ["minimal", "minimal.standard"],
                Languages = new Dictionary<string, string> { ["en"] = "minimal.standard.en", ["fr"] = "minimal.standard.fr" },
                Size = 6_521_954_304,
            },
        ],
        LiveLayers = ["minimal", "minimal.standard", "minimal.standard.live"],
        Texts = new Dictionary<string, string> { [".disk/info"] = "Ubuntu 24.04.5 LTS \"Noble Numbat\" - Release amd64 (20260914)" },
    };

    /// <summary>Installeur Debian : aucun système racine.</summary>
    public static LinuxImageInfo DebianInstaller() => new()
    {
        Kind = LinuxImageKind.DebianInstaller,
        Family = LinuxFamily.Debian,
        Distribution = "debian",
        Name = "Debian GNU/Linux 13.7.0",
        Version = "13.7.0",
        Codename = "trixie",
        Edition = "netinst",
        Architecture = "amd64",
        Installer = LinuxInstaller.DebianInstaller,
        Label = "Debian 13.7.0 amd64 n",
        Texts = new Dictionary<string, string>
        {
            [".disk/info"] = "Debian GNU/Linux 13.7.0 \"Trixie\" - Official amd64 NETINST",
            ["boot/grub/grub.cfg"] = "menuentry 'Install' {\n    linux    /install.amd/vmlinuz vga=788 --- quiet\n    initrd   /install.amd/initrd.gz\n}\n",
        },
    };

    /// <summary>Ubuntu Server 20.04 « legacy » : installeur Debian, dépôt sur le support, menus BIOS et UEFI.</summary>
    public static LinuxImageInfo UbuntuLegacy() => new()
    {
        Kind = LinuxImageKind.DebianInstaller,
        Family = LinuxFamily.Debian,
        Distribution = "ubuntu",
        Name = "Ubuntu-Server 20.04.1 LTS",
        Version = "20.04.1",
        Codename = "focal",
        Edition = "legacy-server",
        Architecture = "amd64",
        Installer = LinuxInstaller.DebianInstaller,
        Label = "Ubuntu-Server 20.04.1 LTS amd64",
        Texts = new Dictionary<string, string>
        {
            ["boot/grub/grub.cfg"] = "menuentry \"Install Ubuntu Server\" {\n\tset gfxpayload=keep\n\tlinux\t/install/vmlinuz  file=/cdrom/preseed/ubuntu-server.seed quiet ---\n\tinitrd\t/install/initrd.gz\n}\n",
            ["isolinux/txt.cfg"] = "default install\nlabel install\n  menu label ^Install Ubuntu Server\n  kernel /install/vmlinuz\n  append  file=/cdrom/preseed/ubuntu-server.seed vga=788 initrd=/install/initrd.gz quiet ---\n",
        },
    };

    /// <summary>Linux Mint 22 : image live, installée par ubiquity.</summary>
    public static LinuxImageInfo Mint() => new()
    {
        Kind = LinuxImageKind.Casper,
        Family = LinuxFamily.Debian,
        Distribution = "linuxmint",
        Name = "Linux Mint 22 Cinnamon",
        Version = "22",
        Codename = "wilma",
        Edition = "cinnamon",
        Architecture = "amd64",
        Installer = LinuxInstaller.Ubiquity,
        Label = "Linux Mint 22 Cinnamon 64-bit",
        Layers = [Layer("filesystem", 40_960, 2_500_000_000)],
    };

    /// <summary>Installeur Anaconda : aucun système racine.</summary>
    public static LinuxImageInfo AlmaLinux() => new()
    {
        Kind = LinuxImageKind.Anaconda,
        Family = LinuxFamily.RedHat,
        Distribution = "almalinux",
        Name = "AlmaLinux 10.1",
        Version = "10.1",
        Edition = "dvd",
        Architecture = "amd64",
        Installer = LinuxInstaller.Anaconda,
        Label = "AlmaLinux-10-1-x86_64-dvd",
    };

    /// <summary>Image live d'Arch Linux.</summary>
    public static LinuxImageInfo Arch() => new()
    {
        Kind = LinuxImageKind.Archiso,
        Family = LinuxFamily.Arch,
        Distribution = "arch",
        Name = "Arch Linux",
        Version = "2026.12.01",
        Architecture = "amd64",
        Installer = LinuxInstaller.Archinstall,
        Label = "ARCH_202612",
        Layers = [new LinuxLayer("airootfs", 0, 1_000_000_000) { Path = "arch/x86_64/airootfs.sfs" }],
    };

    private static LinuxLayer Layer(string name, long offset, long size) => new(name, offset, size) { Path = $"casper/{name}.squashfs" };
}
