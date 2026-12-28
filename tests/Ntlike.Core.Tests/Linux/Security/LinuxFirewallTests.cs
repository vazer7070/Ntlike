using System.Net;
using Ntlike.Core.Linux.Devices;
using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Security;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Platform;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Security;

/// <summary>Règles du pare-feu dans les deux sens.</summary>
public sealed class LinuxFirewallTests
{
    /// <summary>Sans rien de nouveau dans le preset, l'étape est celle d'avant.</summary>
    [Fact]
    public void Existing_presets_keep_their_step() =>
        Assert.Equal("ntl_firewall_begin '1' 1\nntl_firewall_rule '22' 'tcp' '' '0'\nntl_firewall_end", Body(new() { Enabled = true, Rules = [new() { Port = "22", Protocol = "tcp" }] }));

    [Fact]
    public void Outgoing_rules_have_a_direction_and_a_destination()
    {
        var firewall = new LinuxFirewallOptions
        {
            Enabled = true,
            BlockOutgoing = true,
            Rules =
            [
                Out("443", "tcp"),
                new() { Destination = "198.51.100.0/24", Direction = LinuxFirewallDirection.Outgoing, Block = true },
                new() { Port = "22", Destination = "192.0.2.1" },
            ],
        };

        Assert.Equal("""
            ntl_firewall_begin '1' 1 1
            ntl_firewall_rule '' '' '' '1' '1' '198.51.100.0/24'
            ntl_firewall_rule '443' 'tcp' '' '0' '1' ''
            ntl_firewall_rule '22' '' '' '0' '' '192.0.2.1'
            ntl_firewall_end
            """, Body(firewall));
        Assert.Equal(["refuse en sortie tout vers 198.51.100.0/24", "autorise en sortie 443/tcp", "autorise 22 vers 192.0.2.1"],
            firewall.Rules.OrderByDescending(r => r.Block).Select(LinuxSecurityModule.DescribeRule));
    }

    [Theory]
    [InlineData("", null, "198.51.100.0/24", true)]
    [InlineData("443", null, null, true)]
    [InlineData("https", "tcp", null, true)]
    [InlineData("400-500", null, "198.51.0.0/16", true)]
    [InlineData("443", "udp", null, false)]
    [InlineData("80", null, null, false)]
    [InlineData("443", null, "192.0.2.0/24", false)]
    [InlineData("outil-maison", null, null, true)]
    public void A_need_is_compared_with_the_rules(string port, string? protocol, string? destination, bool isOpen)
    {
        var firewall = new LinuxFirewallOptions { Enabled = true, BlockOutgoing = true, Rules = [new() { Port = port, Protocol = protocol, Destination = destination, Direction = LinuxFirewallDirection.Outgoing }] };

        Assert.Equal(isOpen, LinuxFirewallNeeds.IsOpen(new("dépôts", "198.51.100.7", 443), firewall));
    }

    [Fact]
    public void Only_a_sure_refusal_is_reported()
    {
        var need = new LinuxFirewallNeed("dépôts", "depot.exemple", 443);
        LinuxFirewallOptions Blocking(string port, string? destination) => new() { Rules = [new() { Port = port, Destination = destination, Direction = LinuxFirewallDirection.Outgoing, Block = true }] };

        Assert.False(LinuxFirewallNeeds.IsOpen(need, Blocking("443", null)));
        Assert.True(LinuxFirewallNeeds.IsOpen(need, Blocking("443", "192.0.2.0/24")));
        Assert.True(LinuxFirewallNeeds.IsOpen(need, Blocking("outil-maison", null)));
        Assert.True(LinuxFirewallNeeds.Contains("2001:db8::/33", IPAddress.Parse("2001:db8:7fff::1")));
        Assert.False(LinuxFirewallNeeds.Contains("2001:db8::/33", IPAddress.Parse("2001:db8:8000::1")));
    }

    [Fact]
    public void What_the_preset_needs_is_known()
    {
        var preset = new Preset { System = PresetSystem.Linux };
        var linux = preset.Linux;
        linux.Security.Firewall = new() { Enabled = true, BlockOutgoing = true, Rules = [Out("443", "tcp")] };
        linux.Identity.TimeServers.Add("temps.exemple");
        linux.Domain.Enabled = true;
        linux.Domain.Domain = "exemple.test";
        linux.Domain.DnsServers.Add("192.0.2.53");
        linux.Repositories.Add.AddRange([new() { Url = "https://depot.exemple/deb" }, new() { Url = "http://ancien.exemple:8080/deb" }, new() { Url = "http://construction.exemple", BuildOnly = true }]);
        linux.Shares.AddRange([new() { Source = @"\\fichiers\commun" }, new() { Source = "[2001:db8::5]:/export" }]);
        linux.Printers.Add(new LinuxPrinterOptions { Name = "Hall", Address = "192.0.2.20" });
        linux.Packages.AutomaticUpdates = LinuxAutomaticUpdates.All;
        preset.Deployment.Fog.Enabled = true;
        preset.Deployment.Fog.InstallClient = true;
        preset.Deployment.Fog.ServerUrl = "http://fog.exemple/fog";

        Assert.Equal(
        [
            "DNS : 192.0.2.53, 53/udp", "heure : temps.exemple, 123/udp", "domaine : exemple.test, 88/tcp", "domaine : exemple.test, 389/tcp", "domaine : exemple.test, 464/tcp",
            "dépôts : ancien.exemple, 8080/tcp", "mises à jour : 80/tcp", "FOG : fog.exemple, 80/tcp", "partages : fichiers, 445/tcp", "partages : 2001:db8::5, 2049/tcp", "imprimantes : 192.0.2.20, 631/tcp",
        ], LinuxFirewallNeeds.Closed(preset, LinuxSamples.UbuntuServer()).Select(n => n.ToString()));

        linux.Network.Proxy.Url = "http://proxy.exemple:3128";
        var closed = LinuxFirewallNeeds.Closed(preset, LinuxSamples.UbuntuServer()).Select(n => n.ToString()).ToList();
        Assert.Contains("proxy : proxy.exemple, 3128/tcp", closed);
        Assert.DoesNotContain(closed, n => n.StartsWith("dépôts", StringComparison.Ordinal) || n.StartsWith("mises", StringComparison.Ordinal));

        linux.Security.Firewall.BlockOutgoing = false;
        Assert.Empty(LinuxFirewallNeeds.Closed(preset, null));
    }

    [Fact]
    public void Every_directory_and_subscription_has_its_ports()
    {
        var preset = new Preset { System = PresetSystem.Linux };
        var linux = preset.Linux;
        linux.Security.Firewall = new() { Enabled = true, BlockOutgoing = true };
        var domain = linux.Domain;
        (domain.Enabled, domain.Directory, domain.Domain, domain.Server) = (true, LinuxDirectory.FreeIpa, "exemple.test", "ipa.exemple.test");
        string[] Needs(LinuxImageInfo? image = null) => [.. LinuxFirewallNeeds.Closed(preset, image).Select(n => n.ToString())];

        Assert.Equal(["DNS : 53/udp", "domaine : ipa.exemple.test, 80/tcp", "domaine : ipa.exemple.test, 88/tcp", "domaine : ipa.exemple.test, 389/tcp", "domaine : ipa.exemple.test, 443/tcp", "domaine : ipa.exemple.test, 464/tcp", "heure : ipa.exemple.test, 123/udp"], Needs());

        (domain.Directory, domain.Client, domain.TimeFromDomain) = (LinuxDirectory.ActiveDirectory, LinuxDomainClient.Winbind, false);
        Assert.Contains("domaine : ipa.exemple.test, 445/tcp", Needs());

        domain.Directory = LinuxDirectory.Ldap;
        domain.Ldap.Servers.AddRange(["ldaps://192.0.2.7", "ldap://192.0.2.8:1389"]);
        Assert.Equal(["annuaire : 192.0.2.7, 636/tcp", "annuaire : 192.0.2.8, 1389/tcp"], Needs());
        (domain.Ldap.SignIn, domain.Ldap.KerberosServer) = (LinuxLdapSignIn.Kerberos, "192.0.2.9:750");
        Assert.Contains("Kerberos : 192.0.2.9, 750/tcp", Needs());

        domain.Enabled = false;
        linux.Registration.Key = SecretValue.FromPlain("jeton");
        Assert.Equal(["DNS : 53/udp", "abonnement : contracts.canonical.com, 443/tcp"], Needs(LinuxSamples.UbuntuServer()));
    }

    /// <summary>FreeIPA et LDAP ont leurs ports ; un serveur LDAP peut avoir le sien.</summary>
    [Theory]
    [InlineData(LinuxDirectory.FreeIpa, "", "domaine : exemple.test, 80/tcp|domaine : exemple.test, 88/tcp|domaine : exemple.test, 389/tcp|domaine : exemple.test, 443/tcp|domaine : exemple.test, 464/tcp|heure : exemple.test, 123/udp")]
    [InlineData(LinuxDirectory.Ldap, "", "annuaire : exemple.test, 389/tcp")]
    [InlineData(LinuxDirectory.Ldap, "ldaps://a.exemple b.exemple:3389", "annuaire : a.exemple, 636/tcp|annuaire : b.exemple, 3389/tcp")]
    public void Each_directory_has_its_ports(LinuxDirectory directory, string servers, string expected)
    {
        var preset = new Preset { System = PresetSystem.Linux };
        var domain = preset.Linux.Domain;
        preset.Linux.Security.Firewall = new() { Enabled = true, BlockOutgoing = true };
        (domain.Enabled, domain.Directory, domain.Domain) = (true, directory, "exemple.test");
        domain.Ldap.Servers.AddRange(servers.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(expected.Split('|').Prepend("DNS : 53/udp"), LinuxFirewallNeeds.Closed(preset, null).Select(n => n.ToString()));

        (domain.Ldap.SignIn, domain.Ldap.KerberosServer) = (LinuxLdapSignIn.Kerberos, "kdc.exemple");
        var closed = LinuxFirewallNeeds.Closed(preset, null).Select(n => n.ToString()).ToList();
        Assert.Equal(directory == LinuxDirectory.Ldap, closed.Contains("Kerberos : kdc.exemple, 88/tcp"));
    }

    /// <summary>nftables : la chaîne de sortie n'existe que si elle sert.</summary>
    [NonWindowsFact]
    public void Nftables_filters_what_leaves_only_when_asked()
    {
        const string tools = "command() { [ \"$1\" = -v ] && [ \"$2\" = nft ] && echo /usr/sbin/nft; }\nntl_provide() { return 1; }\nsystemctl() { :; }\nunshare() { :; }\nntl_live() { return 1; }\nNTL_FAMILY=arch";
        const string file = "/etc/nftables.d/ntlike.nft";
        using var trial = new LinuxStepTrial();
        trial.InRoot(tools, "ntl_firewall_begin 1 1; ntl_firewall_rule 22 tcp '' 0; ntl_firewall_end", hasTarget: true);
        Assert.DoesNotContain("output", trial.Read(file), StringComparison.Ordinal);

        trial.InRoot(tools, "ntl_firewall_begin 1 1 1; ntl_firewall_rule '' '' 192.0.2.6 1; ntl_firewall_rule 443 tcp '' 1 1 2001:db8::/32; ntl_firewall_rule '' tcp '' 0 1 198.51.100.0/24; ntl_firewall_end", hasTarget: true);
        var text = trial.Read(file);
        Assert.Contains("        ip saddr 192.0.2.6 drop\n    }\n    chain output {\n        type filter hook output priority filter; policy drop;\n", text, StringComparison.Ordinal);
        Assert.EndsWith("        ip6 daddr 2001:db8::/32 tcp dport 443 drop\n        ip daddr 198.51.100.0/24 meta l4proto tcp accept\n    }\n}\n", text, StringComparison.Ordinal);
    }

    /// <summary>Ping et protocoles sans port : IPv4 et IPv6, dans les deux sens.</summary>
    [NonWindowsFact]
    public void Ping_has_its_own_rule()
    {
        const string rules = "ntl_firewall_rule '' icmp '' 1; ntl_firewall_rule '' icmp '' 0 1 192.0.2.0/24; ntl_firewall_rule '' gre '' 0 1; ntl_firewall_end";
        const string tools = "command() { [ \"$1\" = -v ] && [ \"$2\" = nft ] && echo /usr/sbin/nft; }\nntl_provide() { return 1; }\nsystemctl() { :; }\nunshare() { :; }\nntl_live() { return 1; }\nNTL_FAMILY=arch";
        using var trial = new LinuxStepTrial();
        trial.InRoot(tools, "ntl_firewall_begin 1 1 1; " + rules, hasTarget: true);
        var text = trial.Read("/etc/nftables.d/ntlike.nft");
        Assert.Contains("        icmp type echo-request drop\n        icmpv6 type echo-request drop\n        meta l4proto { icmp, ipv6-icmp } accept\n", text, StringComparison.Ordinal);
        Assert.EndsWith("        ip daddr 192.0.2.0/24 icmp type echo-request accept\n        meta l4proto 47 accept\n    }\n}\n", text, StringComparison.Ordinal);

        text = LinuxStepTrial.Functions("""
            NTL_FAMILY=redhat
            command() { [ "$1" = -v ] && [ "$2" = firewall-offline-cmd ]; }
            ntl_live() { return 1; }
            systemctl() { :; }
            firewall-offline-cmd() { echo "$*" >&2; }
            """, "ntl_firewall_begin 1 1; " + rules);
        Assert.Contains("--zone=ntlike --add-rich-rule=rule icmp-type name=\"echo-request\" drop\n", text, StringComparison.Ordinal);
        Assert.Contains("--policy=ntlike-out --add-rich-rule=rule family=\"ipv4\" destination address=\"192.0.2.0/24\" icmp-type name=\"echo-request\" accept\n", text, StringComparison.Ordinal);
        Assert.Contains("--policy=ntlike-out --add-protocol=gre\n", text, StringComparison.Ordinal);
    }

    /// <summary>firewalld : politique depuis la version 0.9, règles directes avant ; une destination seule passe par protocole si elle est refusée.</summary>
    [NonWindowsFact]
    public void Firewalld_uses_what_its_version_knows()
    {
        const string recent = """
            NTL_FAMILY=redhat
            command() { [ "$1" = -v ] && [ "$2" = firewall-offline-cmd ]; }
            ntl_live() { return 1; }
            systemctl() { :; }
            firewall-offline-cmd() { case $* in *--info-service*) return 1 ;; *'24" drop') return 1 ;; --get-policies) return 0 ;; esac; echo "$*" >&2; }
            """;
        const string rules = "ntl_firewall_begin 1 1; ntl_firewall_rule '' '' '' 1 1 198.51.100.0/24; ntl_firewall_rule 443 tcp '' 0 1; ntl_firewall_end";
        var text = LinuxStepTrial.Functions(recent, rules);
        Assert.Contains("--policy=ntlike-out --add-egress-zone=ANY\n", text, StringComparison.Ordinal);
        Assert.Contains("--policy=ntlike-out --add-rich-rule=rule family=\"ipv4\" destination address=\"198.51.100.0/24\" protocol value=\"icmp\" drop\n", text, StringComparison.Ordinal);
        Assert.Contains("--policy=ntlike-out --add-port=443/tcp\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("--set-target=DROP", text, StringComparison.Ordinal);

        text = LinuxStepTrial.Functions(recent.Replace("--get-policies) return 0", "--get-policies) return 2", StringComparison.Ordinal), rules);
        Assert.Contains("--direct --add-rule ipv4 filter OUTPUT 1 -d 198.51.100.0/24 -j DROP\n", text, StringComparison.Ordinal);
        Assert.Contains("--direct --add-rule ipv6 filter OUTPUT 1 -p tcp --dport 443 -j ACCEPT\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ipv6 filter OUTPUT 1 -d 198", text, StringComparison.Ordinal);
    }

    private static LinuxFirewallRule Out(string port, string protocol) => new() { Port = port, Protocol = protocol, Direction = LinuxFirewallDirection.Outgoing };

    private static string Body(LinuxFirewallOptions firewall) => LinuxPlans.Steps(new LinuxSecurityModule(), l => l.Security.Firewall = firewall).Single().Body;
}
