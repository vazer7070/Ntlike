using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Platform;

namespace Ntlike.Core.Tests.Linux.Security;

/// <summary>Fonctions de <c>security.sh</c>, exécutées dans un dossier temporaire.</summary>
public sealed class LinuxSecurityScriptTests
{
    private const string Tools = """
        ntl_provide() { command -v "$1" >/dev/null; }
        systemctl() { :; }
        ntl_ssh_units() { echo ssh.service; }
        ntl_ssh_keys() { :; }
        """;

    private const string SshFile = "/etc/ssh/sshd_config.d/00-ntlike.conf";

    /// <summary><c>linux.security.ssh</c> s'ajoute aux réglages du catalogue, écrits avant lui dans le même fichier.</summary>
    [NonWindowsFact]
    public void Ssh_keeps_the_settings_of_the_catalogue()
    {
        using var trial = new LinuxStepTrial().WithFile("/etc/ssh/sshd_config", "Port 22\nX11Forwarding yes\n").WithFile("/etc/ssh/sshd_config.d/50-autre.conf", "Port 2200\n");
        trial.InRoot(Tools + "\nsshd() { :; }", $"""
            ntl_setting_key {SshFile} '' PasswordAuthentication 'PasswordAuthentication no'
            ntl_setting_key {SshFile} '' MaxAuthTries 'MaxAuthTries 3'
            ntl_setting_key {SshFile} '' PermitRootLogin 'PermitRootLogin no'
            for i in 1 2; do ntl_ssh enabled=1 port=2222 password= root=yes allow=@admins allow=alice; done
            """);

        Assert.Equal("Include /etc/ssh/sshd_config.d/*.conf", trial.Read("/etc/ssh/sshd_config").Split('\n')[0].Replace(trial.Root, string.Empty, StringComparison.Ordinal));
        Assert.Contains("#Port 22\n", trial.Read("/etc/ssh/sshd_config"), StringComparison.Ordinal);
        Assert.Equal("#Port 2200\n", trial.Read("/etc/ssh/sshd_config.d/50-autre.conf"));
        Assert.Contains("PasswordAuthentication no\n", trial.Read("/etc/ssh/sshd_config"), StringComparison.Ordinal);
        Assert.Equal("Port 2222\nPermitRootLogin yes\nAllowGroups admins\nMatch User alice\n    AllowGroups *\nMatch all\n", trial.Read(SshFile));
    }

    [NonWindowsFact]
    public void Ssh_values_replace_those_of_the_catalogue()
    {
        using var trial = new LinuxStepTrial().WithFile("/etc/ssh/sshd_config", "Include /etc/ssh/sshd_config.d/*.conf\n");
        File.WriteAllText(trial.In("/etc/ssh/sshd_config"), $"Include {trial.Root}/etc/ssh/sshd_config.d/*.conf\n");
        trial.InRoot(Tools + "\nsshd() { :; }", $"""
            ntl_setting_key {SshFile} '' PasswordAuthentication 'PasswordAuthentication no'
            ntl_setting_key {SshFile} '' MaxAuthTries 'MaxAuthTries 3'
            ntl_setting_key {SshFile} '' AllowGroups 'AllowGroups anciens'
            ntl_setting_key {SshFile} '' Port 'Port 2200'
            ntl_ssh enabled=1 port=2222 password=yes root= allow=alice
            """);

        Assert.Equal("PasswordAuthentication yes\nMaxAuthTries 3\nPort 2222\nAllowUsers alice\n", trial.Read(SshFile));
        Assert.Equal("600", trial.Mode(SshFile));
    }

    [NonWindowsFact]
    public void An_undeclared_port_is_reported_with_SELinux()
    {
        using var trial = new LinuxStepTrial();
        foreach (var (state, port, isRefused) in new[] { ("enforcing", 2222, true), ("enforcing", 22, false), ("disabled", 2222, false) })
        {
            trial.WithFile("/etc/selinux/config", $"SELINUX={state}\n");
            var call = $"ntl_setting_key {SshFile} '' Port 'Port {port}'";

            Assert.Equal(isRefused ? "##ntlike warning SELinux : port SSH 2222 à déclarer.\n" : string.Empty, trial.InRoot("ntl_provide() { return 1; }", call));
            Assert.Equal(isRefused ? "port -N -a -t ssh_port_t -p tcp 2222\n" : string.Empty, trial.InRoot("ntl_provide() { :; }\nsemanage() { echo \"$@\"; }", call));
        }
    }

    /// <summary>Des fichiers de même nom, ou dont l'un commence comme l'autre, restent tous.</summary>
    [NonWindowsFact]
    public void Every_authority_stays()
    {
        using var trial = new LinuxStepTrial();
        Directory.CreateDirectory(trial.In("/inputs"));
        for (var i = 1; i <= 3; i++)
        {
            File.WriteAllText(trial.In($"/inputs/autorite-{i}"), $"-----BEGIN CERTIFICATE-----\nQ{i}==\n-----END CERTIFICATE-----\n");
        }

        trial.WithFile("/etc/pki/ca-trust/source/anchors/ntlike-ancien.crt").WithFile("/etc/pki/ca-trust/source/anchors/autre.crt");
        trial.InRoot("ntl_provide() { :; }\nupdate-ca-trust() { :; }\nopenssl() { :; }\nNTL_FAMILY=redhat NTL_DIR=" + trial.Root,
            "for i in 1 2; do ntl_authorities autorite-1 contoso-racine autorite-2 contoso autorite-3 contoso; done");

        Assert.Equal(["autre.crt", "ntlike-1-contoso-racine.crt", "ntlike-2-contoso.crt", "ntlike-3-contoso.crt"],
            Directory.GetFiles(trial.In("/etc/pki/ca-trust/source/anchors")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Contains("Q2==", trial.Read("/etc/pki/ca-trust/source/anchors/ntlike-2-contoso.crt"), StringComparison.Ordinal);
    }

    /// <summary>Une clé donnée à root suffit pour ouvrir une session, tant que root est admis.</summary>
    [Fact]
    public void Keys_of_root_count()
    {
        Assert.DoesNotContain("NTL-LSEC-112", Codes(null));
        Assert.Contains("NTL-LSEC-112", Codes(false));

        static IEnumerable<string> Codes(bool? root)
        {
            var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
            preset.Linux.Identity.RootSshKeys.Add("ssh-ed25519 AAAA");
            preset.Linux.Security.Ssh.PasswordAuthentication = false;
            preset.Linux.Security.Ssh.RootLogin = root;
            return PresetValidator.Validate(preset).Select(i => i.Code);
        }
    }

    /// <summary>Seules les clés faites par la machine qui construit partent ; chaque poste fait les siennes.</summary>
    [NonWindowsFact]
    public void Host_keys_of_the_builder_are_made_again()
    {
        using var trial = new LinuxStepTrial();
        var name = LinuxStepTrial.Bash("uname -n").Text.Trim();
        foreach (var (key, comment) in new[] { ("rsa", $"root@{name}"), ("ecdsa", $"root@{name}"), ("ed25519", "root@serveur-de-la-salle") })
        {
            trial.WithFile($"/etc/ssh/ssh_host_{key}_key", key).WithFile($"/etc/ssh/ssh_host_{key}_key.pub", $"ssh-{key} AAAA {comment}\n");
        }

        const string tools = "ssh-keygen() { :; }\nsystemctl() { echo \"$@\"; }\nntl_ssh_units() { echo ssh.service; }";
        trial.WithFile("/usr/lib/systemd/system/sshd-keygen.service", "[Unit]\nConditionFirstBoot=yes\n");
        Assert.Equal("enable ntlike-ssh-keys.service\n", trial.InRoot(tools, "ntl_ssh_keys"));
        Assert.Equal(["ssh_host_ed25519_key", "ssh_host_ed25519_key.pub"], Directory.GetFiles(trial.In("/etc/ssh")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Contains("ConditionPathExists=|!", trial.Read("/etc/systemd/system/ntlike-ssh-keys.service"), StringComparison.Ordinal);

        trial.WithFile("/usr/lib/systemd/system/sshd-keygen.target");
        Assert.Equal(string.Empty, trial.InRoot(tools, "ntl_ssh_keys"));
    }

    /// <summary>ufw applique son propre fichier après celui du système, même installé après les réglages.</summary>
    [NonWindowsFact]
    public void Ufw_keeps_the_sysctl_values_of_the_settings()
    {
        using var trial = new LinuxStepTrial().WithFile("/etc/ufw/sysctl.conf", "net/ipv4/icmp_echo_ignore_all=0\nnet/ipv4/conf/all/log_martians=0\n");
        trial.InRoot(string.Empty, "ntl_setting_sysctl net.ipv4.icmp_echo_ignore_all 1; ntl_setting_sysctl vm.swappiness 10");
        Assert.Equal("net/ipv4/icmp_echo_ignore_all=1\nnet/ipv4/conf/all/log_martians=0\n", trial.Read("/etc/ufw/sysctl.conf"));

        trial.WithFile("/etc/ufw/sysctl.conf", "net/ipv4/icmp_echo_ignore_all=0\n");
        trial.InRoot(string.Empty, "NTL_FW=ufw NTL_FW_ENABLED=''; ntl_firewall_end");
        Assert.Equal("net/ipv4/icmp_echo_ignore_all=1\n", trial.Read("/etc/ufw/sysctl.conf"));
    }
}
