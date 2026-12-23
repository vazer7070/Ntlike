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
}
