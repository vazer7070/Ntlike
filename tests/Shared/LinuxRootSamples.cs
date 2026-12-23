using System.Globalization;
using System.Text;

namespace Ntlike.Tests.Shared;

/// <summary>Systèmes racine d'exemple, remplis comme ceux des images officielles.</summary>
internal static class LinuxRootSamples
{
    /// <summary>Unités systemd d'un Ubuntu : activées, désactivées, bloquées, démarrées par d'autres, des sessions.</summary>
    public static FakeLinuxRoot Services(FakeLinuxRoot? root = null)
    {
        const string units = "/usr/lib/systemd/system/";
        return (root ?? new FakeLinuxRoot())
            .File(units + "cups.service", Unit("CUPS Scheduler", "Also=cups.socket cups.path\nWantedBy=printer.target multi-user.target"))
            .File(units + "cups.socket", Unit("CUPS Scheduler", "WantedBy=sockets.target", "[Socket]\nListenStream=/run/cups/cups.sock"))
            .File(units + "cups.path", Unit("CUPS Scheduler", "WantedBy=multi-user.target", "[Path]\nPathExists=/var/cache/cups/org.cups.cupsd"))
            .File(units + "cron.service", Unit("Regular background program processing daemon", "WantedBy=multi-user.target"))
            .File(units + "apport.service", Unit("automatic crash report generation", "WantedBy=multi-user.target"))
            .File(units + "networkd-dispatcher.service", Unit("Dispatcher daemon for systemd-networkd", "WantedBy=multi-user.target"))
            .File(units + "getty@.service", Unit("Getty on %I", "WantedBy=getty.target\nDefaultInstance=tty1"))
            .File(units + "systemd-timesyncd.service", Unit("Network Time Synchronization", "Alias=dbus-org.freedesktop.timesync1.service\nWantedBy=sysinit.target"))
            .File(units + "systemd-tmpfiles-clean.service", Unit("Cleanup of Temporary Directories", null))
            .File(units + "systemd-tmpfiles-clean.timer", Unit("Daily Cleanup of Temporary Directories", null, "[Timer]\nOnUnitActiveSec=1d"))
            .Link(units + "timers.target.wants/systemd-tmpfiles-clean.timer", "../systemd-tmpfiles-clean.timer")
            .Link(units + "default.target", "graphical.target")
            .File("/usr/lib/systemd/user/pipewire.service", Unit("PipeWire Multimedia Service", "Also=pipewire.socket\nWantedBy=default.target"))
            .File("/usr/lib/systemd/user/pipewire.socket", Unit("PipeWire Multimedia System Sockets", "WantedBy=sockets.target", "[Socket]\nListenStream=%t/pipewire-0"))
            .Link("/etc/systemd/user/sockets.target.wants/pipewire.socket", "/usr/lib/systemd/user/pipewire.socket")
            .Link("/etc/systemd/system/multi-user.target.wants/cron.service", "/usr/lib/systemd/system/cron.service")
            .Link("/etc/systemd/system/multi-user.target.wants/cups.path", "/usr/lib/systemd/system/cups.path")
            .Link("/etc/systemd/system/sockets.target.wants/cups.socket", "/usr/lib/systemd/system/cups.socket")
            .Link("/etc/systemd/system/getty.target.wants/getty@tty1.service", "/usr/lib/systemd/system/getty@.service")
            .Link("/etc/systemd/system/sysinit.target.wants/systemd-timesyncd.service", "/usr/lib/systemd/system/systemd-timesyncd.service")
            .Link("/etc/systemd/system/dbus-org.freedesktop.timesync1.service", "/usr/lib/systemd/system/systemd-timesyncd.service")
            .Link("/etc/systemd/system/apport.service", "/dev/null")
            .File("/etc/systemd/system/cups.service.d/override.conf", "[Service]\nNice=5\n")
            .File("/usr/share/dbus-1/system-services/org.freedesktop.timesync1.service", "[D-BUS Service]\nName=org.freedesktop.timesync1\nExec=/bin/false\nSystemdService=dbus-org.freedesktop.timesync1.service\n")
            .File("/var/lib/dpkg/info/cups-daemon.list", "/.\n/usr/lib/systemd/system/cups.path\n/usr/lib/systemd/system/cups.service\n/usr/lib/systemd/system/cups.socket\n")
            .File("/var/lib/dpkg/info/cron.list", "/.\n/lib/systemd/system/cron.service\n");
    }

    /// <summary>Système complet : unités, comptes, groupes et quelques fichiers de configuration.</summary>
    public static FakeLinuxRoot System() => Services()
        .File("/etc/passwd", """
            root:x:0:0:root:/root:/bin/bash
            daemon:x:1:1:daemon:/usr/sbin:/usr/sbin/nologin
            games:x:5:60:games:/usr/games:/usr/sbin/nologin
            www-data:x:33:33:www-data:/var/www:/usr/sbin/nologin
            nobody:x:65534:65534:nobody:/nonexistent:/usr/sbin/nologin
            ubuntu:x:1000:1000:Ubuntu:/home/ubuntu:/bin/bash

            """.ReplaceLineEndings("\n"))
        .File("/etc/group", "root:x:0:\nadm:x:4:syslog,ubuntu\nsudo:x:27:ubuntu\ngames:x:60:\nlxd:x:110:ubuntu\nubuntu:x:1000:\n")
        .File("/etc/ssh/sshd_config", "Include /etc/ssh/sshd_config.d/*.conf\n#PermitRootLogin prohibit-password\nX11Forwarding yes\n")
        .File("/etc/systemd/logind.conf", "[Login]\n#HandleLidSwitch=suspend\nKillUserProcesses=no\n")
        .File("/etc/systemd/journald.conf", "[Journal]\n#SystemMaxUse=\n")
        .File("/etc/default/grub", "GRUB_DEFAULT=0\nGRUB_TIMEOUT_STYLE=hidden\nGRUB_TIMEOUT=0\nGRUB_CMDLINE_LINUX_DEFAULT=\"quiet splash\"\n")
        .File("/etc/sysctl.conf", "net.ipv4.ip_forward=1\n")
        .File("/etc/apt/apt.conf.d/20auto-upgrades", "APT::Periodic::Update-Package-Lists \"1\";\nAPT::Periodic::Unattended-Upgrade \"1\";\n");

    private static string Unit(string description, string? install, string body = "[Service]\nExecStart=/bin/true") =>
        $"[Unit]\nDescription={description}\n\n{body}\n" + (install is null ? string.Empty : $"\n[Install]\n{install}\n");

    /// <summary>Paquets d'un Ubuntu Desktop : nom, section, Mo, dépendances (« ! » devant un paquet demandé), résumé.</summary>
    private static readonly (string Name, string Section, int Size, string Depends, string Summary)[] Packages =
    [
        ("!ubuntu-desktop", "metapackages", 0, "ubuntu-desktop-minimal", "Ubuntu desktop system"),
        ("!ubuntu-desktop-minimal", "metapackages", 0, "gnome-shell, nautilus, gdm3, network-manager, gnome-control-center", "Ubuntu desktop minimal system"),
        ("gnome-shell", "gnome", 12, "gir1.2-mutter-14, gdm3, gnome-shell-common", "graphical shell for the GNOME desktop"),
        ("gnome-shell-common", "gnome", 1, "", "common files for the GNOME graphical shell"),
        ("gir1.2-mutter-14", "introspection", 1, "libmutter-14-0", "GObject introspection data for Mutter"),
        ("libmutter-14-0", "libs", 9, "libc6", "window manager library from the Mutter window manager"),
        ("gdm3", "gnome", 3, "libc6, adduser", "GNOME Display Manager"),
        ("nautilus", "gnome", 5, "libc6", "file manager and graphical shell for GNOME"),
        ("gnome-control-center", "gnome", 8, "libc6, network-manager", "utilities to configure the GNOME desktop"),
        ("network-manager", "net", 15, "libc6, systemd", "network management framework (daemon and userspace tools)"),
        ("!libreoffice-writer", "editors", 35, "libreoffice-core, libreoffice-common", "office productivity suite -- word processor"),
        ("!libreoffice-calc", "editors", 28, "libreoffice-core, libreoffice-common", "office productivity suite -- spreadsheet"),
        ("libreoffice-core", "editors", 142, "libreoffice-common, libboost-locale1.83.0", "office productivity suite -- arch-dependent files"),
        ("libreoffice-common", "editors", 78, "", "office productivity suite -- arch-independent files"),
        ("libreoffice-l10n-fr", "localization", 11, "libreoffice-common", "office productivity suite -- French language package"),
        ("libboost-locale1.83.0", "libs", 1, "libc6", "C++ facilities for localization"),
        ("!thunderbird", "mail", 1, "snapd", "Transitional package - thunderbird -> thunderbird snap"),
        ("!rhythmbox", "gnome", 1, "librhythmbox-core10", "music player and organizer for GNOME"),
        ("librhythmbox-core10", "libs", 5, "libc6", "support library for the rhythmbox music player"),
        ("!totem", "gnome", 1, "libc6", "Simple media player for the GNOME desktop"),
        ("!transmission-gtk", "net", 3, "transmission-common", "lightweight BitTorrent client (GTK+ interface)"),
        ("transmission-common", "net", 1, "", "lightweight BitTorrent client (common files)"),
        ("!gnome-mahjongg", "games", 6, "libc6", "classic Eastern tile game for GNOME"),
        ("!gnome-sudoku", "games", 2, "libc6", "Sudoku puzzle game for GNOME"),
        ("!aisleriot", "games", 9, "guile-3.0-libs", "GNOME solitaire card game collection"),
        ("guile-3.0-libs", "lisp", 18, "libc6", "Core Guile libraries"),
        ("!snapd", "devel", 96, "libc6, systemd", "Daemon and tooling that enable snap packages"),
        ("!cups", "net", 3, "cups-daemon, cups-client", "Common UNIX Printing System(tm) - PPD/driver support, web interface"),
        ("cups-daemon", "net", 2, "libc6", "Common UNIX Printing System(tm) - daemon"),
        ("cups-client", "net", 1, "libc6", "Common UNIX Printing System(tm) - client programs (SysV)"),
        ("!openssh-client", "net", 4, "libc6, passwd", "secure shell (SSH) client, for secure access to remote machines"),
        ("!linux-generic", "kernel", 0, "linux-image-6.8.0-79-generic, linux-headers-6.8.0-79-generic", "Complete Generic Linux kernel and headers"),
        ("linux-image-6.8.0-79-generic", "kernel", 14, "linux-modules-6.8.0-79-generic", "Signed kernel image generic"),
        ("linux-modules-6.8.0-79-generic", "kernel", 112, "", "Linux kernel extra modules for version 6.8.0"),
        ("linux-headers-6.8.0-79-generic", "devel", 98, "", "Linux kernel headers for version 6.8.0"),
        ("linux-firmware", "kernel", 512, "", "Firmware for Linux kernel drivers"),
        ("language-pack-fr", "translations", 1, "language-pack-fr-base", "translation updates for language French"),
        ("language-pack-fr-base", "translations", 2, "", "translations for language French"),
        ("hunspell-de-de", "localization", 4, "", "German dictionary for hunspell"),
        ("hunspell-fr", "localization", 2, "", "French dictionary for hunspell"),
        ("!grub-pc", "admin", 1, "libc6", "GRand Unified Bootloader, version 2 (PC/BIOS version)"),
        ("!sudo", "admin", 3, "libc6", "Provide limited super user privileges to specific users"),
        ("!apt", "admin", 4, "libc6, passwd", "commandline package manager"),
        ("!bash", "shells", 7, "libc6", "GNU Bourne Again SHell"),
        ("!systemd", "admin", 11, "libc6", "system and service manager"),
        ("adduser", "admin", 1, "passwd", "add and remove users and groups"),
        ("passwd", "admin", 3, "libc6", "change and administer password and group data"),
        ("libc6", "libs", 13, "", "GNU C Library: Shared libraries"),
    ];

    /// <param name="libraries">Bibliothèques ajoutées pour atteindre la taille d'une vraie image.</param>
    public static FakeLinuxRoot UbuntuDesktop(int libraries = 1550)
    {
        var status = new StringBuilder();
        var automatic = new StringBuilder();
        foreach (var (written, section, size, depends, summary) in Packages)
        {
            var name = written.TrimStart('!');
            Add(name, section, size * 1024, depends, summary, name is "bash" ? "Essential: yes\nPriority: required\n" : "Priority: optional\n");
            if (written[0] != '!')
            {
                Automatic(name);
            }
        }

        for (var i = 0; i < libraries; i++)
        {
            var name = string.Create(CultureInfo.InvariantCulture, $"libexemple{i:0000}-1");
            Add(name, "libs", 40 + (i * 37 % 900), i % 5 == 0 ? "libc6" : string.Create(CultureInfo.InvariantCulture, $"libc6, libexemple{i - 1:0000}-1"), "shared library", "Priority: optional\n");
            Automatic(name);
        }

        return new FakeLinuxRoot()
            .File("/etc/os-release", "ID=ubuntu\nVERSION_ID=\"24.04\"\nVERSION_CODENAME=noble\n")
            .File("/var/lib/dpkg/status", status.ToString())
            .File("/var/lib/dpkg/arch", "amd64\n")
            .File("/var/lib/apt/extended_states", automatic.ToString())
            .File("/var/lib/dpkg/info/nautilus.list", "/usr/share/applications/org.gnome.Nautilus.desktop\n")
            .File("/usr/share/applications/org.gnome.Nautilus.desktop", "[Desktop Entry]\nType=Application\nName=Files\nName[fr]=Fichiers\n")
            .File("/var/lib/dpkg/info/libreoffice-writer.list", "/usr/share/applications/libreoffice-writer.desktop\n")
            .File("/usr/share/applications/libreoffice-writer.desktop", "[Desktop Entry]\nType=Application\nName=LibreOffice Writer\n")
            .File("/var/lib/dpkg/info/rhythmbox.list", "/usr/share/applications/org.gnome.Rhythmbox3.desktop\n")
            .File("/usr/share/applications/org.gnome.Rhythmbox3.desktop", "[Desktop Entry]\nType=Application\nName=Rhythmbox\n")
            .File("/usr/share/man/man1/ls.1.gz", new byte[4096])
            .File("/usr/share/doc/bash/README", new byte[8192])
            .File("/usr/share/locale/de/LC_MESSAGES/bash.mo", new byte[16384])
            .File("/var/lib/snapd/seed/seed.yaml", "snaps:\n  -\n    name: firefox\n    channel: stable/ubuntu-24.04\n    file: firefox_4793.snap\n  -\n    name: gnome-42-2204\n    channel: stable\n    file: gnome-42-2204_176.snap\n  -\n    name: snap-store\n    channel: 2/stable/ubuntu-24.04\n    file: snap-store_1173.snap\n  -\n    name: snapd\n    channel: stable\n    file: snapd_21759.snap\n")
            .File("/var/lib/snapd/seed/snaps/firefox_4793.snap", new byte[280_000])
            .File("/var/lib/snapd/seed/snaps/gnome-42-2204_176.snap", new byte[520_000])
            .File("/var/lib/snapd/seed/snaps/snap-store_1173.snap", new byte[11_000])
            .File("/var/lib/snapd/seed/snaps/snapd_21759.snap", new byte[40_000])
            .File("/etc/apt/sources.list.d/ubuntu.sources", "Types: deb\nURIs: http://archive.ubuntu.com/ubuntu/\nSuites: noble noble-updates noble-backports\nComponents: main restricted universe multiverse\nSigned-By: /usr/share/keyrings/ubuntu-archive-keyring.gpg\n\nTypes: deb\nURIs: http://security.ubuntu.com/ubuntu/\nSuites: noble-security\nComponents: main restricted universe multiverse\nSigned-By: /usr/share/keyrings/ubuntu-archive-keyring.gpg\n")
            .File("/etc/apt/sources.list.d/google-chrome.sources", "Types: deb\nURIs: https://dl.google.com/linux/chrome/deb/\nSuites: stable\nComponents: main\nEnabled: no\n");

        void Add(string name, string section, int kilobytes, string depends, string summary, string more)
        {
            status.Append(CultureInfo.InvariantCulture, $"Package: {name}\nStatus: install ok installed\n{more}Section: {section}\nInstalled-Size: {kilobytes}\nArchitecture: amd64\nVersion: 1.0-1ubuntu1\n");
            if (depends.Length > 0)
            {
                status.Append("Depends: ").Append(depends).Append('\n');
            }

            status.Append("Description: ").Append(summary).Append("\n\n");
        }

        void Automatic(string name) => automatic.Append("Package: ").Append(name).Append("\nArchitecture: amd64\nAuto-Installed: 1\n\n");
    }
}
