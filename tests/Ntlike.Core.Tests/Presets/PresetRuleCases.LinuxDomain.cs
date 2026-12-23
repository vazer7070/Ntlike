using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles du domaine.</summary>
internal sealed class LinuxDomainRuleCases : IRuleCaseSource
{
    private static readonly LinuxImageInfo Disk = new() { Kind = LinuxImageKind.Casper, Family = LinuxFamily.Debian, Layers = [new LinuxLayer("minimal", 2048, 4096)] };

    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LDOM-101 sans domaine"] = LinuxRuleCase.Of("NTL-LDOM-101", Error, "domain.domain", l => Join(l).Domain = " "),
        ["LDOM-102 nom"] = LinuxRuleCase.Of("NTL-LDOM-102", Error, "domain.domain", l => Join(l).Domain = "exemple local"),
        ["LDOM-102 contrôleur"] = LinuxRuleCase.Of("NTL-LDOM-102", Error, "domain.server", l => Join(l).Server = "dc 1"),
        ["LDOM-103 un niveau"] = LinuxRuleCase.Of("NTL-LDOM-103", Warning, "domain.domain", l => Join(l).Domain = "exemple"),
        ["LDOM-104 nom court"] = LinuxRuleCase.Of("NTL-LDOM-104", Error, "domain.netbiosDomain", l => Join(l).NetbiosDomain = "NOM-COURT-BEAUCOUP-TROP-LONG"),
        ["LDOM-105 unité"] = LinuxRuleCase.Of("NTL-LDOM-105", Error, "domain.organizationalUnit", l => Join(l).OrganizationalUnit = "Postes"),
        ["LDOM-106 autre domaine"] = LinuxRuleCase.Of("NTL-LDOM-106", Warning, "domain.organizationalUnit", l => Join(l).OrganizationalUnit = "OU=Postes,DC=autre,DC=local"),
        ["LDOM-107 adresse"] = LinuxRuleCase.Of("NTL-LDOM-107", Warning, "domain.server", l => Join(l).Server = "192.168.1.10"),
        ["LDOM-108 DNS"] = LinuxRuleCase.Of("NTL-LDOM-108", Error, "domain.dnsServers[0]", l => Join(l).DnsServers.Add("dc1.exemple.local")),
        ["LDOM-109 compte"] = LinuxRuleCase.Of("NTL-LDOM-109", Error, "domain.account", l => Join(l).Account = null),
        ["LDOM-110 mot de passe"] = LinuxRuleCase.Of("NTL-LDOM-110", Error, "domain.password", l => Join(l).Password = null),
        ["LDOM-111 compte réinitialisé"] = LinuxRuleCase.Of("NTL-LDOM-111", Info, "domain.password", l => (Join(l).Method, l.Domain.Password) = (LinuxDomainMethod.OneTimePassword, null)),
        ["LDOM-112 clés"] = LinuxRuleCase.Of("NTL-LDOM-112", Error, "domain.keytabFile", l => Join(l).Method = LinuxDomainMethod.Keytab),
        ["LDOM-113 sans système"] = LinuxRuleCase.Of("NTL-LDOM-113", Warning, "domain.when", l => Join(l).When = LinuxDomainTime.Build, LinuxSamples.DebianInstaller()),
        ["LDOM-113 sans installeur"] = LinuxRuleCase.Of("NTL-LDOM-113", Warning, "domain.when", l => Join(l).When = LinuxDomainTime.Install, Disk),
        ["LDOM-114 groupe"] = LinuxRuleCase.Of("NTL-LDOM-114", Error, "domain.allow[0]", l => Join(l).Allow.Add("@")),
        ["LDOM-114 administrateur"] = LinuxRuleCase.Of("NTL-LDOM-114", Error, "domain.administrators[0]", l => Join(l).Administrators.Add("a:b")),
        ["LDOM-115 stratégies"] = LinuxRuleCase.Of("NTL-LDOM-115", Warning, "domain.groupPolicyAccess", l => { Join(l).GroupPolicyAccess = true; l.Domain.Allow.Add("dupont"); }),
        ["LDOM-115 winbind"] = LinuxRuleCase.Of("NTL-LDOM-115", Warning, "domain.groupPolicyAccess", l => (Join(l).GroupPolicyAccess, l.Domain.Client) = (true, LinuxDomainClient.Winbind)),
        ["LDOM-116 dossier"] = LinuxRuleCase.Of("NTL-LDOM-116", Error, "domain.homeFolder", l => Join(l).HomeFolder = "home/%u"),
        ["LDOM-117 ligne"] = LinuxRuleCase.Of("NTL-LDOM-117", Warning, "domain.extraLines[0]", l => Join(l).ExtraLines.Add("debug_level 7")),
        ["LDOM-118 arguments"] = LinuxRuleCase.Of("NTL-LDOM-118", Error, "domain.joinArguments", l => Join(l).JoinArguments = "--service-name='http"),
        ["LDOM-119 tentatives"] = LinuxRuleCase.Of("NTL-LDOM-119", Warning, "domain.retryCount", l => Join(l).RetryCount = 0),
        ["LDOM-119 délai"] = LinuxRuleCase.Of("NTL-LDOM-119", Warning, "domain.retryDelaySeconds", l => Join(l).RetryDelaySeconds = -1),
        ["LDOM-120 nom variable"] = LinuxRuleCase.Of("NTL-LDOM-120", Error, "identity.hostName", l => (Join(l).When, l.Identity.HostName) = (LinuxDomainTime.Build, "PC-{SERIAL}")),
        ["LDOM-121 sans nom"] = LinuxRuleCase.Of("NTL-LDOM-121", Warning, "identity.hostName", l => { Join(l); l.Identity.HostName = null; }, Disk),
        ["LDOM-122 nom au hasard"] = LinuxRuleCase.Of("NTL-LDOM-122", Warning, "identity.hostName", l => (Join(l).When, l.Identity.HostName) = (LinuxDomainTime.Install, "PC-{RAND:5}")),
        ["LDOM-123 nom long"] = LinuxRuleCase.Of("NTL-LDOM-123", Warning, "identity.hostName", l => { Join(l); l.Identity.HostName = "poste-de-comptabilite"; }),
        ["LDOM-124 winbind"] = LinuxRuleCase.Of("NTL-LDOM-124", Warning, "domain.client", l => (Join(l).Method, l.Domain.Client) = (LinuxDomainMethod.OneTimePassword, LinuxDomainClient.Winbind)),
    };

    private static LinuxDomainOptions Join(LinuxOptions options)
    {
        (options.Domain.Enabled, options.Domain.Domain) = (true, "exemple.local");
        (options.Domain.Account, options.Domain.Password) = ("jonction", SecretValue.FromPlain("motdepasse"));
        options.Identity.HostName = "poste1";
        return options.Domain;
    }
}
