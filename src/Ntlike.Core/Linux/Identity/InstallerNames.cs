using System.Text.RegularExpressions;
using Ntlike.Core.Files;
using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Identity;

/// <summary>
/// Noms de compte que les installeurs de Debian et d'Ubuntu ne créent pas : une installation sans question s'arrête sur leur refus. NTLike crée alors le
/// compte lui-même, dans l'image ou à la fin de l'installation.
/// </summary>
internal static partial class InstallerNames
{
    [GeneratedRegex("^[a-z_][a-z0-9_-]{0,31}$", RegexOptions.CultureInvariant)]
    private static partial Regex Form();

    /// <summary>Liste <c>reserved-usernames</c> du paquet user-setup ; Subiquity et ubiquity ont la même.</summary>
    private static readonly HashSet<string> Reserved = Words("""
        root daemon bin sys sync games man lp mail news uucp proxy www-data backup list irc gnats nobody adm tty disk kmem dialout fax voice cdrom floppy tape sudo audio
        dip operator src shadow utmp video sasl plugdev staff users nogroup netplan ftn mysql tac-plus alias qmail qmaild qmails qmailr qmailq qmaill qmailp asterisk
        vpopmail vchkpw slurm hacluster haclient grsec-tpe grsec-sock-all grsec-sock-clt grsec-sock-srv grsec-proc ceph opensrf libvirt-qemu admin Debian-exim bind crontab
        cupsys dcc dhcp dictd dnsmasq dovecot fetchmail firebird ftp fuse gdm haldaemon hplilp identd input jwhois klog kvm lpadmin maas messagebus mythtv netdev powerdev
        radvd render saned sbuild scanner sgx slocate ssh sshd ssl-cert sslwrap statd syslog telnetd tftpd
        """);

    /// <summary>Autres comptes et groupes des images d'Ubuntu et des paquets courants : « useradd » échoue quand le groupe du nouveau compte existe déjà.</summary>
    private static readonly HashSet<string> Taken = Words("""
        avahi avahi-autoipd bluetooth clock colord cups-browsed cups-pk-helper dhcpcd fwupd-refresh geoclue gnome-initial-setup gnome-remote-desktop hplip kernoops landscape
        lightdm lxd mlocate nm-openvpn nopasswdlogin pipewire polkitd pulse pulse-access rdma rtkit sambashare sddm speech-dispatcher sssd tcpdump tss usbmux uuidd whoopsie
        _apt _chrony _ssh systemd-journal systemd-network systemd-oom systemd-resolve systemd-timesync systemd-coredump debian-tor docker libvirt libvirtd wireshark vboxusers
        postgres redis mongodb rabbitmq elasticsearch grafana prometheus zabbix jenkins gitlab-runner nginx apache tomcat squid postfix postdrop ntp chrony i2c gpio spi wheel
        """);

    /// <summary>L'installeur sait créer ce compte ; un groupe du preset au même nom l'en empêche aussi.</summary>
    public static bool CanCreate(LinuxInstaller installer, LinuxIdentityOptions identity, string name) =>
        installer is not (LinuxInstaller.Subiquity or LinuxInstaller.DesktopProvision or LinuxInstaller.DebianInstaller or LinuxInstaller.Ubiquity)
        || (Problem(name) is null && !Taken.Contains(name) && identity.Groups.All(g => g.Name != name));

    /// <summary>Ce que l'installeur reproche à un nom, ou null.</summary>
    /// <param name="name">Nom du compte.</param>
    /// <param name="isSubiquity">Seul Subiquity accepte un « _ » au début.</param>
    public static string? Problem(string name, bool isSubiquity = false) =>
        Reserved.Contains(name) ? $"« {name} » est réservé, l'installeur s'arrêtera."
        : !Form().IsMatch(name) || (!isSubiquity && name[0] == '_') ? $"« {ShortText.Cut(name, 40)} » est refusé par l'installeur : minuscules, chiffres, « - » et « _ »."
        : null;

    private static HashSet<string> Words(string text) => new(text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
}
