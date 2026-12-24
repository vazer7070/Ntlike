using Ntlike.Core.Linux.Desktop;
using Ntlike.Core.Linux.Kernel;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Desktop;

/// <summary>Ce que les pages « Bureau » et « Noyau et pilotes » lisent dans l'image.</summary>
public sealed class LinuxInventoryTests
{
    private readonly FakeLinuxRoot _root = LinuxSystemSample.Create();

    [Fact]
    public void Kernels_modules_and_parameters_are_read()
    {
        _root.File("/etc/default/grub.d/50-x.cfg", "GRUB_CMDLINE_LINUX_DEFAULT='quiet console=ttyS0'\n").Directory("/usr/lib/modules/6.17.0-10-generic").File("/etc/kernel/cmdline", "root=UUID=1 ro $extra\n");
        var inventory = LinuxKernelInventory.Read(_root);

        Assert.Equal(["6.17.0-10-generic", "6.17.0-8-generic", "6.14.0-37-generic"], inventory.Versions);
        Assert.Equal(["cfg80211", "e1000e", "ext4", "iwlwifi", "nouveau", "nvme"], inventory.Modules);
        Assert.Equal(["quiet", "console=ttyS0", "ro"], inventory.Parameters);
    }

    [Fact]
    public void What_the_desktop_offers_is_read()
    {
        var inventory = LinuxDesktopInventory.Read(_root);

        Assert.Equal(["gnome"], inventory.Environments);
        Assert.Equal([new LinuxNamedItem("ubuntu", "Ubuntu"), new LinuxNamedItem("ubuntu-xorg", "Ubuntu on Xorg")], inventory.Sessions);
        Assert.Equal(["Yaru", "Yaru-dark"], inventory.Themes);
        Assert.Equal(["Humanity", "Yaru"], inventory.IconThemes);
        Assert.Contains(new LinuxNamedItem("org.gnome.Nautilus.desktop", "Fichiers"), inventory.Applications);
        Assert.DoesNotContain(inventory.Applications, a => a.Id == "gcr-prompter.desktop");
        Assert.Equal(["application/pdf", "image/vnd.djvu"], inventory.MimeTypes);
        Assert.Equal(["/usr/share/backgrounds/ubuntu-wallpaper-d.png", "/usr/share/backgrounds/warty-final-ubuntu.png"], inventory.Backgrounds);
        Assert.Empty(inventory.Accounts);
        Assert.Equal("Files", LinuxDesktopInventory.Read(_root, "de").Applications.Single(a => a.Id == "org.gnome.Nautilus.desktop").Name);
    }

    /// <summary>Un fichier du bureau l'emporte sur celui du système ; ce qui est déjà arrêté n'est pas proposé.</summary>
    [Fact]
    public void Programs_started_with_each_session_are_read()
    {
        _root.File("/etc/xdg/autostart/update-notifier.desktop", "[Desktop Entry]\nName=Update Notifier\nName[fr]=Notifications de mise à jour\nExec=update-notifier\n")
            .File("/etc/xdg/autostart/arret.desktop", "[Desktop Entry]\nName=Arrêté\nHidden=true\n")
            .File("/usr/share/gnome/autostart/libcanberra.desktop", "[Desktop Entry]\nName=Son\n")
            .File("/etc/xdg/xdg-ubuntu/autostart/update-notifier.desktop", "[Desktop Entry]\nName=Celui du bureau\n");

        Assert.Equal(
            [new LinuxNamedItem("libcanberra.desktop", "Son"), new LinuxNamedItem("update-notifier.desktop", "Celui du bureau")],
            LinuxDesktopInventory.Read(_root).Autostart.Where(a => a.Id is "arret.desktop" or "libcanberra.desktop" or "update-notifier.desktop"));
    }

    [Fact]
    public void Dconf_keys_come_from_the_schemas_with_the_values_of_the_distribution()
    {
        _root.File("/usr/share/glib-2.0/schemas/broken.gschema.xml", "<schemalist>");
        var keys = LinuxDconfCatalog.Read(_root);

        Assert.Equal(["/org/gnome/desktop/background/picture-uri", "/org/gnome/shell/favorite-apps"], keys.Where(k => !k.Key.Contains("interface")).Select(k => k.Key));
        keys = keys.Where(k => k.Key.Contains("interface")).ToList();
        Assert.Equal(
            ["/org/gnome/desktop/interface/clock-format", "/org/gnome/desktop/interface/clock-show-seconds", "/org/gnome/desktop/interface/gtk-theme"],
            keys.Select(k => k.Key));
        Assert.Equal(["'24h'", "'12h'"], keys[0].Values);
        Assert.Equal(("false", "Whether the clock shows seconds"), (keys[1].Default, keys[1].Summary));
        Assert.Equal("'Yaru'", keys[2].Default);
    }
}
