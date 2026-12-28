using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Boot;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Kernel;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Platform;
using Ntlike.Tests.Shared;
using StbImageSharp;

namespace Ntlike.Core.Tests.Linux.Boot;

/// <summary>Mot de passe et images du démarrage.</summary>
public sealed class LinuxBootTests
{
    private const string Password = "Sésame du menu";

    /// <summary>Images de 32 × 16, rouge à gauche et bleue à droite.</summary>
    private const string Simple = "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAA0JCgsKCA0LCgsODg0PEyAVExISEyccHhcgLikxMC4pLSwzOko+MzZGNywtQFdBRkxOUlNSMj5aYVpQYEpRUk//2wBDAQ4ODhMREyYVFSZPNS01T09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT0//wAARCAAQACADASIAAhEBAxEB/8QAFgABAQEAAAAAAAAAAAAAAAAAAAQF/8QAFBABAAAAAAAAAAAAAAAAAAAAAP/EABYBAQEBAAAAAAAAAAAAAAAAAAYEB//EABQRAQAAAAAAAAAAAAAAAAAAAAD/2gAMAwEAAhEDEQA/AMYBAXJAGgAL/9k=";
    private const string Progressive = "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAA0JCgsKCA0LCgsODg0PEyAVExISEyccHhcgLikxMC4pLSwzOko+MzZGNywtQFdBRkxOUlNSMj5aYVpQYEpRUk//2wBDAQ4ODhMREyYVFSZPNS01T09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT0//wgARCAAQACADASIAAhEBAxEB/8QAFgABAQEAAAAAAAAAAAAAAAAAAAME/8QAFgEBAQEAAAAAAAAAAAAAAAAABQQG/9oADAMBAAIQAxAAAAHEJ15DQAf/xAAUEAEAAAAAAAAAAAAAAAAAAAAw/9oACAEBAAEFAg//xAAUEQEAAAAAAAAAAAAAAAAAAAAQ/9oACAEDAQE/AT//xAAUEQEAAAAAAAAAAAAAAAAAAAAQ/9oACAECAQE/AT//xAAUEAEAAAAAAAAAAAAAAAAAAAAw/9oACAEBAAY/Ag//xAAUEAEAAAAAAAAAAAAAAAAAAAAw/9oACAEBAAE/IQ//2gAMAwEAAgADAAAAEPgv/8QAFBEBAAAAAAAAAAAAAAAAAAAAEP/aAAgBAwEBPxA//8QAFBEBAAAAAAAAAAAAAAAAAAAAEP/aAAgBAgEBPxA//8QAFBABAAAAAAAAAAAAAAAAAAAAMP/aAAgBAQABPxAP/9k=";
    private const string Interlaced = "iVBORw0KGgoAAAANSUhEUgAAACAAAAAQCAIAAAGPZdqYAAAATUlEQVQ4y2M8oaHBwMAQJrKFgYGBiQEJMBKSgQCIPASgqKJMB+kSKHYgA2T7iDKJZKuppmE4+GE4aMAZD7gArvihmoto7uVRC0YtwAAASPEPsAUkZ5kAAAAASUVORK5CYII=";

    [Fact]
    public void Readable_pictures_are_kept_as_they_are()
    {
        var picture = Convert.FromBase64String(Simple);

        Assert.Same(picture, LinuxPicture.Convert(picture, 1920, 1200, onlyPng: false));
        Assert.Equal((32, 16), LinuxPicture.ReadableSize(picture, onlyPng: false));
    }

    [Theory]
    [InlineData(Progressive, false)]
    [InlineData(Interlaced, false)]
    [InlineData(Simple, true)]
    public void Other_pictures_become_simple_png(string content, bool onlyPng)
    {
        var result = LinuxPicture.Convert(Convert.FromBase64String(content), 1920, 1200, onlyPng);

        Assert.Equal((32, 16), LinuxPicture.ReadableSize(result, onlyPng: true));
        var image = ImageResult.FromMemory(result, ColorComponents.RedGreenBlueAlpha);
        Assert.Equal((200.0, 40.0, 40.0), (image.Data[4], image.Data[5], image.Data[6]), new Near());
        var last = (31 + (32 * 8)) * 4;
        Assert.Equal((30.0, 60.0, 220.0), (image.Data[last], image.Data[last + 1], image.Data[last + 2]), new Near());
    }

    [Fact]
    public void Large_pictures_are_reduced()
    {
        var result = LinuxPicture.Convert(Convert.FromBase64String(Simple), 8, 8, onlyPng: false);

        Assert.Equal((8, 4), LinuxPicture.ReadableSize(result, onlyPng: true));
    }

    [Fact]
    public void A_file_that_is_not_a_picture_is_refused() =>
        Assert.Throws<InvalidDataException>(() => LinuxPicture.Convert("<svg/>"u8.ToArray(), 100, 100, onlyPng: false));

    [Fact]
    public void The_password_is_a_secret_of_its_step()
    {
        var preset = Preset(b => b.Password = SecretValue.FromPlain(Password));
        var plan = Build(preset, LinuxSamples.UbuntuServer());
        var scripts = Scripts(plan).Where(s => s.Name.EndsWith("boot-password", StringComparison.Ordinal)).ToList();

        Assert.NotEmpty(scripts);
        Assert.All(scripts, s => Assert.Equal(Password, s.Secrets["BOOT_PASSWORD"]));
        Assert.All([PlanTextRenderer.Render(plan), .. Scripts(plan).Select(s => s.Text())], t => Assert.DoesNotContain(Password, t, StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Steps, s => s.Title.Contains("systemd-boot", StringComparison.Ordinal));
    }

    [Fact]
    public void Systemd_boot_is_closed_after_the_installer_has_placed_it()
    {
        var steps = LinuxPlans.Steps(new LinuxBootModule(), l => l.Boot.Password = SecretValue.FromPlain(Password), LinuxSamples.Arch());

        var step = Assert.Single(steps, s => s.Name == "boot-editor");
        Assert.Equal((LinuxMoment.Install, true), (step.Moment, step.NeedsInstaller));
    }

    [Fact]
    public void Pictures_are_prepared_once_before_the_image_is_opened()
    {
        var preset = Preset(b => (b.Background, b.Logo) = (@"C:\Images\fond d'accueil.jpg", @"C:\Images\logo.bmp"));
        var plan = Build(preset, LinuxSamples.UbuntuServer());

        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
        var pictures = plan.Steps.SelectMany(s => s.Actions).OfType<LinuxPictureAction>().ToList();
        Assert.Equal([(@"C:\Images\fond d'accueil.jpg", false), (@"C:\Images\logo.bmp", true)], pictures.Select(p => (p.Source, p.OnlyPng)));
        Assert.True(plan.Steps.FindLastIndex(s => s.Actions.OfType<LinuxPictureAction>().Any()) < plan.Steps.FindIndex(s => s.OpensScope is not null));
        var menu = Scripts(plan).First(s => s.Name.EndsWith("boot-menu", StringComparison.Ordinal));
        Assert.Equal(pictures[0].Target, Assert.Single(menu.Inputs).HostPath);
        Assert.Equal("ntl_boot_menu fond 'boot-background'", menu.Body);
        Assert.Equal("ntl_boot_splash 'logo=boot-logo'", Scripts(plan).First(s => s.Name.EndsWith("boot-splash", StringComparison.Ordinal)).Body);
    }

    [Fact]
    public void Themes_and_pictures_of_the_image_need_no_preparation()
    {
        var steps = LinuxPlans.Steps(new LinuxBootModule(), l =>
        {
            l.Boot.MenuTheme = @"D:\Themes\societe\theme.txt";
            l.Boot.SplashTheme = @"D:\Themes\ecran.tar.gz";
            l.Boot.Logo = "/usr/share/pixmaps/logo.png";
            l.Settings.Apply.Add("boot.no-splash");
        });

        Assert.Equal("ntl_boot_menu theme 'boot-menu'", steps[0].Body);
        Assert.Equal(@"D:\Themes\societe", Assert.Single(steps[0].Inputs).HostPath);
        Assert.Equal("ntl_boot_splash 'theme=boot-splash' 'logo=/usr/share/pixmaps/logo.png' 'caché'", steps[1].Body);
        Assert.Single(steps[1].Inputs);
    }

    [Fact]
    public void The_splash_rebuilds_the_initramfs_once()
    {
        var steps = LinuxPlans.Steps(new LinuxKernelModule(), l => l.Boot.Logo = "logo.png");

        Assert.Equal("kernel-initramfs", Assert.Single(steps).Name);
        Assert.Empty(LinuxPlans.Steps(new LinuxKernelModule(), l => l.Boot.Background = "fond.png"));
    }

    [Fact]
    public void An_exported_script_copies_the_picture_and_asks_for_the_password()
    {
        var preset = Preset(b => (b.Background, b.Password) = (@"C:\Images\fond.jpg", SecretValue.FromPlain(Password)));
        var text = new Ntlike.Core.Linux.Execution.BashScriptExporter().Export(Build(preset, LinuxSamples.UbuntuServer()));

        Assert.Contains(@"cp -- ""$(ntl_path 'C:\Images\fond.jpg')""", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
    }

    [NonWindowsFact]
    public void Normal_entries_start_without_the_password()
    {
        using var trial = new LinuxStepTrial().WithFile("/boot/grub/grub.cfg", "menuentry\n");
        trial.InRoot(Tools, "BOOT_PASSWORD=x; ntl_boot_password; ntl_boot_password", hasTarget: true);

        Assert.Equal("700", trial.Mode("/etc/grub.d/01_ntlike"));
        Assert.Equal("600", trial.Mode("/boot/grub/grub.cfg"));
        var menu = LinuxStepTrial.Bash($"'{trial.In("/etc/grub.d/01_ntlike")}'").Text;
        Assert.Contains("password_pbkdf2 root grub.pbkdf2.sha512.1.AA.BB\n", menu, StringComparison.Ordinal);
        Assert.Contains("menuentry_id_option=\"--unrestricted --id\"\n", menu, StringComparison.Ordinal);
    }

    /// <summary>Une entrée de secours ouvre une session root : elle demande le mot de passe, et le menu garde les autres.</summary>
    [NonWindowsFact]
    public void Recovery_entries_ask_for_the_password()
    {
        using var trial = new LinuxStepTrial();
        trial.InRoot(Tools, "BOOT_PASSWORD=x; ntl_boot_password", hasTarget: true);
        trial.WithFile("/etc/grub.d/10_linux", """
            #!/bin/sh
            echo "menuentry 'Linux' --class os \$menuentry_id_option 'gnulinux-7-advanced-x' {"
            echo "	linux /vmlinuz"
            echo "}"
            if [ "x$GRUB_DISABLE_RECOVERY" != xtrue ]; then
                echo "	menuentry 'Linux (recovery mode)' --class os \$menuentry_id_option 'gnulinux-7-recovery-x' {"
                echo "		linux /vmlinuz single"
                echo "	}"
            fi
            """);
        LinuxStepTrial.Bash($"chmod +x '{trial.In("/etc/grub.d/10_linux")}'");

        var (code, menu) = LinuxStepTrial.Bash($"set -e; unset LANG; . '{trial.In("/etc/default/grub.d/zzz-ntlike-password.cfg")}'; echo \"$GRUB_DISABLE_RECOVERY\"; '{trial.In("/etc/grub.d/11_ntlike")}'");
        Assert.Equal((0, """
            true
            submenu Recovery --id ntlike-recovery {
            	menuentry 'Linux (recovery mode)' --class os --id 'gnulinux-7-recovery-x' {
            		linux /vmlinuz single
            	}
            }

            """), (code, menu));
        Assert.Equal(string.Empty, LinuxStepTrial.Bash($"GRUB_DISABLE_RECOVERY=true; . '{trial.In("/etc/default/grub.d/zzz-ntlike-password.cfg")}'; '{trial.In("/etc/grub.d/11_ntlike")}'").Text);
    }

    [NonWindowsFact]
    public void Each_family_has_its_own_file()
    {
        foreach (var (family, file, expected) in new[]
        {
            ("redhat", "/boot/grub2/user.cfg", "GRUB2_PASSWORD=grub.pbkdf2.sha512.1.AA.BB\n"),
            ("suse", "/etc/grub.d/42_password", "set unrestricted_menu=\"y\"\n"),
        })
        {
            using var trial = new LinuxStepTrial();
            trial.InRoot($"NTL_FAMILY={family}\n" + Tools, "BOOT_PASSWORD=x; ntl_boot_password", hasTarget: true);
            Assert.Contains(expected, trial.Read(file), StringComparison.Ordinal);
        }
    }

    [NonWindowsFact]
    public void Systemd_boot_has_no_password_but_its_entries_are_closed()
    {
        using var trial = new LinuxStepTrial().WithFile("/efi/loader/loader.conf", "timeout 3\neditor yes");
        var text = trial.InRoot(Tools + "\nntl_boot_grub() { :; }", "BOOT_PASSWORD=x; ntl_boot_password; ntl_boot_password", hasTarget: true);

        Assert.Equal("timeout 3\neditor no\n", trial.Read("/efi/loader/loader.conf"));
        Assert.Contains("##ntlike warning systemd-boot : pas de mot de passe", text, StringComparison.Ordinal);
        Assert.False(Directory.Exists(trial.In("/etc/grub.d")));
    }

    /// <summary>Le GRUB signé de Fedora n'a pas « background_image » : la fonction de ce nom montre l'image par un thème.</summary>
    [NonWindowsFact]
    public void The_background_is_also_a_theme()
    {
        using var trial = new LinuxStepTrial().WithFile("/usr/share/pixmaps/fond.jpg", string.Empty);
        File.WriteAllBytes(trial.In("/usr/share/pixmaps/fond.jpg"), Convert.FromBase64String(Simple));
        trial.InRoot(Tools, "ntl_boot_menu fond /usr/share/pixmaps/fond.jpg", hasTarget: true);

        Assert.Equal(Convert.FromBase64String(Simple), File.ReadAllBytes(trial.In("/usr/share/ntlike/boot/background.jpg")));
        Assert.Contains("desktop-image: \"background.jpg\"\n", trial.Read("/usr/share/ntlike/boot/background.txt"), StringComparison.Ordinal);
        Assert.Contains("  width = 80%\n", trial.Read("/usr/share/ntlike/boot/background.txt"), StringComparison.Ordinal);
        var script = trial.Read("/etc/grub.d/06_ntlike");
        Assert.True(script.IndexOf("function background_image {", StringComparison.Ordinal) < script.IndexOf("background_image -m stretch", StringComparison.Ordinal));
        Assert.Contains("set theme=\\$prefix/ntlike/background.txt\n", script, StringComparison.Ordinal);
    }

    [NonWindowsFact]
    public void Systemd_boot_shows_no_picture()
    {
        using var trial = new LinuxStepTrial().WithFile("/efi/loader/loader.conf", "timeout 3\n").WithFile("/fond.png", "x");
        var text = trial.InRoot(Tools + "\nntl_boot_grub() { :; }", "ntl_boot_menu fond /fond.png", hasTarget: true);

        Assert.Contains("##ntlike warning Images du menu non posées", text, StringComparison.Ordinal);
        Assert.False(Directory.Exists(trial.In("/usr/share/ntlike/boot")));
    }

    /// <summary>GRUB lit le clavier en QWERTY.</summary>
    [NonWindowsFact]
    public void A_password_that_cannot_be_typed_in_grub_is_said()
    {
        foreach (var (password, isSaid) in new[] { ("Sesame 42~!", false), ("Sésame", true) })
        {
            using var trial = new LinuxStepTrial();
            var text = trial.InRoot(Tools, $"BOOT_PASSWORD='{password}'; ntl_boot_password", hasTarget: true);
            Assert.Equal(isSaid, text.Contains("##ntlike warning Mot de passe du menu avec un caractère", StringComparison.Ordinal));
            Assert.DoesNotContain(password, text, StringComparison.Ordinal);
        }
    }

    private const string Tools = """
        ntl_boot_hash() { printf grub.pbkdf2.sha512.1.AA.BB; }
        ntl_boot_grub() { echo grub-mkconfig; }
        ntl_setting_finish() { :; }
        """;

    private static Preset Preset(Action<LinuxBootOptions> change)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        change(preset.Linux.Boot);
        return preset;
    }

    private static BuildPlan Build(Preset preset, LinuxImageInfo image) =>
        new PlanBuilder().Build(preset, new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = image });

    private static List<LinuxScript> Scripts(BuildPlan plan) => plan.Steps.SelectMany(s => s.Actions).OfType<LinuxScriptAction>().Select(a => a.Script).ToList();

    /// <summary>Le JPEG arrondit les couleurs.</summary>
    private sealed class Near : IEqualityComparer<(double, double, double)>
    {
        public bool Equals((double, double, double) x, (double, double, double) y) => Math.Abs(x.Item1 - y.Item1) < 12 && Math.Abs(x.Item2 - y.Item2) < 12 && Math.Abs(x.Item3 - y.Item3) < 12;

        public int GetHashCode((double, double, double) obj) => 0;
    }
}
