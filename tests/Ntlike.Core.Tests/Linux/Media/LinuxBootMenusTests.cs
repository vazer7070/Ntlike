using System.Diagnostics;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Planning;

namespace Ntlike.Core.Tests.Linux.Media;

public class LinuxBootMenusTests
{
    /// <summary>Menus d'Ubuntu Desktop 24.04.5.</summary>
    private const string Desktop = """
        set timeout=30

        loadfont unicode

        set menu_color_normal=white/black
        set menu_color_highlight=black/light-gray

        menuentry "Try or Install Ubuntu" {
        	set gfxpayload=keep
        	linux	/casper/vmlinuz  --- quiet splash
        	initrd	/casper/initrd
        }
        menuentry "Ubuntu (safe graphics)" {
        	set gfxpayload=keep
        	linux	/casper/vmlinuz nomodeset  --- quiet splash
        	initrd	/casper/initrd
        }
        grub_platform
        if [ "$grub_platform" = "efi" ]; then
        menuentry 'Boot from next volume' {
        	exit 1
        }
        menuentry 'UEFI Firmware Settings' {
        	fwsetup
        }
        else
        menuentry 'Test memory' {
        	linux16 /boot/memtest86+x64.bin
        }
        fi

        """;

    private const string DesktopLoopback = """

        menuentry "Try or Install Ubuntu" {
        	set gfxpayload=keep
        	linux	/casper/vmlinuz  iso-scan/filename=${iso_path} --- quiet splash
        	initrd	/casper/initrd
        }
        """;

    /// <summary>Menus d'un support qui démarre par isolinux et GRUB (Ubuntu Server 20.04, installeur Debian).</summary>
    private const string Isolinux = """
        # D-I config version 2.0
        # search path for the c32 support libraries (libcom32, libutil etc.)
        path 
        include menu.cfg
        default vesamenu.c32
        prompt 0
        timeout 300
        ui gfxboot bootlogo

        """;

    private const string IsolinuxMenu = """
        menu hshift 13
        menu width 49
        menu margin 8

        menu title Installer boot menu
        include stdmenu.cfg
        include txt.cfg
        include gtk.cfg
        menu begin advanced
        	menu title Advanced options
        	include stdmenu.cfg
        	label mainmenu
        		menu label ^Back..
        		menu exit
        	include adtxt.cfg
        	include adgtk.cfg
        menu end
        label help
        	menu label ^Help
        	text help
           Display help screens; type 'menu' at boot prompt to return to this menu
        	endtext
        	config prompt.cfg

        """;

    private const string IsolinuxEntries = """
        default install
        label install
          menu label ^Install Ubuntu Server
          kernel /install/vmlinuz
          append  file=/cdrom/preseed/ubuntu-server.seed vga=788 initrd=/install/initrd.gz quiet ---
        label check
          menu label ^Check disc for defects
          kernel /install/vmlinuz
          append   MENU=/bin/cdrom-checker-menu vga=788 initrd=/install/initrd.gz quiet ---
        label memtest
          menu label Test ^memory
          kernel /install/mt86plus
        label hd
          menu label ^Boot from first hard disk
          localboot 0x80

        """;

    private const string IsolinuxAdvanced = """
        label expert
          menu hide
          kernel /install/vmlinuz
          append  file=/cdrom/preseed/ubuntu-server.seed priority=low vga=788 initrd=/install/initrd.gz ---
        label rescue
          menu label ^Rescue a broken system
          kernel /install/vmlinuz
          append   rescue/enable=true vga=788 initrd=/install/initrd.gz ---

        """;

    private static LinuxImageInfo Casper(string? grub = null) => new()
    {
        Kind = LinuxImageKind.Casper,
        Texts = Texts(("boot/grub/grub.cfg", grub ?? Desktop), ("boot/grub/loopback.cfg", DesktopLoopback)),
    };

    private static LinuxImageInfo Installer(params string[] bootFiles) => new()
    {
        Kind = LinuxImageKind.DebianInstaller,
        Texts = Texts(
            ("isolinux/isolinux.cfg", Isolinux),
            ("isolinux/menu.cfg", IsolinuxMenu),
            ("isolinux/stdmenu.cfg", "menu background splash.png\n"),
            ("isolinux/txt.cfg", IsolinuxEntries),
            ("isolinux/adtxt.cfg", IsolinuxAdvanced),
            ("install/netboot/ubuntu-installer/amd64/boot-screens/syslinux.cfg", Isolinux)),
        BootFiles = bootFiles,
    };

    private static Dictionary<string, string> Texts(params (string Path, string Text)[] files) => files.ToDictionary(f => f.Path, f => f.Text.ReplaceLineEndings("\n"));

    private static Dictionary<string, string> Apply(LinuxImageInfo image, Action<LinuxMediaContent, LinuxMediaOptions> change)
    {
        var content = new LinuxMediaContent();
        var options = new LinuxMediaOptions();
        change(content, options);
        var files = LinuxBootMenus.Apply(image, content, options).ToDictionary(f => f.Path, f => f.Content!);
        if (File.Exists(GrubScriptCheck))
        {
            Assert.All(files.Where(f => f.Key.EndsWith("grub.cfg", StringComparison.Ordinal) && !IsDamaged(image, f.Key)), f => Assert.Equal(string.Empty, CheckScript(f.Value)));
        }

        return files;
    }

    /// <summary>Contrôle de syntaxe de GRUB, présent sur la plupart des systèmes Linux.</summary>
    private const string GrubScriptCheck = "/usr/bin/grub-script-check";

    private static bool IsDamaged(LinuxImageInfo image, string path) => CheckScript(image.Texts[path]).Length > 0;

    private static string CheckScript(string script)
    {
        using var process = Process.Start(new ProcessStartInfo(GrubScriptCheck) { RedirectStandardInput = true, RedirectStandardError = true })!;
        process.StandardInput.Write(script);
        process.StandardInput.Close();
        return process.StandardError.ReadToEnd();
    }

    /// <summary>Lit un support dont les menus ont été remplacés.</summary>
    private static LinuxImageInfo With(LinuxImageInfo image, Dictionary<string, string> files)
    {
        var texts = image.Texts.ToDictionary();
        foreach (var (path, text) in files)
        {
            texts[path] = text;
        }

        return image with { Texts = texts };
    }

    [Fact]
    public void Read_ShowsEveryEntryOnce()
    {
        var entries = LinuxBootMenus.Read(Casper());

        Assert.Equal(["Try or Install Ubuntu", "Ubuntu (safe graphics)", "Boot from next volume", "UEFI Firmware Settings", "Test memory"], entries.Select(e => e.Title));
        Assert.Equal([true, true, false, false, false], entries.Select(e => e.StartsImage));
        Assert.True(entries[0].IsDefault);
        Assert.Equal("/casper/vmlinuz", entries[1].Kernel);
        Assert.Equal(["/casper/initrd"], entries[1].Initrds);
        Assert.Equal(["nomodeset"], entries[1].Parameters);
        Assert.Equal(["quiet", "splash"], entries[1].InstalledParameters);
    }

    [Fact]
    public void Read_FollowsTheIncludesOfIsolinux()
    {
        var entries = LinuxBootMenus.Read(Installer());

        Assert.Equal(
            ["Install Ubuntu Server", "Check disc for defects", "Test memory", "Boot from first hard disk", "expert", "Rescue a broken system"],
            entries.Select(e => e.Title));
        Assert.Equal("/install/vmlinuz", LinuxBootMenus.Main(Installer())!.Kernel);
        Assert.Equal(["/install/initrd.gz"], entries[0].Initrds);
        Assert.Equal(["file=/cdrom/preseed/ubuntu-server.seed", "vga=788", "quiet"], entries[0].Parameters);
        Assert.True(entries[0].IsDefault);
    }

    [Fact]
    public void Apply_ReturnsNothingWithoutChange()
    {
        Assert.Empty(Apply(Casper(), (_, _) => { }));
        Assert.Empty(Apply(Installer(), (_, _) => { }));
        Assert.Empty(Apply(new LinuxImageInfo { Kind = LinuxImageKind.Casper }, (_, o) => o.MenuTimeout = 5));
    }

    [Fact]
    public void Parameters_GoBeforeOrAfterTheSeparator()
    {
        var files = Apply(Casper(), (c, o) =>
        {
            o.KernelParameters.AddRange(["nomodeset", "console=ttyS0 console=tty0"]);
            c.InstalledKernelParameters.Add("net.ifnames=0");
            c.RemovedInstalledKernelParameters.Add("splash");
        });

        Assert.Equal(["boot/grub/grub.cfg", "boot/grub/loopback.cfg"], files.Keys.Order());
        Assert.Contains("\tlinux\t/casper/vmlinuz nomodeset console=ttyS0 console=tty0 --- quiet net.ifnames=0\n", files["boot/grub/grub.cfg"], StringComparison.Ordinal);
        Assert.Contains("\tlinux16 /boot/memtest86+x64.bin\n", files["boot/grub/grub.cfg"], StringComparison.Ordinal);
        Assert.Contains(
            "\tlinux\t/casper/vmlinuz iso-scan/filename=${iso_path} nomodeset console=ttyS0 console=tty0 --- quiet net.ifnames=0\n", files["boot/grub/loopback.cfg"], StringComparison.Ordinal);
        Assert.Equal(Desktop.ReplaceLineEndings("\n").Split('\n').Length, files["boot/grub/grub.cfg"].Split('\n').Length);
    }

    [Fact]
    public void Parameters_ReplaceTheSameKeyAndAreRemovedByPattern()
    {
        var line = new KernelLine("vga=788 quiet ip=a ---".Split(' ').Select(w => new KernelWord(w, w)), w => w);
        line.Add(["vga=normal", "ip=b", "quiet", "locale=\"fr_FR UTF-8\""]);
        line.Remove(["qu*"]);

        Assert.Equal("ip=a vga=normal ip=b locale=\"fr_FR UTF-8\" ---", line.ToString());
    }

    [Fact]
    public void OtherInstallers_DoNotReceiveInstalledParameters()
    {
        var image = Casper() with { Kind = LinuxImageKind.LiveOs };

        Assert.Empty(Apply(image, (c, _) => c.InstalledKernelParameters.Add("net.ifnames=0")));
    }

    [Fact]
    public void AddedEntry_IsACopyOfTheMainOne()
    {
        var files = Apply(Casper(), (c, _) => c.Entries.Add(new LinuxBootEntry("auto", "Installation de l'atelier")
        {
            Parameters = ["autoinstall", "subiquity.autoinstallpath=/cdrom/ntlike/auto.yaml", "ds=nocloud;s=/cdrom/x/"],
            Initrds = ["/ntlike/plus.img"],
            Without = ["splash"],
            IsDefault = true,
        }));

        var grub = files["boot/grub/grub.cfg"];
        Assert.Contains(
            "menuentry 'Installation de l'\\''atelier' --id ntlike-auto {\n\tset gfxpayload=keep\n"
            + "\tlinux\t/casper/vmlinuz autoinstall subiquity.autoinstallpath=/cdrom/ntlike/auto.yaml 'ds=nocloud;s=/cdrom/x/' --- quiet\n"
            + "\tinitrd\t/casper/initrd /ntlike/plus.img\n}\nmenuentry \"Try or Install Ubuntu\" {",
            grub, StringComparison.Ordinal);
        Assert.EndsWith("fi\nset default=ntlike-auto\n", grub, StringComparison.Ordinal);
        Assert.Contains("iso-scan/filename=${iso_path} autoinstall", files["boot/grub/loopback.cfg"], StringComparison.Ordinal);

        // Ce menu n'a pas d'attente : l'entrée doit pourtant démarrer seule.
        Assert.EndsWith("set timeout_style=menu\nset timeout=10\n", files["boot/grub/loopback.cfg"], StringComparison.Ordinal);
        Assert.Equal("Installation de l'atelier", LinuxBootMenus.Read(With(Casper(), files)).Single(e => e.IsDefault).Title);
    }

    [Fact]
    public void AddedEntry_LeavesTheChoiceOfTheImage()
    {
        var image = Casper(Desktop.Replace("set timeout=30", "set default=\"1\"\nset timeout=30", StringComparison.Ordinal));
        var files = Apply(image, (c, _) => c.Entries.Add(new LinuxBootEntry("sans", "Autre noyau") { Kernel = "/casper/ntlike-vmlinuz", Initrd = "/casper/ntlike-initrd" }));

        Assert.Contains("\tlinux\t/casper/ntlike-vmlinuz --- quiet splash\n\tinitrd\t/casper/ntlike-initrd\n", files["boot/grub/grub.cfg"], StringComparison.Ordinal);
        Assert.EndsWith("set default='Ubuntu (safe graphics)'\n", files["boot/grub/grub.cfg"], StringComparison.Ordinal);
        Assert.DoesNotContain("timeout_style", files["boot/grub/grub.cfg"], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("2", "'Ubuntu (safe graphics)'")]
    [InlineData("UEFI Firmware Settings", "'UEFI Firmware Settings'")]
    [InlineData("*safe*", "'Ubuntu (safe graphics)'")]
    public void Default_IsATitleOrANumber(string asked, string expected)
    {
        var files = Apply(Casper(), (_, o) =>
        {
            o.MenuDefault = asked;
            o.MenuTimeout = 0;
        });

        Assert.EndsWith($"set default={expected}\nset timeout_style=menu\nset timeout=0\n", files["boot/grub/grub.cfg"], StringComparison.Ordinal);
    }

    [Fact]
    public void RemovedEntries_LeaveAValidScript()
    {
        var files = Apply(Casper(), (_, o) => o.RemoveEntries.AddRange(["*safe graphics*", "test memory", "Boot from*", "UEFI*"]));

        var grub = files["boot/grub/grub.cfg"];
        Assert.Contains("if [ \"$grub_platform\" = \"efi\" ]; then\nset ntlike=1\nset ntlike=1\nelse\nset ntlike=1\nfi\n", grub, StringComparison.Ordinal);
        Assert.Equal(["Try or Install Ubuntu"], LinuxBootMenus.Read(With(Casper(), files)).Select(e => e.Title));
    }

    [Fact]
    public void Submenus_AreEditedInPlace()
    {
        const string Menu = """
            function load_video {
              insmod efi_gop
            }
            set default="1"
            set timeout=60
            menuentry 'Install Fedora' --class fedora --class os {
            	linuxefi /images/pxeboot/vmlinuz inst.stage2=hd:LABEL=Fedora quiet
            	initrdefi /images/pxeboot/initrd.img
            }
            menuentry 'Test this media & install Fedora' --class fedora {
            	linuxefi /images/pxeboot/vmlinuz inst.stage2=hd:LABEL=Fedora rd.live.check quiet
            	initrdefi /images/pxeboot/initrd.img
            }
            submenu 'Troubleshooting -->' {
            	menuentry 'Rescue a Fedora system' --class fedora {
            		linuxefi /images/pxeboot/vmlinuz inst.stage2=hd:LABEL=Fedora inst.rescue quiet
            		initrdefi /images/pxeboot/initrd.img
            	}
            }

            """;
        var image = new LinuxImageInfo { Kind = LinuxImageKind.Anaconda, Texts = Texts(("EFI/BOOT/grub.cfg", Menu)) };

        Assert.Equal("Test this media & install Fedora", LinuxBootMenus.Read(image).Single(e => e.IsDefault).Title);
        var files = Apply(image, (c, o) =>
        {
            c.Entries.Add(new LinuxBootEntry("ks", "Automatique") { Parameters = ["inst.ks=hd:LABEL=Fedora:/ntlike/ks.cfg"] });
            o.MenuDefault = "Rescue*";
            o.RemoveKernelParameters.Add("quiet");
        });

        var grub = files["EFI/BOOT/grub.cfg"];
        Assert.Contains(
            "set timeout=60\nmenuentry 'Automatique' --class fedora --class os --id ntlike-ks {\n"
            + "\tlinuxefi /images/pxeboot/vmlinuz inst.stage2=hd:LABEL=Fedora inst.ks=hd:LABEL=Fedora:/ntlike/ks.cfg\n\tinitrdefi /images/pxeboot/initrd.img\n}\nmenuentry 'Install Fedora'",
            grub, StringComparison.Ordinal);
        Assert.Contains("\t\tlinuxefi /images/pxeboot/vmlinuz inst.stage2=hd:LABEL=Fedora inst.rescue\n", grub, StringComparison.Ordinal);
        Assert.EndsWith("set default='Troubleshooting -->>>Rescue a Fedora system'\n", grub, StringComparison.Ordinal);
    }

    [Fact]
    public void Isolinux_StartsTheAddedEntryAlone()
    {
        var files = Apply(Installer("isolinux/vesamenu.c32"), (c, _) => c.Entries.Add(new LinuxBootEntry("auto", "Installation automatique")
        {
            Parameters = ["auto=true", "priority=critical"],
            Without = ["file=*", "vga=*"],
            Initrds = ["/ntlike/initrd.gz"],
            IsDefault = true,
        }));

        Assert.Equal(["isolinux/isolinux.cfg", "isolinux/ntlike.cfg"], files.Keys.Order());
        Assert.Equal(
            "label ntlike-auto\n\tmenu label Installation automatique\n\tmenu default\n\tkernel /install/vmlinuz\n"
            + "\tappend initrd=/install/initrd.gz,/ntlike/initrd.gz quiet auto=true priority=critical ---\n",
            files["isolinux/ntlike.cfg"]);
        var main = files["isolinux/isolinux.cfg"];
        Assert.Contains("path \ninclude ntlike.cfg\ninclude menu.cfg\n", main, StringComparison.Ordinal);
        Assert.DoesNotContain("gfxboot", main, StringComparison.Ordinal);
        Assert.EndsWith("prompt 0\ndefault vesamenu.c32\nprompt 0\ntimeout 300\nontimeout ntlike-auto\n", main, StringComparison.Ordinal);
        Assert.Equal("Installation automatique", LinuxBootMenus.Read(With(Installer(), files))[0].Title);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(7, 70)]
    [InlineData(-1, 0)]
    public void Isolinux_CountsInTenthsOfSeconds(int seconds, int expected)
    {
        var files = Apply(Installer(), (_, o) => o.MenuTimeout = seconds);

        var text = Assert.Single(files).Value;
        Assert.Contains("ui gfxboot bootlogo\ntimeout " + expected + "\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("timeout 300", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Isolinux_WithoutMenuModuleStartsTheChoiceItself()
    {
        var files = Apply(Installer("isolinux/isolinux.bin"), (_, o) =>
        {
            o.MenuDefault = "Rescue a broken system";
            o.MenuTimeout = 3;
        });

        Assert.EndsWith("default rescue\nprompt 0\ntimeout 30\nontimeout rescue\n", files["isolinux/isolinux.cfg"], StringComparison.Ordinal);
        Assert.Contains("label rescue\n\tmenu default\n", files["isolinux/adtxt.cfg"], StringComparison.Ordinal);
    }

    [Fact]
    public void Isolinux_RemovesEntriesAndSubmenus()
    {
        var files = Apply(Installer(), (_, o) =>
        {
            o.RemoveEntries.AddRange(["Test memory", "Advanced options"]);
            o.RemoveKernelParameters.Add("vga=*");
        });

        Assert.DoesNotContain("memtest", files["isolinux/txt.cfg"], StringComparison.Ordinal);
        Assert.Contains("  append MENU=/bin/cdrom-checker-menu initrd=/install/initrd.gz quiet ---\nlabel hd\n", files["isolinux/txt.cfg"], StringComparison.Ordinal);
        Assert.DoesNotContain("advanced", files["isolinux/menu.cfg"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("label help", files["isolinux/menu.cfg"], StringComparison.Ordinal);
        Assert.DoesNotContain("Rescue a broken system", LinuxBootMenus.Read(With(Installer(), files)).Select(e => e.Title));
    }

    [Fact]
    public void HiddenGraphicalMenu_IsShownWhenATimeoutIsAsked()
    {
        var image = Installer();
        image = With(image, new() { ["isolinux/gfxboot.cfg"] = "foreground=0xFFFFFF\nhidden-timeout=2\nlabel normal=Normal\n" });

        Assert.Equal("foreground=0xFFFFFF\nlabel normal=Normal\n", Apply(image, (_, o) => o.MenuTimeout = 9)["isolinux/gfxboot.cfg"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("menuentry")]
    [InlineData("menuentry \"sans fin")]
    [InlineData("menuentry 'a' { linux /k")]
    [InlineData("}}}{{{ if fi fi done menuentry x { submenu y { ")]
    [InlineData("label\nlabel a\nmenu\nappend\nmenu end\nmenu begin\ninclude isolinux.cfg\ntext help\n")]
    public void DamagedMenus_AreReadWithoutFailing(string text)
    {
        var image = new LinuxImageInfo { Kind = LinuxImageKind.Casper, Texts = Texts(("boot/grub/grub.cfg", text), ("isolinux/isolinux.cfg", text)) };

        _ = LinuxBootMenus.Read(image);
        _ = Apply(image, (c, o) =>
        {
            c.Entries.Add(new LinuxBootEntry("x", "X") { IsDefault = true });
            o.RemoveEntries.Add("*");
            o.MenuTimeout = 1;
            o.KernelParameters.Add("a=b");
        });
    }
}
