using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Desktop;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Desktop;

/// <summary>Bureau d'une image Linux.</summary>
public sealed class LinuxDesktopModuleTests
{
    [Theory]
    [InlineData("true")]
    [InlineData("-5.5e3")]
    [InlineData("uint32 5")]
    [InlineData("'l\\'été'")]
    [InlineData("\"a\"")]
    [InlineData("['a', 'b']")]
    [InlineData("@as []")]
    [InlineData("[('xkb', 'fr+oss')]")]
    [InlineData("{'a': <uint32 1>, 'b': <'x'>}")]
    [InlineData("b'abc'")]
    public void Dconf_values_are_accepted(string value) => Assert.Null(LinuxDconfText.Problem(value));

    [Theory]
    [InlineData("")]
    [InlineData("Bonjour")]
    [InlineData("'l'été'")]
    [InlineData("['a'")]
    [InlineData("'a")]
    [InlineData("1 2")]
    [InlineData("a, b")]
    [InlineData("uint32")]
    [InlineData("]")]
    public void Dconf_values_that_break_the_database_are_refused(string value) => Assert.NotNull(LinuxDconfText.Problem(value));

    [Fact]
    public void Dconf_texts_are_quoted() => Assert.Equal(@"'l\'\\a'", LinuxDconfText.Quote(@"l'\a"));

    [Fact]
    public void A_dconf_dump_is_read_without_losing_a_key()
    {
        var dump = LinuxDconfText.ReadDump("\uFEFF[org/gnome/desktop/interface]\r\nclock-format='24h'\r\ntext-scaling-factor=1.25\n\n[org/gnome/terminal/legacy/profiles:/:b1dcc9dd]\nfont='Fira = 12'\n"
            + "\n[com/exemple/Mon outil]\nma clé=[('a', <uint32 1>)]\n# note\nperdu\nclock-format='12h'\n");

        Assert.Equal(
            [
                ("/org/gnome/desktop/interface/clock-format", "'24h'"), ("/org/gnome/desktop/interface/text-scaling-factor", "1.25"),
                ("/org/gnome/terminal/legacy/profiles:/:b1dcc9dd/font", "'Fira = 12'"), ("/com/exemple/Mon outil/ma clé", "[('a', <uint32 1>)]"), ("/com/exemple/Mon outil/clock-format", "'12h'"),
            ],
            dump.Values.Select(v => (v.Key, v.Value)));
        Assert.Equal((false, "perdu"), (dump.IsPartial, Assert.Single(dump.Unread)));
    }

    /// <summary><c>dconf dump /org/gnome/desktop/</c> ne dit pas d'où viennent ses clés.</summary>
    [Fact]
    public void The_path_of_a_partial_dump_is_found_with_the_keys_of_the_image()
    {
        const string text = "[/]\nseule=1\n\n[interface]\nclock-format='24h'\n";
        var dump = LinuxDconfText.ReadDump(text);

        Assert.True(dump.IsPartial);
        Assert.Equal("/org/gnome/desktop/", dump.FindRoot(["/org/gnome/desktop/interface/clock-format", "/org/x/autre"]));
        Assert.Null(dump.FindRoot(["/org/x/autre"]));
        Assert.Equal(["/org/gnome/desktop/seule", "/org/gnome/desktop/interface/clock-format"], LinuxDconfText.ReadDump(text, "/org/gnome/desktop/").Values.Select(v => v.Key));
    }

    [Fact]
    public void The_environment_is_installed_before_others_leave()
    {
        var (name, body) = Assert.Single(Bodies(d => (d.Environment, d.RemoveEnvironments) = ("kde", ["gnome", "kde"]), LinuxSamples.UbuntuDesktop()), s => s.Name.EndsWith("desktop-environment", StringComparison.Ordinal));
        Assert.Equal("ntl_desktop_install 'kde'\nntl_desktop_remove 'gnome'", body);
        Assert.NotEmpty(name);
    }

    [Theory]
    [InlineData("xfce4-session", "libreoffice-calc network-manager-gnome initramfs-tools")]
    [InlineData("", "initramfs-tools")]
    public void A_removed_environment_leaves_what_the_computer_needs(string other, string kept)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        const string Tools = """
            dpkg-query() {
                local format=$3 name
                shift 3
                case $format in
                    '${Section}') case $1 in libreoffice-calc) echo editors ;; *) echo universe/gnome ;; esac ;;
                    '${Section} '*) echo 'metapackages gdm3 (>= 3), gnome-clocks | x, libreoffice-calc' ;;
                    '${db:Status-Status}') case $1 in "$other") printf installed ;; esac ;;
                    *) for name in "$@"; do case $name in libreoffice-calc | network-manager-gnome | initramfs-tools) echo "installed $name" ;; esac; done ;;
                esac
            }
            apt-mark() { echo "garde $2" >&2; }
            """;
        var text = LinuxStepTrial.Functions($"other={other}\n" + Tools, "ntl_desktop_keep ubuntu-desktop gnome-shell");
        Assert.Equal(kept.Split(' ').Order(StringComparer.Ordinal), text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l["garde ".Length..]).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("rien", "gnome-shell gnome-control-center", "")]
    [InlineData("gnome-control-center", "gnome-shell", "##ntlike warning Gardés, un paquet protégé en dépend : gnome-control-center")]
    public void Dnf_removes_the_protected_packages_that_were_asked_for_and_no_other(string needed, string removed, string warning)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        const string Tools = """
            set -o pipefail
            rpm() { return 0; }
            dnf() {
                if [ "$1" = --dump-main-config ]; then echo 'protected_packages = dnf5,glob:/etc/dnf/protected.d/*.conf,gnome-shell,sudo'; return; fi
                case ,${2#--setopt=protected_packages=,}, in *,gnome-shell,*) echo 'protected packages: gnome-shell'; return 1 ;; *,sudo,*) ;; *) echo 'sudo sans protection'; return 2 ;; esac
                shift 3
                case " $* " in *" $needed "*) echo "protected packages: outil"; return 1 ;; esac
                echo "retirés : $*"
            }
            """;
        var text = LinuxStepTrial.Functions($"needed={needed}\n" + Tools, "ntl_desktop_dnf_remove gnome-shell gnome-control-center");
        Assert.Contains($"retirés : {removed}\n", text, StringComparison.Ordinal);
        Assert.Equal(warning, text.Split('\n').FirstOrDefault(l => l.StartsWith("##", StringComparison.Ordinal)) ?? string.Empty);
    }

    [Fact]
    public void Images_of_the_system_are_not_copied()
    {
        var plan = LinuxStepTrial.Plan(l => (l.Desktop.Wallpaper, l.Desktop.LockScreen) = (@"C:\images\Fond été.jpg", "/usr/share/backgrounds/a.png"));
        var step = Assert.Single(LinuxStepTrial.Scripts(plan));

        Assert.Equal(
            "ntl_desktop_image desktop-wallpaper 'wallpaper-Fond été.jpg'\nntl_desktop_wallpaper \"$NTL_IMAGE\"\nntl_desktop_image '/usr/share/backgrounds/a.png'\nntl_desktop_lock \"$NTL_IMAGE\"\nntl_desktop_finish",
            step.Body);
        Assert.Equal("desktop-wallpaper", Assert.Single(step.Inputs).Name);
    }

    [Fact]
    public void Keys_of_the_user_come_after_those_of_the_settings()
    {
        var body = Assert.Single(Bodies(d =>
        {
            (d.Dark, d.Theme, d.Favorites) = (true, "Yaru", ["firefox", "a.desktop"]);
            d.Dconf.Add(new() { Key = "/org/gnome/desktop/interface/gtk-theme", Value = "'X'", Locked = true });
            d.Dconf.Add(new() { Key = "/org/gnome/login-screen/disable-user-list", Value = "true", LoginScreen = true });
        })).Body;

        Assert.Equal(
            """
            ntl_desktop_look 'sombre' 'Yaru' '-'
            ntl_desktop_favorites 'firefox.desktop' 'a.desktop'
            ntl_desktop_dconf_set '/org/gnome/desktop/interface/gtk-theme' ''\''X'\''' 'verrou'
            ntl_desktop_greeter_set '/org/gnome/login-screen/disable-user-list' 'true'
            ntl_desktop_finish
            """.ReplaceLineEndings("\n"),
            body);
    }

    [Fact]
    public void Shortcuts_with_the_same_name_keep_their_files()
    {
        var plan = LinuxStepTrial.Plan(l => l.Desktop.Shortcuts.AddRange([new() { Name = "Été & co", Target = "https://x", Icon = @"C:\i\Logo.PNG" }, new() { Name = "ete co", Target = "top", Terminal = true, OnDesktop = false }]));
        var step = Assert.Single(LinuxStepTrial.Scripts(plan));

        Assert.Contains("ntl_desktop_shortcut 'ntlike-ete-co' 'Été & co' 'https://x' 'entrée:desktop-icon-1.png' 'false' '1' '1'", step.Body, StringComparison.Ordinal);
        Assert.Contains("ntl_desktop_shortcut 'ntlike-ete-co-2' 'ete co' 'top' '' 'true' '1' ''", step.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Programs_of_the_sessions_are_started_and_stopped()
    {
        var plan = LinuxStepTrial.Plan(l =>
        {
            l.Desktop.Shortcuts.AddRange([new() { Name = "Intranet", Target = "https://x", AtLogin = true, InMenu = false, OnDesktop = false }, new() { Name = "ntlike desktop", Target = "top", AtLogin = true }]);
            l.Desktop.RemoveAutostart = ["update-notifier", "l'été.desktop"];
        });
        var body = string.Join('\n', LinuxStepTrial.Scripts(plan).Select(s => s.Body));

        Assert.Equal(["update-notifier.desktop", "l'été.desktop"], LinuxStepTrial.Scripts(plan).Single(s => s.Name.EndsWith("desktop-autostart", StringComparison.Ordinal)).Arguments);
        Assert.Matches("ntl_desktop_shortcut 'ntlike-intranet' 'Intranet' 'https://x' '' 'false' '' '' '1'", body);
        Assert.DoesNotContain("ntl_desktop_shortcut 'ntlike-desktop' ", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Shortcuts_come_after_what_the_preset_brings()
    {
        var plan = LinuxStepTrial.Plan(l =>
        {
            l.Desktop.Dark = true;
            l.Desktop.Shortcuts.Add(new() { Name = "Charte", Target = "/srv/Charte.pdf" });
            l.Desktop.RemoveAutostart.Add("agent.desktop");
            l.Files.Write.Add(new() { Path = "/srv/Charte.pdf", Content = "x" });
            l.Scripts.Items.Add(new() { Name = "fin", Content = "true" });
            l.Files.Remove.Add("/srv/x");
        });
        var names = LinuxStepTrial.Scripts(plan).Select(s => s.Name[(s.Name.IndexOf('-', StringComparison.Ordinal) + 1)..]).ToList();

        Assert.Equal(["desktop", "files", "script-01", "desktop-autostart", "desktop-shortcuts", "files-remove"], names);
    }

    [Theory]
    [InlineData("top -d 2", "top -d 2")]
    [InlineData("/bin/bash -l", "/bin/bash -l")]
    [InlineData("/absent/simple", "OUVRE \"/absent/simple\"")]
    [InlineData("/absent/Mon outil/x.sh", "OUVRE \"/absent/Mon outil/x.sh\" /absent/Mon outil/x.sh")]
    [InlineData("/absent/x --nom \"a b\" %U", "OUVRE \"/absent/x --nom \\\\\"a b\\\\\" %%U\" /absent/x --nom \"a b\" %U")]
    [InlineData("/absent/l'été $x 100%", "OUVRE \"/absent/l'été \\\\$x 100%%\"")]
    public void A_shortcut_to_an_absent_path_decides_when_it_is_opened(string target, string command)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        var text = LinuxStepTrial.Functions(
            $"target={LinuxShell.Quote(target)} NTL_DESKTOP_OPEN={trial.In("/ouvrir")}",
            $$"""
            eval "$(declare -f ntl_desktop_shortcut | sed 's|/usr/local/share|{{trial.Root}}|g')"
            ntl_desktop_shortcut a A "$target" '' false 1 ''
            sed -n 's/^Exec=//p' {{trial.Root}}/applications/a.desktop
            """);
        Assert.Equal(command, text.Trim().Replace(trial.In("/ouvrir"), "OUVRE", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("https://exemple.fr/a?b=1&c=50%25$x", "SCRIPT")]
    [InlineData("https://exemple.fr/a?b=1&c=2", "xdg-open \"https://exemple.fr/a?b=1&c=2\"")]
    public void An_address_opened_with_the_session_is_not_rewritten_by_the_desktop(string target, string command)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        var text = LinuxStepTrial.Functions(
            $"target={LinuxShell.Quote(target)}",
            """
            ntl_write() { printf '%s' "$3" | sed 's|^exec xdg-open|printf %s|' | bash; printf '\n'; }
            ntl_desktop_autostart() { sed -n 's/^Exec=//p' <<<"$2"; }
            ntl_desktop_shortcut a 'A Exec=b' "$target" '' false '' '' 1
            """);
        Assert.Equal(command == "SCRIPT" ? $"{target}\n/usr/local/lib/ntlike/session/a" : command, text.Trim());
    }

    [Fact]
    public void Shortcuts_keep_the_other_actions_of_the_first_session()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/s.d/actions", "xfce_theme Ancien\nshortcut /a\n");
        var text = LinuxStepTrial.Functions(
            $"NTL_DESKTOP_SESSION={trial.In("/s")}",
            "( ntl_desktop_session_line xfce_theme Nouveau )\n( ntl_desktop_session_line shortcut /b )\ncat \"$NTL_DESKTOP_SESSION.d/actions\"");
        Assert.Equal("shortcut /a\nxfce_theme Nouveau\nshortcut /b\n", text);
    }

    [Fact]
    public void The_live_session_keeps_its_environment_and_its_account()
    {
        var plan = LinuxStepTrial.Plan(
            l =>
            {
                l.Image.ModifyLive = true;
                l.Image.Variants.Add("ubuntu-desktop");
                (l.Desktop.Environment, l.Desktop.AutoLogin, l.Desktop.Dark) = ("kde", "alice", true);
            },
            LinuxSamples.UbuntuDesktop());
        var bodies = LinuxStepTrial.Scripts(plan).Where(s => s.Name.EndsWith("desktop", StringComparison.Ordinal) || s.Name.EndsWith("environment", StringComparison.Ordinal)).Select(s => s.Body).ToList();

        Assert.Equal(3, bodies.Count);
        Assert.Contains("ntl_desktop_autologin 'alice' 'kde'", bodies[1], StringComparison.Ordinal);
        Assert.Equal("ntl_desktop_look 'sombre' '-' '-'\nntl_desktop_finish", bodies[2]);
    }

    [Fact]
    public void The_assistant_that_creates_the_first_account_stays_without_one()
    {
        Assert.StartsWith("ntl_desktop_welcome\n", Assert.Single(Bodies(d => d.SkipWelcome = true)).Body, StringComparison.Ordinal);
        var plan = LinuxStepTrial.Plan(l =>
        {
            l.Desktop.SkipWelcome = true;
            l.Identity.Accounts.Add(new() { Name = "alice" });
        });
        Assert.Contains(LinuxStepTrial.Scripts(plan), s => s.Body.StartsWith("ntl_desktop_welcome comptes\n", StringComparison.Ordinal));
    }

    private static List<(string Name, string Body)> Bodies(Action<LinuxDesktopOptions> change, LinuxImageInfo? image = null)
    {
        var plan = LinuxStepTrial.Plan(l =>
        {
            change(l.Desktop);
            if (image is not null)
            {
                l.Image.Variants.Add(image.Variants[0].Id);
            }
        }, image);
        return LinuxStepTrial.Scripts(plan).Where(s => !s.Name.Contains("initramfs", StringComparison.Ordinal)).Select(s => (s.Name, s.Body)).ToList();
    }
}
