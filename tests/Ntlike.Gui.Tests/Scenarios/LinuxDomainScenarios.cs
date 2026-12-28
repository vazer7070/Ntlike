using Ntlike.App.ViewModels.Linux;
using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Page « Domaine » d'une image Linux : Active Directory, FreeIPA et LDAP, remplis puis avec des erreurs.</summary>
internal sealed class LinuxDomainScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(LinuxDomainViewModel)];

    public IEnumerable<GuiScenario> Scenarios =>
    [
        new("linux-domaine", static (host, _) => LinuxNetworkScenarios.Open(host, Filled())),
        new("linux-domaine-hors-ligne", static (host, _) => LinuxNetworkScenarios.Open(host, Offline())),
        new("linux-domaine-erreurs", static (host, _) => LinuxNetworkScenarios.Open(host, Wrong())),
        new("linux-domaine-aucun", static (host, _) => LinuxNetworkScenarios.Open(host, new Preset { Name = "Postes", System = PresetSystem.Linux })),
        new("linux-domaine-freeipa", static (host, _) => LinuxNetworkScenarios.Open(host, FreeIpa())),
        new("linux-domaine-freeipa-cles", static (host, _) => LinuxNetworkScenarios.Open(host, IpaKeys())),
        new("linux-domaine-ldap", static (host, _) => LinuxNetworkScenarios.Open(host, Ldap())),
        new("linux-domaine-ldap-erreurs", static (host, _) => LinuxNetworkScenarios.Open(host, WrongLdap())),
    ];

    private static Preset Filled()
    {
        var preset = new Preset { Name = "Postes", System = PresetSystem.Linux };
        preset.Linux.Identity.HostName = "poste-{SERIAL:8}";
        var domain = preset.Linux.Domain;
        (domain.Enabled, domain.Domain, domain.Account, domain.Password) = (true, "contoso.local", @"CONTOSO\jonction", SecretValue.FromProtected("dpapi-user", "AAAA"));
        domain.OrganizationalUnit = "OU=Linux,OU=Postes,DC=contoso,DC=local";
        domain.Allow.AddRange(["dupont", "@Postes Linux"]);
        domain.Administrators.Add("@Support");
        domain.Server = "dc1.contoso.local";
        domain.DnsServers.AddRange(["192.168.1.10", "192.168.1.11"]);
        domain.ExtraLines.AddRange(["ldap_search_base = OU=Siège,DC=contoso,DC=local", "[nss]", "homedir_substring = /home"]);
        return preset;
    }

    private static Preset FreeIpa()
    {
        var preset = Filled();
        var domain = preset.Linux.Domain;
        (domain.Directory, domain.Account, domain.Server) = (LinuxDirectory.FreeIpa, "jonction", null);
        (domain.CertificateAuthority, domain.AutomountLocation, domain.JoinArguments) = (@"{preset}\ipa.crt", "default", "--ssh-trust-dns");
        domain.ExtraLines.Clear();
        return preset;
    }

    private static Preset IpaKeys()
    {
        var preset = FreeIpa();
        var domain = preset.Linux.Domain;
        (domain.Method, domain.KeytabFile, domain.Account, domain.Password, domain.OrganizationalUnit) = (LinuxDomainMethod.Keytab, @"{preset}\poste1.keytab", null, null, null);
        preset.Linux.Identity.HostName = "poste1";
        return preset;
    }

    private static Preset Ldap()
    {
        var preset = Filled();
        var domain = preset.Linux.Domain;
        (domain.Directory, domain.Domain, domain.Account) = (LinuxDirectory.Ldap, string.Empty, "cn=lecture,dc=contoso,dc=local");
        domain.Ldap.Servers.AddRange(["ldap1.contoso.local", "ldaps://ldap2.contoso.local"]);
        (domain.Ldap.SearchBase, domain.Ldap.SignIn, domain.Ldap.KerberosServer) = ("dc=contoso,dc=local", LinuxLdapSignIn.Kerberos, "kdc.contoso.local");
        domain.Realm = "CONTOSO.LOCAL";
        domain.ExtraLines.Clear();
        return preset;
    }

    private static Preset WrongLdap()
    {
        var preset = Ldap();
        var domain = preset.Linux.Domain;
        (domain.Account, domain.Password, domain.CertificateAuthority) = ("lecture", null, @"{preset}\racine.pfx");
        domain.Ldap.Servers.Add("http://ldap3");
        (domain.Ldap.SearchBase, domain.Ldap.StartTls, domain.Ldap.AccessFilter, domain.Realm) = ("contoso", false, "(uid=a*", "CONTOSO LOCAL");
        return preset;
    }

    private static Preset Offline()
    {
        var preset = Filled();
        preset.Linux.Identity.HostName = "poste1";
        (preset.Linux.Domain.Method, preset.Linux.Domain.KeytabFile, preset.Linux.Domain.Client) = (LinuxDomainMethod.Keytab, @"{preset}\poste1.txt", LinuxDomainClient.Winbind);
        return preset;
    }

    private static Preset Wrong()
    {
        var preset = new Preset { Name = "Postes", System = PresetSystem.Linux };
        preset.Linux.Identity.HostName = "poste-comptabilite-{SERIAL:8}";
        var domain = preset.Linux.Domain;
        (domain.Enabled, domain.Domain, domain.When, domain.OrganizationalUnit) = (true, "contoso local", LinuxDomainTime.Build, "Postes");
        domain.Allow.Add("@");
        domain.Administrators.Add("a:b");
        (domain.Server, domain.HomeFolder, domain.GroupPolicyAccess, domain.RetryCount) = ("192.168.1.10", "home/%u", true, 0);
        domain.DnsServers.Add("dc1");
        domain.ExtraLines.Add("debug_level 7");
        return preset;
    }
}
