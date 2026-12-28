using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;

namespace Ntlike.Tests.Shared;

/// <summary>Petit système Ubuntu de bureau en mémoire, pour les pages qui lisent l'image.</summary>
internal static class LinuxSystemSample
{
    public static LinuxImageInfo Image { get; } = new()
    {
        Kind = LinuxImageKind.Casper,
        Family = LinuxFamily.Debian,
        Distribution = "ubuntu",
        Name = "Ubuntu 26.04 LTS",
        Version = "26.04",
        Layers = [new LinuxLayer("minimal", 2048, 4096)],
        Variants = [new LinuxVariant { Id = "ubuntu-desktop", Name = "Ubuntu Desktop", Layers = ["minimal"], IsDefault = true }],
    };

    /// <summary>La même image, avec deux systèmes.</summary>
    public static LinuxImageInfo TwoSystems { get; } = Image with
    {
        Variants = [.. Image.Variants, new LinuxVariant { Id = "ubuntu-minimal", Name = "Ubuntu minimal", Layers = ["minimal"] }],
    };

    public static FakeLinuxRoot Create()
    {
        var root = new FakeLinuxRoot()
            .Link("/bin", "usr/bin")
            .Link("/lib", "usr/lib")
            .File("/etc/passwd", "root:x:0:0:root:/root:/bin/bash\nman:x:6:12::/var/cache/man:/usr/sbin/nologin\n")
            .File("/etc/group", "root:x:0:\nman:x:12:\nshadow:x:42:\n")
            .File("/etc/hostname", "ubuntu\n")
            .File("/etc/motd", "Bienvenue\n")
            .File("/etc/ssh/sshd_config", "Include /etc/ssh/sshd_config.d/*.conf\n#PermitRootLogin prohibit-password\nUsePAM yes\n", 384 /* 0600 */)
            .File("/etc/ssh/ssh_config", "Host *\n    SendEnv LANG LC_*\n")
            .File("/etc/skel/.bashrc", "# ~/.bashrc\n")
            .File("/usr/bin/bash", [0x7F, 0x45, 0x4C, 0x46, 0, 1], 493 /* 0755 */)
            .File("/usr/bin/sudo", [0x7F, 0x45, 0x4C, 0x46, 0, 1], 2541 /* 04755 */)
            .File("/usr/share/doc/bash/README.gz", new byte[1_250_000])
            .File("/usr/share/doc/bash/copyright", "Bash\n")
            .Directory("/home")
            .Directory("/tmp")
            .File("/usr/share/backgrounds/warty-final-ubuntu.png", [.. Convert.FromBase64String(Picture), .. new byte[2_400_000]])
            .File("/usr/share/backgrounds/ubuntu-wallpaper-d.png", new byte[1_900_000])
            .File("/usr/share/wayland-sessions/ubuntu.desktop", "[Desktop Entry]\nName=Ubuntu\nExec=gnome-session\nDesktopNames=ubuntu;GNOME\n")
            .File("/usr/share/xsessions/ubuntu-xorg.desktop", "[Desktop Entry]\nName=Ubuntu on Xorg\nExec=gnome-session\n")
            .File("/usr/bin/gnome-shell", "", 493)
            .File("/usr/share/cups/drv/sample.drv", "Manufacturer \"Generic\"\n{\n  ModelName \"PCL Laser Printer\"\n}\n")
            .File("/usr/share/cups/drv/hpcups.drv", "Manufacturer \"HP\"\n{\n  ModelName \"HP LaserJet 4250\"\n  PCFileName \"hp-laserjet_4250.ppd\"\n}\n")
            .File("/usr/share/themes/Yaru/index.theme", "[Desktop Entry]\nName=Yaru\n")
            .File("/usr/share/themes/Yaru-dark/gtk-3.0/gtk.css")
            .File("/usr/share/icons/Yaru/index.theme", "[Icon Theme]\nName=Yaru\nDirectories=48x48/apps\n")
            .File("/usr/share/icons/Humanity/index.theme", "[Icon Theme]\nName=Humanity\nDirectories=48x48/apps\n")
            .File("/usr/share/icons/DMZ-White/index.theme", "[Icon Theme]\nName=DMZ-White\n")
            .File("/usr/lib/modules/6.17.0-8-generic/modules.dep", "kernel/drivers/net/ethernet/intel/e1000e/e1000e.ko.zst:\nkernel/drivers/net/wireless/intel/iwlwifi/iwlwifi.ko.zst: kernel/net/wireless/cfg80211.ko.zst\nkernel/net/wireless/cfg80211.ko.zst:\nkernel/drivers/nvme/host/nvme.ko.zst:\nkernel/drivers/gpu/drm/nouveau/nouveau.ko.zst:\n")
            .File("/usr/lib/modules/6.17.0-8-generic/modules.builtin", "kernel/fs/ext4/ext4.ko\n")
            .File("/usr/lib/modules/6.14.0-37-generic/modules.dep", "kernel/drivers/net/ethernet/intel/e1000e/e1000e.ko.zst:\n")
            .File("/etc/default/grub", "GRUB_CMDLINE_LINUX_DEFAULT=\"quiet splash\"\nGRUB_CMDLINE_LINUX=\"\"\n");
        foreach (var (file, name) in new[]
        {
            ("org.gnome.Nautilus", "Files"), ("firefox_firefox", "Firefox"), ("org.gnome.Ptyxis", "Terminal"), ("org.gnome.TextEditor", "Text Editor"), ("org.gnome.Settings", "Settings"),
        })
        {
            root.File($"/usr/share/applications/{file}.desktop", $"[Desktop Entry]\nType=Application\nName={name}\nName[fr]={name switch { "Files" => "Fichiers", "Text Editor" => "Éditeur de texte", "Settings" => "Paramètres", _ => name }}\nExec=x\n");
        }

        foreach (var (file, name) in new[]
        {
            ("update-notifier", "Notificateur de mises à jour"), ("ubuntu-report-on-upgrade", "Ubuntu Report"), ("snap-userd-autostart", "Snap user application autostart helper"), ("org.gnome.SettingsDaemon.Wacom", "Wacom"),
        })
        {
            root.File($"/etc/xdg/autostart/{file}.desktop", $"[Desktop Entry]\nType=Application\nName={name}\nExec=x\n");
        }

        root.File("/usr/share/applications/org.gnome.Papers.desktop", "[Desktop Entry]\nName=Papers\nMimeType=application/pdf;image/vnd.djvu;\n[Desktop Action new]\nName=New\n");
        root.File("/usr/share/glib-2.0/schemas/org.gnome.desktop.interface.gschema.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <schemalist>
              <enum id="org.gnome.desktop.GDesktopClockFormat"><value nick="24h" value="0"/><value nick="12h" value="1"/></enum>
              <schema path="/org/gnome/desktop/interface/" id="org.gnome.desktop.interface">
                <key name="clock-format" enum="org.gnome.desktop.GDesktopClockFormat"><default>'24h'</default><summary>Whether the clock displays in 24h or 12h format</summary></key>
                <key name="clock-show-seconds" type="b"><default>false</default><summary>Whether the clock shows seconds</summary></key>
                <key name="gtk-theme" type="s"><default>'Adwaita'</default><summary>Gtk+ Theme</summary></key>
              </schema>
              <schema path="/org/gnome/desktop/background/" id="org.gnome.desktop.background">
                <key name="picture-uri" type="s"><default>'file:///usr/share/backgrounds/warty-final-ubuntu.png'</default><summary>Picture URI</summary></key>
              </schema>
              <schema path="/org/gnome/shell/" id="org.gnome.shell">
                <key name="favorite-apps" type="as"><default>['org.gnome.Nautilus.desktop', 'firefox_firefox.desktop']</default><summary>List of desktop file IDs for favorite applications</summary></key>
              </schema>
              <schema id="org.gnome.desktop.relocatable"><key name="x" type="b"><default>true</default></key></schema>
            </schemalist>
            """.ReplaceLineEndings("\n"));
        root.File("/usr/share/glib-2.0/schemas/10_ubuntu-settings.gschema.override", "[org.gnome.desktop.interface]\ngtk-theme = 'Clearlooks'\n[org.gnome.desktop.interface:ubuntu]\ngtk-theme = 'Yaru'\n[org.gnome.desktop.interface:Unity]\nclock-show-seconds = true\n");
        root.File("/usr/share/applications/gcr-prompter.desktop", "[Desktop Entry]\nType=Application\nName=Prompter\nNoDisplay=true\n");
        return root;
    }

    /// <summary>Petite image PNG.</summary>
    private const string Picture = "iVBORw0KGgoAAAANSUhEUgAAADAAAAAbCAMAAAANt/xAAAAAYFBMVEV3IW91InBzI3FxJHJvJXNtJnRrJ3VpKHZnKXdlKnhjK3lhLHpfLXtdLnxbL31ZMH5XMX9VMoBTM4FRNIJPNYNNNoRLN4VJOIZHOYdFOohDO4lBPIo/PYs9Pow7P405QI4obzrDAAAAT0lEQVR42r3LyQGAIBTE0I/iArjbf6+khTkw75xEIGHCjIwFKzbsKKhoiPGDEh8wDEp8wjAo8QXDoMQ3DIMSPzAMSvzCMCjxB8OgxD/GDx3+qDAZb+NV2QAAAABJRU5ErkJggg==";

    /// <summary>Preset Linux vierge.</summary>
    public static Preset Preset() => new() { Name = "Ubuntu", System = PresetSystem.Linux };
}
