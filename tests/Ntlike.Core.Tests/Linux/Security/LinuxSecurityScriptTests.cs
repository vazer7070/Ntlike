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
}
