using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Domain;

/// <summary>FreeIPA et LDAP : ce que le plan contient.</summary>
public sealed class LinuxDirectoryTests
{
    private const string Password = "Mot-de-passe-9";

    [Fact]
    public void FreeIpaJoinsWithAnAccountAtFirstBoot()
    {
        var (steps, issues) = Plan(FreeIpa);

        Assert.Empty(issues);
        Assert.Equal(["domain-packages Image", "domain Image", "domain-join FirstBoot"], Names(steps));
        Assert.EndsWith("ntl_ipa_packages", steps[0].Body, StringComparison.Ordinal);
        Assert.EndsWith("ntl_ipa_configure", steps[1].Body, StringComparison.Ordinal);
        Assert.EndsWith("ntl_domain_start join", steps[2].Body, StringComparison.Ordinal);
        Assert.Equal(Password, steps[2].Secrets["PASSWORD"]);
        Assert.Equal(
            ["directory=freeIpa", "domain=exemple.lan", "method=account", "account=jointeur", "host=pc01", "short=1", "homes=1", "offline=1", "dynamicDns=1", "sudo=1", "ssh=1", "force=1", "time=1", "retries=10", "delay=30"],
            steps[2].Arguments);
    }

    [Fact]
    public void EveryFreeIpaChoiceReachesTheStep()
    {
        var (steps, _) = Plan(d =>
        {
            FreeIpa(d);
            (d.Method, d.When, d.Server, d.Realm, d.AutomountLocation, d.CertificateAuthority) = (LinuxDomainMethod.OneTimePassword, LinuxDomainTime.Install, "ipa.exemple.lan", "exemple.org", "paris", "/ac/ipa.crt");
            (d.SudoRules, d.SshKeys, d.ForceJoin, d.DynamicDns, d.TimeFromDomain, d.OfflineLogin, d.CreateHomes, d.ShortNames) = (false, false, false, false, false, false, false, false);
            d.JoinArguments = "--ssh-trust-dns";
        });

        Assert.Equal(["domain-packages Image", "domain Image", "domain-join Install", "domain-check FirstBoot"], Names(steps));
        Assert.Equal(
            ["directory=freeIpa", "domain=exemple.lan", "method=oneTimePassword", "server=ipa.exemple.lan", "realm=EXEMPLE.ORG", "host=pc01", "automount=paris", "authority=annuaire", "retries=10", "delay=30", "join=--ssh-trust-dns"],
            steps[2].Arguments);
        Assert.Equal("/ac/ipa.crt", Assert.Single(steps[1].Inputs).HostPath);
        Assert.EndsWith("check", steps[3].Body, StringComparison.Ordinal);
    }

    [Fact]
    public void KeysPutInTheImageAreReplacedAtFirstBoot()
    {
        var (steps, _) = Plan(d => { FreeIpa(d); d.When = LinuxDomainTime.Build; });

        Assert.Equal(["domain-packages Image", "domain Image", "domain-join Image", "domain-check FirstBoot"], Names(steps));
        Assert.EndsWith("renew", steps[^1].Body, StringComparison.Ordinal);
        Assert.Empty(steps[^1].Secrets);
    }

    [Theory]
    [InlineData("host/pc01.exemple.lan", "exemple.lan", null)]
    [InlineData("host/pc02.exemple.lan", "exemple.lan", "NTL-LDOM-006")]
    [InlineData("host/pc01.exemple.lan", "autre.lan", "NTL-LDOM-005")]
    [InlineData("HTTP/pc01.exemple.lan", "exemple.lan", "NTL-LDOM-008")]
    public void AHostKeytabIsComparedWithThePreset(string principal, string realm, string? expected)
    {
        var (steps, issues) = Plan(
            d => { FreeIpa(d); (d.Method, d.KeytabFile) = (LinuxDomainMethod.Keytab, "/cles/poste.keytab"); }, files: ("/cles/poste.keytab", Keytab(principal, realm.ToUpperInvariant())));

        Assert.Equal(expected is null ? [] : [expected], issues.Select(i => i.Code));
        var join = Assert.Single(steps, s => s.Name == "domain-join");
        Assert.True(join.Secrets.ContainsKey("KEYTAB"));
        Assert.False(join.Secrets.ContainsKey("PASSWORD"));
    }

    [Fact]
    public void LdapNeedsNoJoin()
    {
        var (steps, issues) = Plan(Ldap);

        Assert.Empty(issues);
        Assert.Equal(["domain-packages Image", "domain Image"], Names(steps));
        Assert.Equal(Password, steps[1].Secrets["PASSWORD"]);
        Assert.Equal(
            ["directory=ldap", "name=exemple.lan", "domain=exemple.lan", "uri=ldap://ldap1.exemple.lan, ldaps://ldap2.exemple.lan", "base=dc=exemple,dc=lan", "schema=rfc2307", "signIn=ldap",
             "bind=cn=lecture,dc=exemple,dc=lan", "startTls=1", "trust=1", "short=1", "homes=1", "offline=1", "sudo=1", "ssh=1"],
            steps[1].Arguments);
        Assert.Equal(["exemple.lan (LDAP)", "Serveurs : ldap1.exemple.lan, ldaps://ldap2.exemple.lan", "Base : dc=exemple,dc=lan"], steps[1].Lines);
    }

    [Fact]
    public void EveryLdapChoiceReachesTheStep()
    {
        var (steps, _) = Plan(d =>
        {
            Ldap(d);
            d.Ldap.Servers.Clear();
            (d.Domain, d.Account, d.Password, d.Realm, d.CertificateAuthority) = ("exemple.lan", null, null, "exemple.org", "/ac/ldap.pem");
            (d.Ldap.SearchBase, d.Ldap.Schema, d.Ldap.SignIn, d.Ldap.KerberosServer, d.Ldap.AccessFilter) = ("ou=siège,dc=exemple,dc=lan", LinuxLdapSchema.ActiveDirectory, LinuxLdapSignIn.Kerberos, "kdc.exemple.lan", "(uid=a*)");
            (d.Ldap.StartTls, d.Ldap.VerifyCertificate, d.DirectoryIds, d.SudoRules, d.SshKeys) = (false, false, true, false, false);
            d.Allow.Add("@postes");
            d.Administrators.Add("alice");
            d.DnsServers.Add("10.0.0.1");
        });

        Assert.Equal(["domain-packages Image", "domain Image", "domain-check FirstBoot"], Names(steps));
        Assert.Empty(steps[1].Secrets);
        Assert.Equal(
            ["directory=ldap", "name=exemple.lan", "domain=exemple.lan", "uri=_srv_", "base=ou=siège,dc=exemple,dc=lan", "schema=ad", "signIn=krb5", "filter=(uid=a*)", "server=kdc.exemple.lan", "realm=EXEMPLE.ORG",
             "authority=annuaire", "short=1", "homes=1", "offline=1", "directoryIds=1", "allow=group:postes", "admin=user:alice", "dns=10.0.0.1", "search=exemple.lan"],
            steps[1].Arguments);
        Assert.EndsWith("ntl_ldap_start", steps[2].Body, StringComparison.Ordinal);
    }

    [Fact]
    public void ALocalDomainGivenByTheBaseAsksTheServersOfTheNetwork()
    {
        var (steps, _) = Plan(d => { Ldap(d); d.Ldap.SearchBase = "ou=gens,dc=exemple,dc=local"; });

        Assert.Contains("local=1", steps[1].Arguments);
        Assert.Contains("domain=exemple.local", steps[1].Arguments);
        Assert.Equal("domain-check FirstBoot", Names(steps)[^1]);
    }

    /// <summary>Une base sans « dc= » n'a pas de domaine : les serveurs donnés suffisent.</summary>
    [Fact]
    public void ABaseWithoutADomainNeedsOnlyItsServers()
    {
        var (steps, _) = Plan(d => { Ldap(d); d.Ldap.SearchBase = "o=exemple"; });

        Assert.Equal(["domain-packages Image", "domain Image"], Names(steps));
        Assert.Contains("name=ldap", steps[1].Arguments);
        Assert.DoesNotContain(steps[1].Arguments, a => a.StartsWith("domain=", StringComparison.Ordinal));
    }

    /// <summary>Un script exporté lit le fichier de clés sur l'ordinateur au lieu de le contenir.</summary>
    /// <summary>FreeIPA inscrit aussi au moment choisi le poste qui a ses clés ; celles d'Active Directory n'ont pas de moment.</summary>
    [Theory]
    [InlineData(LinuxDirectory.FreeIpa, true)]
    [InlineData(LinuxDirectory.ActiveDirectory, false)]
    public void KeysHaveAMomentOnlyWithFreeIpa(LinuxDirectory directory, bool expected)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        var domain = preset.Linux.Domain;
        (domain.Enabled, domain.Directory, domain.Domain, domain.Method, domain.KeytabFile, domain.When) =
            (true, directory, "exemple.lan", LinuxDomainMethod.Keytab, "/cles/poste1.keytab", LinuxDomainTime.Build);
        preset.Linux.Identity.HostName = "poste1";

        var issues = PresetValidator.Validate(preset, new PresetValidationContext { LinuxImage = LinuxSamples.DebianInstaller() });

        Assert.Equal(expected, issues.Any(i => i.Code == "NTL-LDOM-113"));
    }

    [Fact]
    public void AHostKeytabIsDeclaredToTheExporter()
    {
        var secrets = new DeferredSecretResolver();
        var (steps, _) = Plan(d => { FreeIpa(d); (d.Method, d.KeytabFile) = (LinuxDomainMethod.Keytab, "/cles/poste.keytab"); }, secrets: secrets, files: ("/cles/poste.keytab", Keytab("host/pc01.exemple.lan", "EXEMPLE.LAN")));

        Assert.True(secrets.TryGetFile(Assert.Single(steps, s => s.Name == "domain-join").Secrets["KEYTAB"], out var path));
        Assert.Equal("/cles/poste.keytab", path);
    }

    [Theory]
    [InlineData("Mot de passe", false)]
    [InlineData(" Mot de passe", true)]
    [InlineData("Mot de passe ", true)]
    public void AReadingPasswordThatSssdWouldCutIsReported(string password, bool expected)
    {
        var (_, issues) = Plan(d => { Ldap(d); d.Password = SecretValue.FromPlain(password); });

        Assert.Equal(expected ? ["NTL-LDOM-009"] : [], issues.Select(i => i.Code));
    }

    [Fact]
    public void NothingIsDoneWithoutABase() => Assert.Empty(Plan(d => { Ldap(d); d.Ldap.SearchBase = null; }).Steps);

    [Theory]
    [InlineData(LinuxDirectory.FreeIpa)]
    [InlineData(LinuxDirectory.Ldap)]
    public void ThePasswordAppearsOnlyAmongTheSecrets(LinuxDirectory directory)
    {
        foreach (var time in Enum.GetValues<LinuxDomainTime>())
        {
            var (steps, _) = Plan(d =>
            {
                if (directory == LinuxDirectory.Ldap)
                {
                    Ldap(d);
                }
                else
                {
                    FreeIpa(d);
                }

                d.When = time;
            });

            Assert.All(steps, s => Assert.DoesNotContain(Password, string.Join('\n', [s.Name, s.Title, s.Body, .. s.Arguments, .. s.Lines]), StringComparison.Ordinal));
            Assert.Single(steps, s => s.Secrets.Count > 0);
        }
    }

    [Theory]
    [InlineData("ldap1", "ldap://ldap1")]
    [InlineData(" LDAPS://ldap1.exemple.lan/ ", "ldaps://ldap1.exemple.lan")]
    [InlineData("ldap1:636", "ldaps://ldap1")]
    [InlineData("ldap://ldap1:3389", "ldap://ldap1:3389")]
    [InlineData("10.0.0.2:389", "ldap://10.0.0.2")]
    [InlineData("fd00::2", "ldap://[fd00::2]")]
    [InlineData("ldaps://[fd00::2]:1636", "ldaps://[fd00::2]:1636")]
    [InlineData("ldap://ldap 1", null)]
    [InlineData("ldap1:0", null)]
    [InlineData("ldap1:port", null)]
    [InlineData("http://ldap1", null)]
    [InlineData("ldap1/dc=exemple", null)]
    [InlineData("[fd00::2", null)]
    [InlineData("", null)]
    public void AServerIsReadInEveryForm(string text, string? expected) => Assert.Equal(expected, LinuxLdapServer.Parse(text)?.ToString());

    [Theory]
    [InlineData("exemple.lan", null, "exemple.lan", "dc=exemple,dc=lan")]
    [InlineData("", "ou=gens,dc=exemple,dc=lan", "exemple.lan", "ou=gens,dc=exemple,dc=lan")]
    [InlineData("autre.lan", "o=exemple", "autre.lan", "o=exemple")]
    [InlineData("", "o=exemple", null, "o=exemple")]
    [InlineData("", null, null, "")]
    public void TheDomainAndTheBaseCompleteEachOther(string domain, string? root, string? expectedDomain, string expectedBase)
    {
        var options = new LinuxDomainOptions { Domain = domain, Ldap = { SearchBase = root } };

        Assert.Equal(expectedDomain, LinuxLdapDirectory.Domain(options));
        Assert.Equal(expectedBase, LinuxLdapDirectory.SearchBase(options));
    }

    [Theory]
    [InlineData(true, "", false)]
    [InlineData(false, "", true)]
    [InlineData(false, "ldaps://a", false)]
    [InlineData(false, "ldaps://a b", true)]
    [InlineData(true, "a", false)]
    public void AClearLinkIsKnown(bool startTls, string servers, bool expected)
    {
        var options = new LinuxDomainOptions { Ldap = { StartTls = startTls } };
        options.Ldap.Servers.AddRange(servers.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        Assert.Equal(expected, LinuxLdapDirectory.IsClear(options));
    }

    private static void FreeIpa(LinuxDomainOptions options) =>
        (options.Directory, options.Domain, options.Account, options.Password) = (LinuxDirectory.FreeIpa, "Exemple.lan", "jointeur", SecretValue.FromPlain(Password));

    private static void Ldap(LinuxDomainOptions options)
    {
        (options.Directory, options.Account, options.Password) = (LinuxDirectory.Ldap, "cn=lecture,dc=exemple,dc=lan", SecretValue.FromPlain(Password));
        options.Ldap.SearchBase = "dc=exemple,dc=lan";
        options.Ldap.Servers.AddRange(["ldap1.exemple.lan", "ldaps://ldap2.exemple.lan"]);
    }

    private static List<string> Names(IReadOnlyList<LinuxStep> steps) => steps.Select(s => $"{s.Name} {s.Moment}").ToList();

    /// <summary>Fichier de clés MIT (0x0502) à une clé AES.</summary>
    private static byte[] Keytab(string principal, string realm)
    {
        var parts = principal.Split('/');
        var entry = new List<byte>();
        Number(entry, parts.Length);
        foreach (var text in parts.Prepend(realm))
        {
            Number(entry, text.Length);
            entry.AddRange(System.Text.Encoding.ASCII.GetBytes(text));
        }

        entry.AddRange([0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 18, 0, 32, .. new byte[32]]);
        return [5, 2, 0, 0, (byte)(entry.Count >> 8), (byte)entry.Count, .. entry];

        static void Number(List<byte> bytes, int value) => bytes.AddRange([(byte)(value >> 8), (byte)value]);
    }

    private static (IReadOnlyList<LinuxStep> Steps, List<ValidationIssue> Issues) Plan(Action<LinuxDomainOptions> change, LinuxImageInfo? image = null, ISecretResolver? secrets = null, params (string Path, byte[] Content)[] files)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        preset.Linux.Identity.HostName = "pc01";
        preset.Linux.Domain.Enabled = true;
        change(preset.Linux.Domain);
        var inputs = new InMemoryPlanInputs();
        foreach (var (path, content) in files)
        {
            inputs.AddBytes(path, content);
        }

        var request = new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = image ?? LinuxSamples.UbuntuServer() };
        var common = new PlanContext(preset, request, new WorkspaceLayout(request.WorkspaceRoot), secrets ?? new SecretResolver(), new DefaultToolLocator(), files.Length > 0 ? inputs : new NoPlanInputs());
        var context = new LinuxPlanContext(common, request.LinuxImage!);
        return (context.PlanFor(context.Targets[0], [new LinuxDomainModule()]), [.. common.Issues]);
    }
}
