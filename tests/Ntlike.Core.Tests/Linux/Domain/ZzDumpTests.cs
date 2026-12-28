using System.Text;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Domain;

public sealed class ZzDumpTests
{
    [Fact]
    public void Dump()
    {
        if (Environment.GetEnvironmentVariable("ANNUAIRE_DUMP") is not { Length: > 0 } file)
        {
            return;
        }

        var text = new StringBuilder();
        foreach (var method in Enum.GetValues<LinuxDomainMethod>())
        foreach (var when in Enum.GetValues<LinuxDomainTime>())
        foreach (var client in Enum.GetValues<LinuxDomainClient>())
        foreach (var full in new[] { false, true })
        {
            var plan = LinuxStepTrial.Plan(l =>
            {
                var d = l.Domain;
                (d.Enabled, d.Domain, d.Account, d.Password) = (true, "Exemple.lan", "EXEMPLE\\jonction", SecretValue.FromPlain("secret"));
                (d.Method, d.When, d.Client) = (method, when, client);
                l.Identity.HostName = "poste1";
                if (full)
                {
                    (d.NetbiosDomain, d.OrganizationalUnit, d.Server, d.HomeFolder, d.Shell) = ("EXEMPLE", "OU=Postes,DC=exemple,DC=lan", "dc1.exemple.lan", "/home/%d/%u", "/bin/zsh");
                    d.Allow.AddRange(["dupont", "@Postes Linux"]); d.Administrators.Add("@Support"); d.ExtraLines.Add("debug_level = 7"); d.DnsServers.Add("192.0.2.1");
                    (d.JoinArguments, d.KeepPassword, d.PasswordlessSudo, d.ShortNames, d.CreateHomes, d.OfflineLogin) = ("--use-ldaps", true, true, false, false, false);
                    (d.DirectoryIds, d.GroupPolicyAccess, d.DynamicDns, d.TimeFromDomain) = (true, true, false, false);
                }
            });
            text.AppendLine($"######## {method} {when} {client} {full}");
            foreach (var s in LinuxStepTrial.Scripts(plan))
            {
                text.AppendLine($"== {s.Name} {string.Join(" | ", s.Arguments)}").AppendLine(s.Body);
            }

            foreach (var i in plan.Issues) { text.AppendLine($"!! {i.Severity} {i.Code} {i.Message} {i.Path}"); }
        }

        File.WriteAllText(file, text.ToString());
    }

    [Fact]
    public void Lab()
    {
        if (Environment.GetEnvironmentVariable("ANNUAIRE_LAB") is not { Length: > 0 } root)
        {
            return;
        }

        Write("ipa-compte", l =>
        {
            Ipa(l.Domain);
            (l.Domain.Account, l.Domain.Password, l.Identity.HostName) = ("jointeur", SecretValue.FromPlain("Mdp-Essai-0123"), "pca");
            l.Domain.Allow.Add("@postes");
            l.Domain.Administrators.Add("@postes");
            (l.Domain.AutomountLocation, l.Domain.CertificateAuthority) = ("default", "/ca");
        });
        Write("ipa-otp", l =>
        {
            Ipa(l.Domain);
            (l.Domain.Method, l.Domain.Password, l.Identity.HostName, l.Domain.Realm) = (LinuxDomainMethod.OneTimePassword, SecretValue.FromPlain("Unique-Essai-0123"), "pcb", "exemple.lan");
        });
        Write("ldap", l =>
        {
            var d = l.Domain;
            (d.Enabled, d.Directory, d.Account, d.Password, d.CertificateAuthority) = (true, LinuxDirectory.Ldap, "cn=lecture,dc=exemple,dc=lan", SecretValue.FromPlain("Lecture # 0123"), "/ca");
            d.Ldap.SearchBase = "dc=exemple,dc=lan";
            d.Ldap.Servers.Add("ldap.exemple.lan");
            d.Administrators.Add("alice");
            d.DnsServers.Add("10.66.0.1");
            l.Identity.HostName = "pcl";
        });

        static void Ipa(LinuxDomainOptions d)
        {
            (d.Enabled, d.Directory, d.Domain) = (true, LinuxDirectory.FreeIpa, "exemple.lan");
            d.DnsServers.Add("10.66.0.1");
        }

        void Write(string name, Action<LinuxOptions> change)
        {
            var directory = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
            var plan = LinuxStepTrial.Plan(change);
            var n = 0;
            foreach (var s in LinuxStepTrial.Scripts(plan))
            {
                File.WriteAllText(Path.Combine(directory, $"{++n:00}-{s.Name}.sh"), s.Text());
                File.WriteAllLines(Path.Combine(directory, $"{n:00}-{s.Name}.secrets"), s.Secrets.Select(x => $"{x.Key}={Convert.ToBase64String(Encoding.UTF8.GetBytes(x.Value))}"));
            }

            File.WriteAllLines(Path.Combine(directory, "issues"), plan.Issues.Select(x => x.ToString()));
        }
    }
}
