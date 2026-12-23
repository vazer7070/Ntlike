using System.Text;
using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Domain;

public sealed class LinuxDomainModuleTests
{
    private const string Password = "Mot-de-passe-9";

    [Fact]
    public void NothingIsDoneWhenDisabled()
    {
        var (steps, _) = Plan(d => d.Enabled = false);

        Assert.Empty(steps);
    }

    [Fact]
    public void AnAccountJoinsAtFirstBoot()
    {
        var (steps, issues) = Plan(d => { d.OrganizationalUnit = "OU=Linux,OU=Postes,DC=exemple,DC=local"; d.Account = @"EXEMPLE\jonction"; });

        Assert.Empty(issues);
        Assert.Equal(["domain-packages Image", "domain Image", "domain-join FirstBoot"], Names(steps));
        var join = steps[^1];
        Assert.Equal(Password, join.Secrets["PASSWORD"]);
        Assert.True(join.NeedsNetwork);
        Assert.False(join.ContinueOnError);
        Assert.Contains("account=jonction", join.Arguments);
        Assert.Contains("unit=OU=Linux,OU=Postes,DC=exemple,DC=local", join.Arguments);
        Assert.Contains("path=Postes/Linux", join.Arguments);
        Assert.EndsWith("ntl_domain_start join", join.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePasswordAppearsOnlyAmongTheSecrets()
    {
        foreach (var time in Enum.GetValues<LinuxDomainTime>())
        {
            var (steps, _) = Plan(d => d.When = time);

            Assert.All(steps, s => Assert.DoesNotContain(
                Password, string.Join('\n', [s.Name, s.Title, s.Body, .. s.Arguments, .. s.Lines]), StringComparison.Ordinal));
            Assert.Single(steps, s => s.Secrets.Count > 0);
        }
    }

    [Fact]
    public void ABuildTimeJoinLeavesOnlyKeysInTheImage()
    {
        var (steps, _) = Plan(d => d.When = LinuxDomainTime.Build);

        Assert.Equal(["domain-packages Image", "domain Image", "domain-join Image", "domain-check FirstBoot"], Names(steps));
        Assert.Empty(steps[^1].Secrets);
        Assert.EndsWith("renew", steps[^1].Body, StringComparison.Ordinal);

        (steps, _) = Plan(d => (d.When, d.KeepPassword) = (LinuxDomainTime.Build, true));
        Assert.EndsWith("check", steps[^1].Body, StringComparison.Ordinal);
        Assert.Contains("keep=1", steps[^1].Arguments);
    }

    [Fact]
    public void TheInstallerJoinsWhenThereIsOne()
    {
        var (steps, _) = Plan(d => d.When = LinuxDomainTime.Install);
        Assert.Equal("domain-join Install", Names(steps)[^2]);
        Assert.EndsWith("check", steps[^1].Body, StringComparison.Ordinal);

        (steps, _) = Plan(d => d.When = LinuxDomainTime.Install, image: new LinuxImageInfo { Kind = LinuxImageKind.Casper, Family = LinuxFamily.Debian, Layers = [new LinuxLayer("minimal", 2048, 4096)] });
        Assert.Equal("domain-join FirstBoot", Names(steps)[^1]);
    }

    [Fact]
    public void TheOfflineJoinFileBecomesKeys()
    {
        var file = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(LinuxDomainSamples.OfflineJoin)).ToArray();
        var (steps, issues) = Plan(d => (d.Domain, d.Method, d.KeytabFile) = ("essai.ntlike.test", LinuxDomainMethod.Keytab, "/cles/poste.txt"), host: "blob3", files: ("/cles/poste.txt", file));

        Assert.Empty(issues);
        Assert.Equal(["domain-packages Image", "domain Image", "domain-keys Image", "domain-check FirstBoot"], Names(steps));
        Assert.Contains("BLOB3$", KerberosKeytab.Read(Convert.FromBase64String(steps[2].Secrets["KEYTAB"]))!.Select(k => k.Principal));
        Assert.False(steps[2].Secrets.ContainsKey("JOINFILE"));
        Assert.Contains("netbios=ESSAI", steps[1].Arguments);

        (steps, issues) = Plan(
            d => (d.Domain, d.Method, d.KeytabFile, d.Client) = ("essai.ntlike.test", LinuxDomainMethod.Keytab, "/cles/poste.txt", LinuxDomainClient.Winbind),
            host: "blob3", files: ("/cles/poste.txt", file));
        Assert.Empty(issues);
        Assert.Equal(Convert.ToBase64String(file), steps[2].Secrets["JOINFILE"]);
    }

    [Theory]
    [InlineData("poste2", "exemple.local", LinuxDomainClient.Sssd, "NTL-LDOM-006")]
    [InlineData("poste1", "autre.local", LinuxDomainClient.Sssd, "NTL-LDOM-005")]
    [InlineData("poste1", "exemple.local", LinuxDomainClient.Winbind, "NTL-LDOM-007")]
    [InlineData("poste1", "exemple.local", LinuxDomainClient.Sssd, null)]
    public void AKeytabIsComparedWithThePreset(string computer, string domain, LinuxDomainClient client, string? expected)
    {
        var (_, issues) = Plan(
            d => (d.Method, d.KeytabFile, d.Client) = (LinuxDomainMethod.Keytab, "/cles/poste.keytab", client),
            files: ("/cles/poste.keytab", KerberosKeytab.ForComputer(computer, domain, "secret")));

        Assert.Equal(expected is null ? [] : [expected], issues.Select(i => i.Code));
        Assert.All(issues, i => Assert.Equal(IssueSeverity.Warning, i.Severity));
    }

    [Fact]
    public void AMissingOrForeignKeyFileIsAnError()
    {
        Action<LinuxDomainOptions> change = d => (d.Method, d.KeytabFile) = (LinuxDomainMethod.Keytab, "/cles/poste.keytab");

        Assert.Equal("NTL-LDOM-003", Assert.Single(Plan(change, files: ("/cles/autre", [1])).Issues).Code);
        Assert.Equal("NTL-LDOM-004", Assert.Single(Plan(change, files: ("/cles/poste.keytab", "bonjour"u8.ToArray())).Issues).Code);
        Assert.Equal("NTL-LDOM-004", Assert.Single(Plan(change, files: ("/cles/poste.keytab", [5, 2])).Issues).Code);
        Assert.Equal("NTL-LDOM-002", Assert.Single(Plan(change).Issues).Code);
    }

    [Theory]
    [InlineData("exemple.local", "", "", "", "exemple.local", true)]
    [InlineData("Exemple.LOCAL.", "", "salle.local exemple.fr", "", "salle.local exemple.local", true)]
    [InlineData("exemple.local", "192.0.2.1", "", "", "", false)]
    [InlineData("exemple.local", "", "salle.local", "192.0.2.1", "", false)]
    [InlineData("exemple.fr", "", "", "", "", false)]
    public void ALocalDomainWithoutDnsServersAsksThoseOfTheNetwork(string domain, string domainServer, string search, string server, string expected, bool isLocal)
    {
        var plan = LinuxStepTrial.Plan(l =>
        {
            (l.Domain.Enabled, l.Domain.Domain, l.Domain.Account, l.Domain.Password) = (true, domain, "jonction", SecretValue.FromPlain(Password));
            l.Domain.DnsServers.AddRange(domainServer.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            l.Network.SearchDomains.AddRange(search.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            l.Network.DnsServers.AddRange(server.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        });
        var scripts = LinuxStepTrial.Scripts(plan);
        var step = scripts.SingleOrDefault(s => s.Name.EndsWith("network-local", StringComparison.Ordinal));

        Assert.Equal(expected, string.Join(' ', step?.Arguments ?? []));
        Assert.True(step?.UsesImageFiles ?? true);
        Assert.Equal(isLocal, Assert.Single(scripts, s => s.Name.EndsWith("-domain", StringComparison.Ordinal)).Arguments.Contains("local=1"));
    }

    /// <summary>Un mot de passe à usage unique ne sert qu'une fois : une jonction reprise garde les clés que le poste a déjà.</summary>
    [Theory]
    [InlineData("", "0 propres")]
    [InlineData("kinit: Preauthentication failed while getting initial credentials", "0 neuves")]
    [InlineData("kinit: Cannot contact any KDC for realm 'EXEMPLE.LAN' while getting initial credentials", "1 propres")]
    public void AJoinThatStartsAgainKeepsTheKeysOfTheComputer(string answer, string expected)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/etc/krb5.keytab", "propres");
        var output = LinuxStepTrial.Functions(
            $$"""
            klist() { echo '   2 PC01$@EXEMPLE.LAN'; }
            kinit() { [ -z "{{answer}}" ] || { echo "{{answer}}" >&2; return 1; }; }
            ktutil() { cat >/dev/null; printf neuves >{{trial.In("/etc/krb5.keytab")}}; }
            eval "$(declare -f ntl_domain_once ntl_domain_known ntl_domain_joined | sed 's|/etc/|{{trial.In("/etc/")}}|g')"
            """,
            """
            ntl_domain_renew() { :; }
            declare -A NTL_DOM=([computer]=PC01 [realm]=EXEMPLE.LAN [domain]=exemple.lan)
            code=0; PASSWORD=unique ntl_domain_once >/dev/null || code=$?
            printf '%s ' "$code"
            """);

        Assert.Equal(expected, output.Trim() + " " + trial.Read("/etc/krb5.keytab"));
    }

    /// <summary>Un compte qui a le seul droit de créer des ordinateurs joint aussi le poste avec net, sans le nom du système.</summary>
    [Theory]
    [InlineData("Failed to join domain: failed to set machine os attributes: Insufficient access", "0 osName osVer | sans système |")]
    [InlineData("Failed to join domain: failed to lookup DC info", "1 osName osVer |")]
    [InlineData("", "0 osName osVer |")]
    public void AnAccountThatOnlyCreatesComputersJoinsWithNet(string answer, string expected)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/appels");
        var output = LinuxStepTrial.Functions(
            $$"""
            net() {
                if [[ $* != *osName=* ]]; then printf 'sans système | ' >>{{trial.In("/appels")}}; return; fi
                printf 'osName osVer | ' >>{{trial.In("/appels")}}
                [ -z "{{answer}}" ] || { echo "{{answer}}"; return 255; }
            }
            """,
            """
            NTL_DOM_JOIN=()
            declare -A NTL_DOM=([method]=account [client]=winbind [account]=delegue [fqdn]=pc01.exemple.lan [realm]=EXEMPLE.LAN [domain]=exemple.lan)
            if PASSWORD=x ntl_domain_enroll >/dev/null; then printf 0; else printf 1; fi
            """);

        Assert.Equal(expected, output.Trim() + " " + trial.Read("/appels").Trim());
    }

    [Fact]
    public void ListsAndFreeLinesReachTheStep()
    {
        var (steps, _) = Plan(d =>
        {
            d.Allow.AddRange(["dupont", "@Postes Linux"]);
            d.Administrators.Add(@"AUTRE\chef");
            d.ExtraLines.AddRange(["debug_level = 7", "", "[nss]"]);
            d.JoinArguments = "--use-ldaps --service-name='a b'";
            d.DnsServers.Add("192.168.1.10");
            d.RetryCount = 500;
        });

        Assert.Equal(
            ["retries=100", "delay=30", "allow=user:dupont", "allow=group:Postes Linux", "admin=user:chef@AUTRE", "line=debug_level = 7", "line=[nss]",
             "join=--use-ldaps", "join=--service-name=a b", "dns=192.168.1.10", "search=exemple.local"],
            steps[1].Arguments.SkipWhile(a => !a.StartsWith("retries=", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("OU=Linux,OU=Postes,DC=exemple,DC=local", "Postes/Linux")]
    [InlineData("OU=A/B,DC=exemple,DC=local", @"A\/B")]
    [InlineData("CN=Computers,DC=exemple,DC=local", null)]
    [InlineData(null, null)]
    public void SambaReadsTheUnitFromTheTop(string? unit, string? expected) => Assert.Equal(expected, LinuxDomainModule.SambaPath(unit));

    [Theory]
    [InlineData("poste.exemple.local", 5)]
    [InlineData("PC-{SERIAL:8}", 11)]
    [InlineData("PC-{RAND:5}-x.exemple.local", 10)]
    [InlineData("PC-{SERIAL}", null)]
    [InlineData(null, 0)]
    public void TheLengthOfANamePatternIsKnownInAdvance(string? hostName, int? expected) => Assert.Equal(expected, LinuxDomainModule.ShortNameLength(hostName));

    private static List<string> Names(IReadOnlyList<LinuxStep> steps) => steps.Select(s => $"{s.Name} {s.Moment}").ToList();

    private static (IReadOnlyList<LinuxStep> Steps, List<ValidationIssue> Issues) Plan(
        Action<LinuxDomainOptions> change, string host = "poste1", LinuxImageInfo? image = null, params (string Path, byte[] Content)[] files)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        preset.Linux.Identity.HostName = host;
        var domain = preset.Linux.Domain;
        (domain.Enabled, domain.Domain, domain.Account, domain.Password) = (true, "exemple.local", "jonction", SecretValue.FromPlain(Password));
        change(domain);
        IPlanInputs inputs = new NoPlanInputs();
        if (files.Length > 0)
        {
            var memory = new InMemoryPlanInputs();
            foreach (var (path, content) in files)
            {
                memory.AddBytes(path, content);
            }

            inputs = memory;
        }

        var request = new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = image ?? LinuxSamples.UbuntuServer() };
        var common = new PlanContext(preset, request, new WorkspaceLayout(request.WorkspaceRoot), new SecretResolver(), new DefaultToolLocator(), inputs);
        var context = new LinuxPlanContext(common, request.LinuxImage!);
        return (context.PlanFor(context.Targets[0], [new LinuxDomainModule()]), [.. common.Issues]);
    }
}
