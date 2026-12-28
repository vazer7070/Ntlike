using Ntlike.Core.Tests.Platform;

namespace Ntlike.Core.Tests.Linux.Domain;

/// <summary>FreeIPA et LDAP : ce que les étapes écrivent et lancent.</summary>
public sealed class LinuxDirectoryScriptTests
{
    private const string Sssd = "/etc/sssd/sssd.conf";

    /// <summary>Sans être administrateur, le propriétaire d'un fichier ne se change pas.</summary>
    private const string OrdinaryAccount = "NTL_DIR=/absent; chown() { :; }";

    [NonWindowsFact]
    public void TheLdapSectionIsWrittenAndStaysPrivate()
    {
        using var trial = new LinuxStepTrial().WithFile(Sssd, "[sssd]\nservices = nss\n[domain/ancien]\nid_provider = files\n");
        trial.InRoot(OrdinaryAccount, """
            for i in 1 2; do
                ntl_domain directory=ldap name=exemple.lan domain=exemple.lan 'uri=ldap://a.exemple.lan, ldaps://b' base=dc=exemple,dc=lan schema=rfc2307bis signIn=ldap bind=cn=lecture,dc=exemple,dc=lan \
                    startTls=1 trust=1 short=1 offline=1 sudo=1 ssh=1 allow=user:alice 'allow=group:Postes Linux' 'line=ldap_page_size = 500' 'line=[nss]' 'line=filter_users = root'
                PASSWORD=' Mot#de passe ' ntl_ldap_sssd
            done
            """);

        var text = trial.Read(Sssd);
        foreach (var line in new[]
        {
            "domains = exemple.lan", "services = nss, pam, sudo, ssh", "[domain/ancien]", "[domain/exemple.lan]", "id_provider = ldap", "auth_provider = ldap", "ldap_uri = ldap://a.exemple.lan, ldaps://b",
            "ldap_schema = rfc2307bis", "ldap_id_use_start_tls = True", "ldap_tls_reqcert = demand", "ldap_default_bind_dn = cn=lecture,dc=exemple,dc=lan", "ldap_default_authtok_type = password",
            "ldap_default_authtok =  Mot#de passe ", "access_provider = simple", "simple_allow_users = alice", "simple_allow_groups = Postes Linux", "ldap_page_size = 500", "filter_users = root",
        })
        {
            Assert.Single(text.Split('\n'), l => l == line);
        }

        Assert.Equal("600", trial.Mode(Sssd));
    }

    [NonWindowsFact]
    public void AnAnonymousClearLdapReadsWithoutPassword()
    {
        using var trial = new LinuxStepTrial().WithFile("/etc/systemd/system/sssd-nss.socket.wants/sssd-nss.socket");
        trial.InRoot(OrdinaryAccount, """
            ntl_domain directory=ldap name=ldap uri=ldap://10.0.0.2 base=o=exemple schema=ad signIn=krb5 realm=EXEMPLE.LAN server=kdc 'filter=(uid=a*)'
            ntl_ldap_sssd
            """);

        var text = trial.Read(Sssd);
        Assert.Contains("ldap_id_use_start_tls = False\n", text, StringComparison.Ordinal);
        Assert.Contains("ldap_tls_reqcert = never\n", text, StringComparison.Ordinal);
        Assert.Contains("ldap_id_mapping = True\n", text, StringComparison.Ordinal);
        Assert.Contains("krb5_realm = EXEMPLE.LAN\n", text, StringComparison.Ordinal);
        Assert.Contains("access_provider = ldap\n", text, StringComparison.Ordinal);
        Assert.Contains("ldap_access_filter = (uid=a*)\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("authtok", text, StringComparison.Ordinal);
        Assert.DoesNotContain("services =", text, StringComparison.Ordinal);
    }

    /// <summary>Sans domaine DNS, le domaine Kerberos et son serveur, avec un port ou non, suffisent.</summary>
    [NonWindowsFact]
    public void KerberosNeedsNoDnsDomain()
    {
        using var trial = new LinuxStepTrial();
        trial.InRoot(OrdinaryAccount, """
            set -u
            ntl_domain directory=ldap name=ldap uri=ldap://10.0.0.2 base=o=exemple schema=rfc2307 signIn=ldap
            ntl_ldap_sssd
            ntl_domain directory=ldap name=ldap uri=ldap://10.0.0.2 base=o=exemple schema=rfc2307 signIn=krb5 realm=EXEMPLE.LAN server=kdc:8088
            ntl_domain_kerberos
            ntl_ldap_sssd
            """);

        var text = trial.Read("/etc/krb5.conf");
        Assert.Contains("kdc = kdc:8088\n", text, StringComparison.Ordinal);
        Assert.Contains("admin_server = kdc\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("domain_realm", text, StringComparison.Ordinal);
        Assert.Contains("krb5_server = kdc:8088\n", trial.Read(Sssd), StringComparison.Ordinal);
    }

    /// <summary>Le mot de passe n'est jamais sur la ligne de commande : le client le lit sur son entrée.</summary>
    [NonWindowsFact]
    public void TheIpaClientReadsThePasswordOnItsInput()
    {
        const string Tools = """
            python() { local all="$*"; printf 'ENTRÉE %s\n' "$(cat)"; printf '%s ' "ARGUMENTS once=$NTL_ONCE dns=$NTL_DNS" "${@:4}"; echo; case $all in *secret*) ;; esac; case "${*:4}" in *Secret-9*) echo FUITE ;; esac; }
            ntl_live() { return "$LIVE"; }
            """;
        var output = LinuxStepTrial.Functions(Tools, """
            ntl_ipa_python() { echo python; }
            ntl_domain directory=freeIpa domain=exemple.lan method=account account=jointeur host=pc01 homes=1 offline=1 dynamicDns=1 sudo=1 ssh=1 force=1 join=--ssh-trust-dns
            NTL_DOM[fqdn]=pc01.exemple.lan
            LIVE=0 PASSWORD=Secret-9 ntl_ipa_enroll
            ntl_domain directory=freeIpa domain=exemple.lan method=oneTimePassword server=ipa.exemple.lan realm=EXEMPLE.ORG host=pc01 dynamicDns=1 automount=paris
            NTL_DOM[fqdn]=pc01.exemple.lan
            LIVE=1 PASSWORD=Secret-9 ntl_ipa_enroll
            """);

        Assert.Equal(
            [
                "ENTRÉE Secret-9",
                "ARGUMENTS once= dns=1 --unattended --no-ntp --domain=exemple.lan --hostname=pc01.exemple.lan --mkhomedir --enable-dns-updates --force-join --principal=jointeur --ssh-trust-dns",
                "ENTRÉE Secret-9",
                "ARGUMENTS once=1 dns= --unattended --no-ntp --domain=exemple.lan --hostname=pc01.exemple.lan --server=ipa.exemple.lan --realm=EXEMPLE.ORG --no-sudo --no-ssh --no-sshd --no-dns-sshfp --no-krb5-offline-passwords",
            ],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd()));
    }

    /// <summary>Un échec est repris, puis dit ; un emplacement déjà réglé reste.</summary>
    [NonWindowsFact]
    public void MountedFoldersAreTriedAgainThenReported()
    {
        const string Tools = "sleep() { :; }\nntl_ipa_python() { echo python; }\npython() { echo \"$NTL_FQDN ${*:4}\"; [ \"$FAIL\" = 0 ]; }";
        const string Call = "ntl_domain domain=exemple.lan automount=paris\nNTL_DOM[found]=ipa.exemple.lan NTL_DOM[fqdn]=pc01.exemple.lan\nntl_ipa_automount";
        const string Line = "pc01.exemple.lan --unattended --server=ipa.exemple.lan --location=paris\n";
        using var trial = new LinuxStepTrial().WithFile(Sssd, "[domain/exemple.lan]\n");
        Assert.Equal(Line, trial.InRoot(Tools, "FAIL=0\n" + Call));
        Assert.Equal(Line + Line + Line + "##ntlike warning Dossiers montés non réglés : paris\n", trial.InRoot(Tools, "FAIL=1\n" + Call));

        Assert.Empty(trial.InRoot("set -u\n" + Tools, "ntl_domain domain=exemple.lan automount=paris\nntl_ipa_automount"));
        trial.WithFile(Sssd, "[domain/exemple.lan]\nipa_automount_location = paris\n");
        Assert.Empty(trial.InRoot(Tools, "FAIL=1\n" + Call));
    }

    [Theory]
    [InlineData("Joining realm failed: Incorrect password.", "mot de passe à usage unique refusé")]
    [InlineData("Joining realm failed: Host is already joined.", "poste déjà inscrit")]
    [InlineData("kinit: Password incorrect while getting initial credentials", "mot de passe refusé")]
    [InlineData("kinit: Client 'x@EXEMPLE.LAN' not found in Kerberos database while getting initial credentials", "compte inconnu du domaine")]
    [InlineData("Joining realm failed: No permission to join this host to the IPA domain.", "droits insuffisants dans l'annuaire")]
    [InlineData("ipa-client-install: error: unrecognized arguments: --truc", "arguments refusés par ipa-client-install")]
    [InlineData("Cannot contact any KDC for realm 'EXEMPLE.LAN'", "suite")]
    [InlineData("Can't contact LDAP server", "suite")]
    public void ARefusalStopsButANetworkFailureContinues(string message, string expected)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial().WithFile("/journal", message + "\n");
        Assert.Equal(expected, LinuxStepTrial.Functions(string.Empty, $"ntl_domain domain=exemple.lan method=account\nntl_ipa_refusal '{trial.In("/journal")}' || echo suite").Trim());
    }

    [Theory]
    [InlineData("debian", "ubuntu", "freeipa-client sssd-tools libsss-sudo autofs nfs-common -- bind9-dnsutils")]
    [InlineData("redhat", "fedora", "freeipa-client sssd-tools oddjob oddjob-mkhomedir autofs -- libsss_sudo")]
    [InlineData("redhat", "almalinux", "ipa-client sssd-tools oddjob oddjob-mkhomedir autofs -- libsss_sudo")]
    [InlineData("suse", "opensuse-leap", "freeipa-client sssd-tools autofs -- libsss_sudo")]
    [InlineData("arch", "arch", "##ntlike warning Arch Linux n'a pas de client FreeIPA dans ses dépôts.")]
    public void EveryFamilyHasItsPackages(string family, string id, string expected)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        var output = LinuxStepTrial.Functions(string.Empty, $"NTL_FAMILY={family} NTL_ID={id}\nntl_domain_missing() {{ echo \"$*\"; }}\nntl_domain domain=exemple.lan homes=1 sudo=1 dynamicDns=1 automount=default\nntl_ipa_packages");
        Assert.Equal(expected, output.Trim());
    }

    [Theory]
    [InlineData("passwd: files\nsudoers: files\n", "passwd: files\nsudoers: files sss\n")]
    [InlineData("passwd: files\nsudoers: files sss\n", "passwd: files\nsudoers: files sss\n")]
    [InlineData("passwd: files\n", "passwd: files\nsudoers: files sss\n")]
    public void SudoReadsTheDirectoryOnce(string before, string after)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial().WithFile("/etc/nsswitch.conf", before);
        trial.InRoot(string.Empty, "for i in 1 2; do ntl_domain_sudo_rules; done");
        Assert.Equal(after, trial.Read("/etc/nsswitch.conf"));
    }
}
