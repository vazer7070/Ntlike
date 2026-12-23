using Ntlike.Core.Linux.Hosts;

namespace Ntlike.Core.Tests.Linux.Packages;

/// <summary>Fonctions bash des paquets et des dépôts, avec de faux gestionnaires : ce qu'elles leur demandent, et ce qu'elles disent.</summary>
public class LinuxPackageShellTests
{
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
            Assert.Equal(expected, LinuxStepTrial.Functions(Managers + $"NTL_FAMILY={family} NTL_ID={distribution}", "ntl_packages_upgrade " + choice).Trim());
        }
    }

    [Theory]
    [InlineData("opensuse-leap", "patch --auto-agree-with-licenses --category security", false)]
    [InlineData("opensuse-tumbleweed", "dist-upgrade --auto-agree-with-licenses", true)]
    public void Automatic_security_updates_never_do_nothing(string distribution, string command, bool isWarned)
    {
        if (LinuxStepTrial.IsAvailable)
        {
            var text = LinuxStepTrial.Functions(Managers + $"NTL_FAMILY=suse NTL_ID={distribution}", "ntl_updates_automatic security");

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
            Assert.Equal(expected, LinuxStepTrial.Functions(tools + "NTL_FAMILY=" + family, "ntl_install /x/htop.rpm").Trim());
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
            var text = LinuxStepTrial.Functions($"zypper() {{ return {code}; }}\nntl_network_wait() {{ :; }}\nNTL_FAMILY=suse", "code=0; ntl_install htop || code=$?; echo \"fin $code\"");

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
            LinuxStepTrial.Functions(tools, "ntl_repositories_change remove ubuntu archive.canonnical.com archive.ubuntu.com ppa:absent/x ppa:equipe/outils"));
        Assert.Equal(
            "##ntlike warning Dépôt absent : autre\n",
            LinuxStepTrial.Functions(tools + "NTL_FAMILY=redhat", "ntl_repositories_change disable outils editeur rpm.example autre"));
    }
}
