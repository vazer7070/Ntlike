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
        Texts = new Dictionary<string, string>
        {
            [".treeinfo"] = "[general]\nfamily = AlmaLinux\nrepository = BaseOS\nvariants = AppStream,BaseOS\n",
            ["EFI/BOOT/grub.cfg"] = """
                set default="1"
                set timeout=60
                search --no-floppy --set=root -l 'AlmaLinux-10-1-x86_64-dvd'

                menuentry 'Install AlmaLinux 10.1' --class fedora --class gnu-linux --class gnu --class os {
                	linuxefi /images/pxeboot/vmlinuz inst.stage2=hd:LABEL=AlmaLinux-10-1-x86_64-dvd quiet
                	initrdefi /images/pxeboot/initrd.img
                }
                menuentry 'Test this media & install AlmaLinux 10.1' --class fedora --class gnu-linux --class gnu --class os {
                	linuxefi /images/pxeboot/vmlinuz inst.stage2=hd:LABEL=AlmaLinux-10-1-x86_64-dvd rd.live.check quiet
                	initrdefi /images/pxeboot/initrd.img
                }
                """,
        },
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
        LiveLayers = ["airootfs"],
        Texts = new Dictionary<string, string>
        {
            ["loader/loader.conf"] = "timeout 15\ndefault 01-archiso-linux.conf\nbeep on\n",
            ["loader/entries/01-archiso-linux.conf"] = """
                title    Arch Linux install medium (x86_64, UEFI)
                sort-key 01
                linux    /arch/boot/x86_64/vmlinuz-linux
                initrd   /arch/boot/x86_64/initramfs-linux.img
                options  archisobasedir=arch archisosearchuuid=2026-12-01-08-00-00-00

                """,
            ["loader/entries/03-archiso-memtest86+x64.conf"] = "title Memtest86+\nsort-key 03\nefi /boot/memtest86+/memtest.efi\narchitecture x64\n",
            ["boot/syslinux/syslinux.cfg"] = "DEFAULT select\n\nLABEL select\nCOM32 whichsys.c32\nAPPEND -pxe- pxe -sys- sys -iso- sys\n\nLABEL pxe\nCONFIG archiso_pxe.cfg\n\nLABEL sys\nCONFIG archiso_sys.cfg\n",
            ["boot/syslinux/archiso_sys.cfg"] = "INCLUDE archiso_head.cfg\n\nDEFAULT arch\nTIMEOUT 150\n\nINCLUDE archiso_sys-linux.cfg\n\nINCLUDE archiso_tail.cfg\n",
            ["boot/syslinux/archiso_sys-linux.cfg"] = """
                LABEL arch
                TEXT HELP
                Boot the Arch Linux install medium on BIOS.
                ENDTEXT
                MENU LABEL Arch Linux install medium (x86_64, BIOS)
                LINUX /arch/boot/x86_64/vmlinuz-linux
                INITRD /arch/boot/x86_64/initramfs-linux.img
                APPEND archisobasedir=arch archisosearchuuid=2026-12-01-08-00-00-00
                """,
            ["boot/syslinux/archiso_head.cfg"] = "SERIAL 0 115200\nUI vesamenu.c32\nMENU TITLE Arch Linux\n",
            ["boot/syslinux/archiso_tail.cfg"] = "LABEL reboot\nMENU LABEL Reboot\nCOM32 reboot.c32\n",
        },
    };

    /// <summary>Fedora Workstation, menus de lorax.</summary>
    public static LinuxImageInfo FedoraLive() => new()
    {
        Kind = LinuxImageKind.LiveOs,
        Family = LinuxFamily.RedHat,
        Distribution = "fedora",
        Name = "Fedora Workstation 45",
        Version = "45",
        Edition = "workstation",
        Architecture = "amd64",
        Installer = LinuxInstaller.Anaconda,
        Label = "Fedora-WS-Live-45",
        Layers = [new LinuxLayer("squashfs", 0, 2_400_000_000) { Path = "LiveOS/squashfs.img", Format = LinuxLayerFormat.Erofs }],
        LiveLayers = ["squashfs"],
        Texts = new Dictionary<string, string>
        {
            ["boot/grub2/grub.cfg"] = """
                set default="1"
                set timeout=60

                search --no-floppy --set=root -l 'Fedora-WS-Live-45'

                menuentry 'Start Fedora-Workstation-Live' --class fedora --class gnu-linux --class gnu --class os {
                	linux /boot/x86_64/loader/linux root=live:CDLABEL=Fedora-WS-Live-45  rd.live.image quiet rhgb
                	initrd /boot/x86_64/loader/initrd
                }
                menuentry 'Test this media & start Fedora-Workstation-Live' --class fedora --class gnu-linux --class gnu --class os {
                	linux /boot/x86_64/loader/linux root=live:CDLABEL=Fedora-WS-Live-45  rd.live.image rd.live.check quiet rhgb
                	initrd /boot/x86_64/loader/initrd
                }
                """,
        },
    };

    /// <summary>DVD d'openSUSE Leap 15.6, installé par YaST.</summary>
    public static LinuxImageInfo Leap15() => new()
    {
        Kind = LinuxImageKind.SuseInstaller,
        Family = LinuxFamily.Suse,
        Distribution = "opensuse-leap",
        Name = "openSUSE Leap 15.6",
        Version = "15.6",
        Edition = "dvd",
        Architecture = "amd64",
        Installer = LinuxInstaller.Yast,
        Label = "openSUSE-Leap-15.6-DVD-x86_64710",
        Texts = new Dictionary<string, string>
        {
            ["EFI/BOOT/grub.cfg"] = """
                timeout=60
                default=1

                menuentry "Boot from Hard Disk" --class opensuse --class gnu-linux --class gnu --class os {
                  exit
                }

                menuentry "Installation" --class opensuse --class gnu-linux --class gnu --class os {
                  set gfxpayload=keep
                  echo 'Loading kernel ...'
                  linux /boot/x86_64/loader/linux splash=silent
                  echo 'Loading initial ramdisk ...'
                  initrd /boot/x86_64/loader/initrd
                }
                """,
            ["boot/x86_64/loader/isolinux.cfg"] = """
                default harddisk

                # hard disk
                label harddisk
                  localboot 0x80

                # install
                label linux
                  kernel linux
                  append initrd=initrd splash=silent showopts

                ui		gfxboot bootlogo message
                implicit	1
                prompt		1
                timeout		600
                """,
        },
    };

    /// <summary>Installeur Agama d'openSUSE Leap 16, avec ses paquets.</summary>
    public static LinuxImageInfo Leap16(string version = "16.1") => new()
    {
        Kind = LinuxImageKind.SuseInstaller,
        Family = LinuxFamily.Suse,
        Distribution = "opensuse-leap",
        Name = "openSUSE Leap " + version,
        Version = version,
        Edition = "offline",
        Architecture = "amd64",
        Installer = LinuxInstaller.Agama,
        InstallerPath = "LiveOS/squashfs.img",
        Label = "Install-Leap-x86_64",
        Texts = new Dictionary<string, string>
        {
            ["boot/grub2/grub.cfg"] = """
                set default=0
                set timeout=60
                if [ "${grub_platform}" != "efi" ]; then
                    menuentry "Boot from Hard Disk" --class os --unrestricted {
                        chainloader (hd0)+1
                    }
                fi

                menuentry "Install Leap (x86_64)" --class os --unrestricted {
                    set gfxpayload=keep
                    echo Loading kernel...
                    linux ($root)/boot/x86_64/loader/linux ${isoboot} splash=silent ${plymouth} ${live_options}
                    echo Loading initrd...
                    initrd ($root)/boot/x86_64/loader/initrd
                }
                """,
        },
    };

    private static LinuxLayer Layer(string name, long offset, long size) => new(name, offset, size) { Path = $"casper/{name}.squashfs" };
}
