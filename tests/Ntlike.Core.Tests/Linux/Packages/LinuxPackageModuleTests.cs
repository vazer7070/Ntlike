using System.Diagnostics;
using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Execution;
using Ntlike.Core.Linux.FirstBoot;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Packages;

/// <summary>Étapes faites pour les dépôts, les paquets, les snaps et les applications Flatpak.</summary>
public class LinuxPackageModuleTests
{
    /// <summary>L'étape qui dépose le premier démarrage vide son dossier avant les derniers retraits.</summary>
    [Theory]
    [InlineData("common/packages.sh")]
    [InlineData("common/repositories.sh")]
    public void What_waits_for_the_end_is_kept_elsewhere_than_the_first_boot(string template) =>
        Assert.DoesNotContain(LinuxFirstBoot.Folder + "/", LinuxShell.Template(template), StringComparison.Ordinal);

    [Fact]
    public void Everything_asked_gives_its_steps_in_order()
    {
        var steps = Steps(Everything());

        Assert.Equal(
        [
            "repositories-remove", "repositories-suites", "repositories-mirror", "repositories-add", "repositories-add", "packages-rules", "packages-files-refused", "packages-check",
            "packages-remove", "snaps-remove", "flatpaks-remove",
            "packages-upgrade",
            "packages-install", "packages-files", "packages-languages", "snaps-install", "flatpaks-install",
            "packages-hold", "packages-automatic-updates",
            "repositories-finish", "kernel-initramfs", "packages-remove-last",
        ],
        steps.Select(s => s.Name));
    }

    /// <summary>Tous les noms sont contrôlés avant les longues étapes ; un fichier ajouté peut porter le nom demandé, un logiciel ne bloque rien.</summary>
    [Theory]
    [InlineData(false, "package htop optional cowsay")]
    [InlineData(true, "optional htop optional cowsay")]
    public void Names_are_checked_before_the_long_steps(bool hasFiles, string expected)
    {
        var script = Script("packages-check", l =>
        {
            l.Packages.Install.Add("htop");
            l.Software.Items.AddRange([new() { Source = "cowsay" }, new() { Source = "htop" }, new() { Source = "/srv/outil.deb" }, new() { Source = "tard", Moment = LinuxMoment.FirstBoot }]);
            if (hasFiles)
            {
                l.Packages.Files.Add("/srv/htop_1_amd64.deb");
            }
        });

        Assert.Contains("set -- " + expected + "\n", script);
        Assert.DoesNotContain(Steps(l => l.Packages.InstallGroups.Add("gnome")), s => s.Name == "packages-check");
    }

    [Theory]
    [InlineData("cowsay", true)]
    [InlineData("python3.12", true)]
    [InlineData("nginx=1.28.3-2ubuntu1", true)]
    [InlineData("libc6:i386", true)]
    [InlineData("outil.deb", false)]
    [InlineData("outil-1.pkg.tar.zst", false)]
    [InlineData("{preset}/outil", false)]
    [InlineData("/srv/outil", false)]
    [InlineData(@"D:\outil", false)]
    [InlineData("https://a.example/x", false)]
    public void A_software_can_be_a_package_of_the_repositories(string source, bool isName)
    {
        var script = Script("software-x", l => l.Software.Items.Add(new() { Name = "x", Source = source }));

        Assert.Equal(isName, script.Contains("package=" + source, StringComparison.Ordinal));
    }

    [Fact]
    public void An_empty_preset_changes_nothing() => Assert.Empty(Steps(_ => { }));

    /// <summary>Les langues du système et celles des paquets font une seule étape ; seules, celles du système n'arrêtent pas la construction.</summary>
    [Fact]
    public void Translations_are_a_single_step()
    {
        var step = Assert.Single(Planned(l => (l.Identity.Language, l.Identity.Locales) = ("fr_FR.UTF-8", ["C.UTF-8", "de_DE.UTF-8", "fr_FR@euro"])));
        Assert.Equal(("packages-languages", true), (step.Name, step.ContinueOnError));
        Assert.Equal(["system", "fr_FR.UTF-8", "system", "de_DE.UTF-8"], step.Arguments);

        step = Assert.Single(Planned(l =>
        {
            (l.Identity.Language, l.Identity.Locales) = ("fr_FR.UTF-8", ["de_DE.UTF-8"]);
            l.Packages.Languages.AddRange(["fr-fr", "pt_BR"]);
        }));
        Assert.False(step.ContinueOnError);
        Assert.Equal(["full", "fr-fr", "full", "pt_BR", "system", "de_DE.UTF-8"], step.Arguments);
        Assert.Equal(["fr-fr", "pt_BR", "de_DE.UTF-8"], step.Lines);

        Assert.Empty(Planned(l => (l.Identity.Language, l.Identity.LanguagePacks) = ("fr_FR.UTF-8", false)));

        static List<LinuxStep> Planned(Action<LinuxOptions> change) => [.. LinuxPlans.Steps(new LinuxPackageModule(), change, LinuxSamples.UbuntuServer())];
    }

    [Fact]
    public void Removals_carry_every_choice()
    {
        var script = Script("packages-remove", l =>
        {
            l.Packages.RemoveGroups.Add("telnet-ftp");
            l.Packages.Remove.AddRange(["vlc*", "!vlc-data"]);
            l.Packages.RemoveOnly.Add("perl-base");
            l.Packages.Keep.Add("jeu");
            l.Packages.RemoveUnused = false;
            l.Packages.KeepConfiguration = true;
            l.Identity.Language = "fr_FR.UTF-8";
        });

        Assert.Contains("remove vlc* remove !vlc-data alone perl-base keep jeu language fr_FR.UTF-8 unused no configuration keep last yes", script);
        Assert.Contains("group telnet", script);
    }

    /// <summary>Le nom demandé ne dit rien de ce qu'il emporte : python3 part avec dnf, et l'image seule le sait.</summary>
    [Fact]
    public void Removals_that_reach_the_base_wait_for_the_last_step()
    {
        var steps = Steps(l => l.Packages.Remove.Add("python3"), LinuxFamily.RedHat, "almalinux");

        Assert.Equal(["packages-remove", "packages-remove-last"], steps.Select(s => s.Name));
        Assert.Contains("remove python3 last yes", Bare(steps[0].Text));
        Assert.DoesNotContain(Steps(l => l.Packages.RemoveGroups.Add("package-documentation")), s => s.Name == "packages-remove-last");
    }

    /// <summary>L'installeur d'Ubuntu pose le noyau, ses en-têtes et ses microprogrammes : ce que l'image a perdu reviendrait avec eux.</summary>
    [Theory]
    [InlineData("linux-firmware*", true)]
    [InlineData("intel-*", true)]
    [InlineData("*-headers-*", true)]
    [InlineData("section:libdevel", true)]
    [InlineData("libc6-dev", true)]
    [InlineData("vlc*", false)]
    [InlineData("!linux-firmware", false)]
    public void What_comes_back_with_the_kernel_leaves_again(string line, bool isAgain)
    {
        foreach (var image in new[] { LinuxSamples.UbuntuServer(), LinuxSamples.UbuntuDesktop() })
        {
            var steps = LinuxPlans.Steps(new LinuxPackageModule(), l => l.Packages.Remove.AddRange(["telnet", line]), image);
            var again = steps.Where(s => s.Name == "packages-remove-again").ToList();

            Assert.Equal(isAgain, again is [{ Moment: LinuxMoment.Install }]);
            Assert.Equal(isAgain, steps.Single(s => s.Name == "packages-remove-last").Body.Contains("ntl_packages_remember", StringComparison.Ordinal));
            Assert.All(again, s => Assert.Contains(line, s.Arguments));
        }

        Assert.DoesNotContain(LinuxPlans.Steps(new LinuxPackageModule(), l => l.Packages.Remove.Add(line), LinuxSamples.AlmaLinux()), s => s.Name == "packages-remove-again");
    }

    [Fact]
    public void Removing_snapd_takes_the_snaps_with_it()
    {
        var steps = Steps(l =>
        {
            l.Snaps.RemoveSnapd = true;
            l.Snaps.Remove.Add("firefox");
        });

        Assert.DoesNotContain(steps, s => s.Name == "snaps-remove");
        Assert.Contains("block snapd", Bare(steps.Single(s => s.Name == "packages-rules").Text));
        Assert.Contains("ntl_paths_remove", steps.Single(s => s.Name == "packages-remove").Text);
    }

    [Fact]
    public void Exceptions_protect_snaps_and_flatpaks()
    {
        Assert.Contains("remove * keep firefox", Bare(Script("snaps-remove", l => l.Snaps.Remove.AddRange(["*", "!firefox"]))));
        Assert.Contains("remove org.gnome.* keep org.gnome.Maps", Bare(Script("flatpaks-remove", l => l.Flatpaks.Remove.AddRange(["org.gnome.*", "!org.gnome.Maps"]))));
        Assert.Empty(Steps(l => l.Snaps.Remove.Add("!firefox")));
    }

    [Fact]
    public void Repositories_receive_their_key_and_their_fingerprint()
    {
        var script = Script("repositories-add", l => l.Repositories.Add.Add(new LinuxRepository
        {
            Name = "interne",
            Url = "https://depot.example/deb",
            Suite = "stable",
            Components = ["main", "extra"],
            Architectures = ["amd64"],
            Key = "https://depot.example/cle.asc",
            Fingerprint = "BC52 8686 B50D 79E3 39D3 721C EB3E 94AD BE12 29CF",
            Priority = 600,
            Enabled = false,
        }));

        Assert.Contains(
            "name interne url https://depot.example/deb suite stable component main component extra architecture amd64 key https://depot.example/cle.asc "
            + "fingerprint BC528686B50D79E339D3721CEB3E94ADBE1229CF signature automatic priority 600 enabled no",
            script);
    }

    [Fact]
    public void A_repository_of_the_computer_only_serves_the_build()
    {
        var steps = Steps(l => l.Repositories.Add.Add(new LinuxRepository { Name = "local", Url = @"D:\Depots\depot-1.0", Key = @"D:\cle.asc" }));

        Assert.Equal(["repositories-add", "repositories-finish"], steps.Select(s => s.Name));
        Assert.Contains("url input:depot-1 keyfile cle-2.asc signature automatic build yes", Bare(steps[0].Text));
    }

    /// <summary>Le dossier sert à l'étape qui pose les paquets, plus loin ; le fichier d'un éditeur, à la sienne seulement.</summary>
    [Fact]
    public void Folders_of_packages_stay_visible_under_their_own_names()
    {
        var scripts = Scripts(l => l.Repositories.Add.AddRange([
            new LinuxRepository { Name = "un", Url = @"D:\Depots\un" },
            new LinuxRepository { Name = "editeur", Url = @"D:\editeur.deb" },
            new LinuxRepository { Name = "deux", Url = "/depots/deux" }]));

        Assert.Equal([("depot-1", true), ("depot-2.deb", false), ("depot-3", true)], scripts.SelectMany(s => s.Script.Inputs).Select(i => (i.Name, i.Stays)));
    }

    [Fact]
    public void A_vendor_repository_is_not_added_twice_by_its_packages()
    {
        var vendor = LinuxPackageCatalog.Default.Repositories.First(r => r.Deb?.EmptyFile is not null);

        Assert.Contains("emptyfile " + vendor.Deb!.EmptyFile, Script("repositories-add", l => l.Repositories.Add.Add(vendor.Create(LinuxFamily.Debian)!)));
    }

    [Fact]
    public void Desktops_start_their_services()
    {
        var script = Script("packages-install", l => l.Packages.InstallGroups.Add("gnome:full"));

        Assert.Contains("ntl_units_enable", script);
        Assert.Contains("graphical", script);
    }

    [Theory]
    [InlineData(true, "recommended yes")]
    [InlineData(false, "recommended no")]
    public void Recommended_packages_follow_the_choice(bool recommended, string expected) =>
        Assert.Contains("package htop=3.4 " + expected, Script("packages-install", l =>
        {
            l.Packages.Install.Add("htop=3.4");
            l.Packages.Recommended = recommended;
        }));

    [Theory]
    [InlineData(LinuxFamily.Debian, "ubuntu")]
    [InlineData(LinuxFamily.Debian, "debian")]
    [InlineData(LinuxFamily.RedHat, "almalinux")]
    [InlineData(LinuxFamily.Suse, "opensuse-leap")]
    [InlineData(LinuxFamily.Arch, "arch")]
    public void Generated_scripts_are_valid_bash(LinuxFamily family, string distribution)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var steps = Steps(l =>
        {
            Everything()(l);
            l.Packages.RemoveGroups.AddRange(LinuxPackageCatalog.Default.RemovalGroups.Select(g => g.Id).Except(["snapd"]));
            l.Packages.InstallGroups.AddRange(LinuxPackageCatalog.Default.InstallGroups.Select(g => g.Id));
            l.Packages.Remove.Add("l'apostrophe $(reboot)");
        }, family, distribution);

        Assert.All(steps, step =>
        {
            using var bash = Process.Start(new ProcessStartInfo("bash", ["-n"]) { RedirectStandardInput = true, RedirectStandardError = true })!;
            bash.StandardInput.Write(step.Text);
            bash.StandardInput.Close();
            var error = bash.StandardError.ReadToEnd();
            bash.WaitForExit();
            Assert.True(bash.ExitCode == 0, step.Name + " : " + error);
        });
    }

    private static Action<LinuxOptions> Everything() => l =>
    {
        l.Repositories.Remove.Add("*pro*");
        l.Repositories.Disable.Add("security");
        l.Repositories.Enable.Add("google-chrome");
        l.Repositories.Suites.Add("backports");
        l.Repositories.Components.Add("universe");
        l.Repositories.Mirror = "http://miroir.example/ubuntu";
        l.Repositories.Add.Add(new LinuxRepository { Name = "a", Url = "https://a.example/deb" });
        l.Repositories.Add.Add(new LinuxRepository { Name = "b", Url = "ppa:a/b", BuildOnly = true });
        l.Packages.Hold.AddRange(["htop", "vlc=3*"]);
        l.Packages.ExcludeFiles.Add("/usr/share/man");
        l.Packages.Remove.Add("bash");
        l.Packages.Upgrade = LinuxUpgrade.Security;
        l.Packages.Install.Add("htop");
        l.Packages.Files.Add("/paquets/x.deb");
        l.Packages.Languages.Add("de");
        l.Packages.AutomaticUpdates = LinuxAutomaticUpdates.Security;
        l.Snaps.Remove.Add("firefox");
        l.Snaps.Install.Add(new LinuxSnap { Name = "code", Classic = true, Channel = "latest/edge" });
        l.Flatpaks.Remove.Add("org.a.B");
        l.Flatpaks.Remotes.Add(new LinuxFlatpakRemote { Name = "flathub", Url = "https://dl.flathub.org/repo/flathub.flatpakrepo" });
        l.Flatpaks.Install.Add("org.videolan.VLC");
    };

    /// <summary>Texte d'une étape, sans ses apostrophes.</summary>
    private static string Script(string name, Action<LinuxOptions> change) => Bare(Steps(change).Single(s => s.Name == name).Text);

    private static string Bare(string text) => text.Replace("'", string.Empty, StringComparison.Ordinal);

    /// <summary>Étapes faites dans l'image, avec le texte exécuté.</summary>
    private static List<(string Name, string Text)> Steps(Action<LinuxOptions> change, LinuxFamily family = LinuxFamily.Debian, string distribution = "ubuntu") =>
        Scripts(change, family, distribution).ConvertAll(s => (s.Name, s.Script.Text()));

    private static List<(string Name, LinuxScript Script)> Scripts(Action<LinuxOptions> change, LinuxFamily family = LinuxFamily.Debian, string distribution = "ubuntu")
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux, Build = { ImageIdentity = false } };
        change(preset.Linux);
        var image = new LinuxImageInfo { Kind = LinuxImageKind.Casper, Family = family, Distribution = distribution, Architecture = "amd64", Layers = [new LinuxLayer("minimal", 2048, 4096)] };
        var plan = new PlanBuilder().Build(preset, new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = image });
        return plan.Steps
            .Select(s => (Name: s.Id.Split(':')[1], Script: s.Actions.OfType<LinuxScriptAction>().Select(a => a.Script).FirstOrDefault(a => a.Place == LinuxPlace.Root)))
            .Where(s => s.Script is not null).Select(s => (s.Name, s.Script!)).ToList();
    }
}
