using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Security;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles du pare-feu, de SSH et des certificats.</summary>
internal sealed class LinuxSecurityRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LSEC-101 port"] = LinuxRuleCase.Of("NTL-LSEC-101", Error, "security.firewall.rules[0].port", l => Rule(l, "70000")),
        ["LSEC-102 protocole"] = LinuxRuleCase.Of("NTL-LSEC-102", Error, "security.firewall.rules[0].protocol", l => Rule(l, "22").Protocol = "icmp"),
        ["LSEC-103 origine"] = LinuxRuleCase.Of("NTL-LSEC-103", Error, "security.firewall.rules[0].source", l => Rule(l, "22").Source = "bureau"),
        ["LSEC-104 arrêté"] = LinuxRuleCase.Of("NTL-LSEC-104", Info, "security.firewall.rules", l => { Rule(l, "22"); l.Security.Firewall.Enabled = false; }),
        ["LSEC-105 SSH"] = LinuxRuleCase.Of("NTL-LSEC-105", Warning, "security.firewall.rules", l => { Rule(l, "ssh"); l.Security.Firewall.Enabled = true; l.Security.Ssh.Enabled = true; l.Security.Ssh.Port = 2222; }),
        ["LSEC-110 port SSH"] = LinuxRuleCase.Of("NTL-LSEC-110", Error, "security.ssh.port", l => l.Security.Ssh.Port = 0),
        ["LSEC-111 compte"] = LinuxRuleCase.Of("NTL-LSEC-111", Error, "security.ssh.allow[0]", l => l.Security.Ssh.Allow.Add("@utilisa teurs")),
        ["LSEC-112 sans clé"] = LinuxRuleCase.Of("NTL-LSEC-112", Warning, "security.ssh.passwordAuthentication", l => l.Security.Ssh.PasswordAuthentication = false),
        ["LSEC-120 clé privée"] = LinuxRuleCase.Of("NTL-LSEC-120", Error, "security.authorities[0]", l => l.Security.Authorities.Add("racine.pfx")),
    };

    private static LinuxFirewallRule Rule(LinuxOptions options, string port)
    {
        var rule = new LinuxFirewallRule { Port = port };
        options.Security.Firewall.Rules.Add(rule);
        return rule;
    }
}
