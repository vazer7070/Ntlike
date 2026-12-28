using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Reports;

namespace Ntlike.Core.Tests.Linux.Packages;

/// <summary>Fonctions bash des paquets et des dépôts, avec de faux gestionnaires : ce qu'elles leur demandent, et ce qu'elles disent.</summary>
public class LinuxPackageShellTests
{
    private static string Run(string tools, string commands) => LinuxStepTrial.Functions(tools, commands);

    /// <summary>Gestionnaires qui écrivent ce qu'on leur demande.</summary>
    private const string Managers = """
        ntl_packages_refresh() { :; }
        ntl_packages_check() { :; }
        ntl_store() { echo "= $1"; cat; }
        systemctl() { :; }
        ntl_dnf() { echo "dnf $*"; }
        ntl_zypper() { echo "zypper $*"; }

        """;

    [Theory]
    [InlineData("redhat", "fedora", "security", "dnf upgrade --security")]
    [InlineData("redhat", "fedora", "all", "dnf upgrade")]
    [InlineData("suse", "opensuse-leap", "security", "zypper patch --auto-agree-with-licenses --category security")]
    [InlineData("suse", "opensuse-tumbleweed", "security", "##ntlike warning Tumbleweed ne distingue pas les correctifs de sécurité.")]
    [InlineData("suse", "opensuse-tumbleweed", "all", "zypper dist-upgrade --auto-agree-with-licenses")]
    public void Upgrades_ask_what_the_system_knows(string family, string distribution, string choice, string expected)
    {
        if (LinuxStepTrial.IsAvailable)
        {
            Assert.Equal(expected, Run(Managers + $"NTL_FAMILY={family} NTL_ID={distribution}", "ntl_packages_upgrade " + choice).Trim());
        }
    }

    [Theory]
    [InlineData("opensuse-leap", "patch --auto-agree-with-licenses --category security", false)]
    [InlineData("opensuse-tumbleweed", "dist-upgrade --auto-agree-with-licenses", true)]
    public void Automatic_security_updates_never_do_nothing(string distribution, string command, bool isWarned)
    {
        if (LinuxStepTrial.IsAvailable)
        {
            var text = Run(Managers + $"NTL_FAMILY=suse NTL_ID={distribution}", "ntl_updates_automatic security");

            Assert.Contains($"ExecStart=/usr/bin/zypper --non-interactive {command}\n", text, StringComparison.Ordinal);
            Assert.Equal(isWarned, text.Contains("##ntlike warning", StringComparison.Ordinal));
        }
    }

    /// <summary>Un poste sans réseau installe quand même un fichier dont rien ne manque.</summary>
    [Theory]
    [InlineData("redhat", "rpm -Uvh --replacepkgs --oldpackage --nosignature /x/htop.rpm")]
    [InlineData("suse", "rpm -Uvh --replacepkgs --oldpackage --nosignature /x/htop.rpm")]
    [InlineData("debian", "apt-get --no-download install /x/htop.rpm")]
    public void Complete_files_need_no_repository(string family, string expected)
    {
        const string tools = """
            ntl_network_wait() { echo "attente du réseau"; return 1; }
            rpm() { case $* in *--test*) ;; *) echo "rpm $*" ;; esac; }
            ntl_install_apt() { echo "apt-get $*"; }

            """;
        if (LinuxStepTrial.IsAvailable)
        {
            Assert.Equal(expected, Run(tools + "NTL_FAMILY=" + family, "ntl_install /x/htop.rpm").Trim());
        }
    }

    /// <summary>zypper rend 106 quand il a tout fait mais qu'un autre dépôt est illisible, 104 quand il n'a rien trouvé.</summary>
    [Theory]
    [InlineData(0, "fin 0")]
    [InlineData(102, "fin 0")]
    [InlineData(106, "##ntlike warning Un dépôt n'a pas pu être lu.\nfin 0")]
    [InlineData(104, "fin 104")]
    public void Information_codes_of_zypper_are_not_failures(int code, string expected)
    {
        if (LinuxStepTrial.IsAvailable)
        {
            var text = Run($"zypper() {{ return {code}; }}\nntl_network_wait() {{ :; }}\nNTL_FAMILY=suse", "code=0; ntl_install htop || code=$?; echo \"fin $code\"");

            Assert.Equal(expected, text.Trim());
        }
    }

    [Fact]
    public void Caches_of_every_package_manager_leave_the_layer()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        foreach (var folder in new[] { "apt/archives", "dnf/local-1/repodata", "libdnf5/local-1", "yum/x86_64", "zypp/raw/local", "pacman/pkg", "fontconfig" })
        {
            trial.WithFile($"/var/cache/{folder}/x");
        }

        var script = Path.Combine(trial.Root, "host.sh");
        File.WriteAllText(script, LinuxShell.Host());
        var (code, text) = LinuxStepTrial.Bash($". '{script}'; rm '{script}'; ntl_forget '{trial.Root}'");

        Assert.True(code == 0, text);
        Assert.Equal(["/var", "/var/cache", "/var/cache/fontconfig", "/var/cache/fontconfig/x", "/var/cache/pacman"], trial.All());
    }

    /// <summary>Un nom mal écrit est dit même quand les autres lignes désignent un dépôt, et un dépôt qu'une autre ligne a déjà retiré n'est pas dit absent.</summary>
    [Fact]
    public void Every_name_without_repository_is_told()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/ubuntu.sources", "Types: deb\nURIs: http://archive.ubuntu.com/ubuntu/\nSuites: noble\n")
            .WithFile("/ajouts.list", "# deb https://ppa.launchpadcontent.net/equipe/outils/ubuntu noble main\n")
            .WithFile("/editeur.repo", "[outils]\nbaseurl=https://rpm.example/outils\n");
        var tools = $"ntl_repository_files() {{ ntl_lines '{trial.Root}'/*; }}\nntl_sources_change() {{ rm '{trial.Root}/ubuntu.sources'; }}\nntl_repos_change() {{ :; }}\n";

        Assert.Equal(
            "##ntlike warning Dépôt absent : archive.canonnical.com\n##ntlike warning Dépôt absent : ppa:absent/x\n",
            Run(tools, "ntl_repositories_change remove ubuntu archive.canonnical.com archive.ubuntu.com ppa:absent/x ppa:equipe/outils"));
        Assert.Equal(
            "##ntlike warning Dépôt absent : autre\n",
            Run(tools + "NTL_FAMILY=redhat", "ntl_repositories_change disable outils editeur rpm.example autre"));
    }

    /// <summary>Un paquet qui déclare des dépôts suit les options du dépôt, et part à la fin s'il ne sert qu'à la construction.</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void A_repository_package_follows_the_options(bool isBuildOnly, bool wasThere, bool isNeeded)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/depots/ancien.repo", "[ancien]\nbaseurl=https://ancien.example\n").WithFile("/etat/build").WithFile("/travail/x");
        var file = trial.In("/depots/editeur.repo");
        var tools = $$"""
            NTL_FAMILY=redhat NTL_REPOSITORIES='{{trial.In("/etat")}}' work='{{trial.In("/travail")}}' name=x gpgkey='' enabled=no priority=7 build={{(isBuildOnly ? "yes" : "''")}}
            present={{(wasThere ? "1" : "''")}}
            ntl_installed() { [ -n "$present" ]; }
            ntl_repository_files() { ntl_lines '{{trial.Root}}'/depots/*.repo; }
            rpm() { case $1 in -qp) echo editeur-release ;; -ql) echo '{{file}}' ;; esac; }
            ntl_dnf() { present=1; printf '[editeur]\nbaseurl=https://editeur.example\nenabled = 1\npriority=50\n\n[editeur-source]\nenabled=0\n' >'{{file}}'; }
            ntl_packages_table() { printf 'editeur-release\t\t1\t\t\t\t\n'; {{(isNeeded ? "printf 'appli\\t\\t1\\t\\tediteur-release\\t\\t\\n';" : string.Empty)}} }
            ntl_apply_effect() { cat "$1/effect"; }
            """;

        var text = Run(tools, "ntl_repository_package /x/depot.rpm; cat '" + file + "'; ntl_repository_packages_forget");

        Assert.StartsWith("[editeur]\npriority=7\nenabled=0\nbaseurl=https://editeur.example\n\n[editeur-source]\npriority=7\nenabled=0\n", text);
        var isTaken = isBuildOnly && !wasThere;
        Assert.Equal(isTaken && !isNeeded, text.Contains("asked\tediteur-release", StringComparison.Ordinal));
        Assert.Equal(isTaken && isNeeded, text.Contains("Paquet gardé, d'autres en dépendent : editeur-release", StringComparison.Ordinal));
        Assert.Equal(!isTaken, File.Exists(file));
        Assert.Equal("[ancien]\nbaseurl=https://ancien.example\n", trial.Read("/depots/ancien.repo"));
    }

    /// <summary>apt ne connaît pas les paquets de base de NTLike : sudo, venu avec un métapaquet retiré, partirait au prochain nettoyage du poste.</summary>
    [Fact]
    public void What_a_removed_metapackage_brought_stays_wanted()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        const string tools = """
            NTL_FAMILY=debian
            ntl_packages_table() {
                [ -n "${gone:-}" ] || printf '%s\t%s\t1\tmetapackages\t%s\t\t\n' ubuntu-minimal '' sudo,rsyslog,ubuntu-pro-client ubuntu-pro-client a ''
                printf '%s\ta\t1\t\t\t\t\n' rsyslog sudo
                printf 'vlc\t\t1\t\tlibvlc5\t\t\nlibvlc5\ta\t1\t\t\t\t\n'
            }
            ntl_remove_debian() { gone=1; }
            apt-mark() { echo "apt-mark $*" >&2; }

            """;

        Assert.Contains("apt-mark manual rsyslog sudo\n", Run(tools, "ntl_packages_remove remove ubuntu-pro-client"), StringComparison.Ordinal);
    }

    /// <summary>Ce qui est venu avec le noyau repart ; ce que l'image avait, le noyau, le chargeur et ce que l'installeur a demandé par son nom restent.</summary>
    [Fact]
    public void What_the_installer_put_back_leaves_again()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        var tools = $$"""
            NTL_PACKAGES='{{trial.In("/liste")}}'
            installed() { printf 'grub-common\t\t1\t\t\t\t\nlinux-base\t\t1\t\t\t\t\nlinux-headers-ancien\t\t1\t\t\t\t\nvlc\t\t1\t\t\t\t\n'; }
            ntl_packages_table() { installed; }
            ntl_apply_effect() { grep -v '^idle' "$1/effect" | sort; }

            """;

        var text = Run(tools, """
            ntl_packages_remove_again remove 'linux-*'; echo "= sans liste"
            ntl_packages_remember
            ntl_packages_table() {
                installed
                printf '%s\ta\t1\t\t%s\t\t\n' linux-image-generic linux-image-7.0.0-31-generic,linux-firmware \
                    linux-image-7.0.0-31-generic linux-modules-7.0.0-31-generic linux-modules-7.0.0-31-generic '' linux-headers-generic linux-headers-7.0.0-31-generic \
                    linux-headers-7.0.0-31-generic '' linux-firmware '' grub-pc grub-common thermald '' bpftrace libllvm18 libllvm18 '' cryptsetup-bin libcryptsetup12 libcryptsetup12 ''
                printf '%s\t\t1\t\t%s\t\t\n' linux-generic linux-image-generic,linux-headers-generic,bpftrace,thermald cryptsetup-initramfs cryptsetup-bin language-pack-de ''
            }
            ntl_packages_remove_again remove 'linux-*' remove vlc remove 'grub*' remove 'language-*' remove '*crypt*' remove 'bpf*' alone thermald last yes; echo "= une fois"
            ntl_packages_remove_again remove 'linux-*'
            """);

        Assert.Equal(
        [
            "= sans liste", "alone\tthermald\t1", "asked\tbpftrace\t1", "asked\tlinux-firmware\t1", "asked\tlinux-generic\t1", "asked\tlinux-headers-7.0.0-31-generic\t1", "asked\tlinux-headers-generic\t1",
            "asked\tlinux-image-generic\t1", "unused\tlibllvm18\t1", "= une fois",
        ],
        text.TrimEnd().Split('\n'));
    }

    /// <summary>Un paquet encore là après le retrait a été refusé par le gestionnaire.</summary>
    [Fact]
    public void Each_removed_package_has_its_line_in_the_report()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/effect", "asked\tnano\t1\ndependent\tnano-aide\t1\nunused\tlibx\t1\nalone\tsnapd\t1\nidle\tautre\t1\n").WithFile("/reste", "libx\t\t1\nsnapd\t\t1\n");

        var text = Run(string.Empty, $"ntl_removal_report '{trial.In("/effect")}' '{trial.In("/reste")}'; ntl_report components notFound 'a\"b\\c'");

        Assert.Equal(
            [
                new ReportEntry("components", ReportStatus.Removed, "nano"),
                new ReportEntry("components", ReportStatus.Removed, "nano-aide") { Detail = "dépendant d'un paquet retiré" },
                new ReportEntry("components", ReportStatus.Refused, "libx") { Detail = "devenu inutile" },
                new ReportEntry("components", ReportStatus.Removed, "snapd"),
                new ReportEntry("components", ReportStatus.NotFound, "a\"b\\c"),
            ],
            text.TrimEnd().Split('\n').Select(ReportEntry.TryParse));
    }

    /// <summary>rpm 4 nomme une clé par ses huit derniers chiffres, rpm 6 par son empreinte.</summary>
    [Fact]
    public void Keys_of_build_repositories_leave_the_key_ring()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/keys", "gpg-pubkey-11111111-0\n")
            .WithFile("/prints", string.Concat(new[] { "11111111", "22222222", "33333333", "44444444" }.Select(k => new string('A', 32) + k + "\n")))
            .WithFile("/garde.repo", $"[garde]\ngpgkey=file://{trial.In("/cle-$releasever")}\n").WithFile("/cle-10", "x");
        var tools = $$"""
            NTL_FAMILY=redhat NTL_VERSION=10.1 NTL_REPOSITORIES='{{trial.Root}}'
            ntl_repository_files() { ntl_lines '{{trial.Root}}'/*.repo; }
            ntl_key_fingerprints() { echo {{new string('A', 32)}}33333333; }
            rpm() { if [ "$1" = -e ]; then echo "retrait $2"; else printf 'gpg-pubkey-%s-0\n' 11111111 22222222 33333333 {{new string('a', 32)}}44444444 55555555; fi; }
            """;

        Assert.Equal($"retrait gpg-pubkey-22222222-0\nretrait gpg-pubkey-{new string('a', 32)}44444444-0\n", Run(tools, "ntl_repository_keys_forget"));
    }

    [Fact]
    public void Priority_of_a_deb_repository_package_is_given_to_each_server()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/a.sources", "Types: deb\nURIs: https://a.example/deb http://b.example:8080/x\nSuites: stable\n").WithFile("/b.list", "# deb http://non.example x\ndeb [arch=amd64] https://a.example/autre stable main\ndeb file:///srv/depot ./\n");

        Assert.Equal("a.example\nb.example\n\n", Run(string.Empty, $"ntl_sources_hosts '{trial.In("/a.sources")}' '{trial.In("/b.list")}'"));
    }

    /// <summary>Le nom avec le pays passe avant celui de la langue seule ; une langue sans aucune traduction est dite, une fois.</summary>
    [Theory]
    [InlineData("debian", "pt_BR", "language-pack-pt task-portuguese task-brazilian-portuguese hunspell-pt-br hunspell-pt-pt manpages-pt-br", "language-pack-pt task-brazilian-portuguese manpages-pt-br hunspell-pt-br")]
    [InlineData("debian", "zh_CN", "language-pack-zh-hans language-pack-zh-hant task-chinese-s task-chinese-t manpages-zh", "language-pack-zh-hans task-chinese-s manpages-zh")]
    [InlineData("debian", "zh-TW", "language-pack-zh-hans language-pack-zh-hant task-chinese-s task-chinese-t manpages-zh", "language-pack-zh-hant task-chinese-t manpages-zh")]
    [InlineData("debian", "de", "language-pack-de task-german hunspell-de-de hunspell-de-at", "language-pack-de task-german hunspell-de-de")]
    [InlineData("debian", "de_AT.UTF-8", "language-pack-de hunspell-de-de hunspell-de-at", "language-pack-de hunspell-de-at")]
    [InlineData("debian", "pt_BR", "hunspell-pt-pt", null)]
    [InlineData("debian", "en", "hunspell-en-gb hunspell-en-us", "hunspell-en-us")]
    [InlineData("redhat", "pt_BR", "langpacks-pt langpacks-pt_BR glibc-langpack-pt", "langpacks-pt_BR glibc-langpack-pt")]
    [InlineData("redhat", "de_AT", "langpacks-de glibc-langpack-de", "langpacks-de glibc-langpack-de")]
    [InlineData("arch", "pt_BR", "man-pages-pt_br firefox-i18n-pt-br firefox-i18n-pt-pt libreoffice-fresh-pt libreoffice-fresh-pt-br", "man-pages-pt_br firefox-i18n-pt-br libreoffice-fresh-pt-br")]
    [InlineData("arch", "es", "man-pages-es hunspell-es_es firefox-i18n-es-es firefox-i18n-es-mx libreoffice-fresh-es", "man-pages-es hunspell-es_es firefox-i18n-es-es libreoffice-fresh-es")]
    public void Languages_take_the_names_of_their_country_first(string family, string code, string known, string? expected)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        var tools = $$"""
            NTL_FAMILY={{family}}
            ntl_packages_refresh() { :; }
            ntl_has() { false; }
            ntl_installed() { [ "$NTL_FAMILY" = arch ] && case $1 in firefox | libreoffice-fresh) ;; *) false ;; esac; }
            ntl_packages_known() { grep -xF -f <(ntl_lines {{known}}) || true; }
            ntl_languages_install() { echo "$*"; }
            """;

        Assert.Equal(expected is null ? "##ntlike warning Aucune traduction trouvée : pt_BR\n" : expected + "\n", Run(tools, $"ntl_languages_add full {code}"));
    }

    /// <summary>La langue du système apporte les traductions de ce qui est installé, sans dictionnaire ni avertissement quand il n'y en a pas.</summary>
    [Theory]
    [InlineData("debian", "", "locales language-pack-fr")]
    [InlineData("debian", "manpages libreoffice-common", "locales language-pack-fr manpages-fr libreoffice-l10n-fr")]
    [InlineData("suse", "", "glibc-locale")]
    [InlineData("suse", "hunspell", "glibc-locale myspell-fr_FR")]
    [InlineData("arch", "", "")]
    [InlineData("arch", "hunspell firefox", "hunspell-fr firefox-i18n-fr")]
    [InlineData("redhat", "", "langpacks-fr glibc-langpack-fr")]
    public void Language_of_the_system_follows_what_is_installed(string family, string installed, string expected)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        var tools = $$"""
            NTL_FAMILY={{family}}
            ntl_packages_refresh() { :; }
            ntl_zypper() { :; }
            ntl_has() { false; }
            ntl_installed() { case " {{installed}} " in *" $1 "*) ;; *) false ;; esac; }
            ntl_packages_known() { grep -xF -f <(ntl_lines locales language-pack-fr task-french hunspell-fr manpages-fr libreoffice-l10n-fr langpacks-fr glibc-langpack-fr glibc-locale myspell-fr_FR man-pages-fr firefox-i18n-fr) || true; }
            ntl_languages_install() { echo "$*"; }
            """;

        Assert.Equal(expected.Length == 0 ? string.Empty : expected + "\n", Run(tools, "ntl_languages_add system fr_FR.UTF-8"));
        Assert.Equal(family is "debian" ? "locales\n" : family is "suse" ? "glibc-locale\n" : string.Empty, Run(tools.Replace("installed() {", "installed() { false; return;", StringComparison.Ordinal), "ntl_languages_add system xx_XX"));
    }
}
