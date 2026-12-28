using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Registration;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Registration;

public sealed class LinuxRegistrationTests
{
    private const string Secret = "C1-jeton d'essai";

    private static readonly LinuxImageInfo RedHat = LinuxSamples.AlmaLinux() with { Distribution = "rhel" };

    [Theory]
    [InlineData("ubuntu", null, LinuxPublisher.Ubuntu)]
    [InlineData("rhel", null, LinuxPublisher.RedHat)]
    [InlineData("almalinux", null, null)]
    [InlineData("almalinux", "satellite.exemple.fr", LinuxPublisher.RedHat)]
    [InlineData("sles", null, LinuxPublisher.Suse)]
    [InlineData("sled", null, LinuxPublisher.Suse)]
    [InlineData("opensuse-leap", null, null)]
    [InlineData("debian", "satellite.exemple.fr", null)]
    [InlineData(null, null, null)]
    public void ThePublisherComesFromTheDistribution(string? distribution, string? server, LinuxPublisher? expected)
    {
        var family = distribution is "rhel" or "almalinux" ? LinuxFamily.RedHat : LinuxFamily.Debian;

        Assert.Equal(expected, LinuxRegistration.Of(new LinuxImageInfo { Kind = LinuxImageKind.Disk, Family = family, Distribution = distribution }, new() { Server = server }));
    }

    [Fact]
    public void EachMachineRegistersAtFirstBootBeforeItsRepositories()
    {
        var (steps, issues) = Plan(LinuxSamples.UbuntuServer(), o => { o.Enable.Add("usg"); o.Disable.Add("esm-apps"); });

        Assert.Empty(issues);
        var step = Assert.Single(steps);
        Assert.Equal((LinuxMoment.FirstBoot, LinuxStage.Repositories, "Abonnement Ubuntu Pro"), (step.Moment, step.Stage, step.Title));
        Assert.True(step is { NeedsNetwork: true, ContinueOnError: true, Attempts: > 1, TimeoutMinutes: > 0 });
        Assert.Equal(["publisher", "ubuntu", "disable", "esm-apps", "enable", "usg"], step.Arguments);
        Assert.Equal(Secret, step.Secrets["KEY"]);
    }

    [Fact]
    public void TheKeyAppearsOnlyAmongTheSecrets()
    {
        foreach (var image in new[] { LinuxSamples.UbuntuServer(), RedHat })
        {
            foreach (var when in Enum.GetValues<LinuxRegistrationTime>())
            {
                var (steps, _) = Plan(image, o => (o.When, o.Password, o.Account) = (when, SecretValue.FromPlain(Secret), "moi"));

                Assert.NotEmpty(steps);
                Assert.All(steps, s => Assert.DoesNotContain(Secret, string.Join('\n', [s.Name, s.Title, s.Body, .. s.Arguments, .. s.Lines]), StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public void TheEndOfTheInstallationRegistersOnlyInstalledMachines()
    {
        var (steps, _) = Plan(LinuxSamples.UbuntuServer(), o => o.When = LinuxRegistrationTime.Install);
        Assert.Equal([LinuxMoment.Install], steps.Select(s => s.Moment));
        Assert.True(steps[0].NeedsInstaller);

        // Un disque fait par la construction servira à plusieurs postes.
        (steps, _) = Plan(LinuxSamples.UbuntuServer(), o => o.When = LinuxRegistrationTime.Install, p => p.Linux.Output.Disk.Enabled = true);
        Assert.Equal([LinuxMoment.Install, LinuxMoment.FirstBoot], steps.Select(s => s.Moment));

        // Sans système à modifier, tout se fait dans le système installé.
        (steps, _) = Plan(RedHat, o => o.When = LinuxRegistrationTime.Install);
        Assert.Equal([LinuxMoment.Image], steps.Select(s => s.Moment));

        (steps, _) = Plan(new LinuxImageInfo { Kind = LinuxImageKind.Disk, Family = LinuxFamily.Debian, Distribution = "ubuntu" }, o => o.When = LinuxRegistrationTime.Install);
        Assert.Equal([LinuxMoment.FirstBoot], steps.Select(s => s.Moment));
    }

    [Fact]
    public void ASatelliteGetsItsAuthorityAndTheProxy()
    {
        var (steps, _) = Plan(
            LinuxSamples.AlmaLinux(), o => (o.Organization, o.Server, o.ServerCertificate) = ("Exemple", "satellite.exemple.fr", "/cles/ca.pem"),
            p => { p.Linux.Network.Proxy.Url = "moi:secret@proxy:3128"; p.Linux.Network.Proxy.Exceptions.Add(".exemple.fr"); });

        var step = Assert.Single(steps);
        Assert.Equal(
            ["publisher", "redhat", "server", "satellite.exemple.fr", "organization", "Exemple", "certificate", "registration-authority", "direct", "localhost,127.0.0.1,::1,.exemple.fr"],
            step.Arguments);
        Assert.Equal("/cles/ca.pem", Assert.Single(step.Inputs).HostPath);
        Assert.Equal("http://moi:secret@proxy:3128", step.Secrets["PROXY"]);
    }

    [Fact]
    public void NothingIsPlannedWithoutPublisherOrRequest()
    {
        Assert.Empty(Plan(LinuxSamples.DebianInstaller(), _ => { }).Steps);
        Assert.Empty(Plan(LinuxSamples.UbuntuServer(), o => o.Key = null).Steps);
    }

    [Fact]
    public void ARemovedClientIsNotInstalledAgain()
    {
        var (steps, _) = Plan(LinuxSamples.UbuntuServer(), _ => { }, p => p.Linux.Packages.Remove.Add("ubuntu-pro-client"));

        Assert.Equal(["publisher", "ubuntu", "client", "removed"], Assert.Single(steps).Arguments);
    }

    [Fact]
    public void ATokenOnSeveralLinesIsRefused()
    {
        var (_, issues) = Plan(LinuxSamples.UbuntuServer(), o => o.Key = SecretValue.FromPlain("a\nb"));
        Assert.Equal("NTL-LSUB-001", Assert.Single(issues).Code);

        // Une fin de ligne copiée avec le jeton n'en fait pas partie.
        var (steps, none) = Plan(LinuxSamples.UbuntuServer(), o => o.Key = SecretValue.FromPlain(" jeton\r\n"));
        Assert.Empty(none);
        Assert.Equal("jeton", steps[0].Secrets["KEY"]);
    }

    [Fact]
    public void TheTokenReachesUbuntuProByItsInput()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        const string Pro = """
            pro() {
                printf 'pro %s\n' "$*"
                case $1 in
                    attach) sed 's/^/entrée : /'; [ -z "${REFUS:-}" ] || { echo 'Invalid token.' >&2; return 1; } ;;
                    status) echo '{"attached": false}' ;;
                    enable) [ "$2" != cis ] || { echo 'cis is already enabled'; return 1; } ;;
                esac
            }
            KEY="C1'x"
            """;

        var text = LinuxStepTrial.Functions(Pro, "ntl_registration publisher ubuntu disable esm-apps enable cis enable usg");
        Assert.Contains("pro attach --attach-config -\nentrée : token: 'C1''x'\n", text, StringComparison.Ordinal);
        Assert.Contains("pro disable esm-apps --assume-yes\npro enable cis --assume-yes\ncis is already enabled\npro enable usg --assume-yes\n", text, StringComparison.Ordinal);

        text = LinuxStepTrial.Functions(Pro, "REFUS=1; if (ntl_registration publisher ubuntu enable usg); then echo non; else echo \"code $?\"; fi");
        Assert.EndsWith("Abonnement non enregistré : Invalid token.\ncode 1\n", text, StringComparison.Ordinal);

        text = LinuxStepTrial.Functions(Pro, "unset -f pro; ntl_has() { return 1; }; ntl_registration publisher ubuntu client removed");
        Assert.Equal("##ntlike warning Abonnement non enregistré : pro est retiré.\n", text);
    }

    [Fact]
    public void ASiteServerIsWrittenAsUbuntuProReadsIt()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial().WithFile("/etc/ubuntu-advantage/uaclient.conf", "contract_url: https://contracts.canonical.com\nlog_level: debug\n");
        trial.InRoot(string.Empty, "NTL_REG[server]=contrats.exemple.fr/\nntl_registration_ubuntu_server".Insert(0, "declare -A NTL_REG=()\n"));

        Assert.Equal("contract_url: 'https://contrats.exemple.fr'\nlog_level: debug\n", trial.Read("/etc/ubuntu-advantage/uaclient.conf"));
    }

    [Fact]
    public void TheServerOfASatelliteIsReadInItsAddress()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        const string Tools = "faux() { printf '%s\\n' \"$@\"; }\ndeclare -A NTL_REG=()\n";
        Assert.Equal(
            "config\n--server.hostname=sat.exemple.fr\n--server.port=8443\n--server.prefix=/rhsm\n--rhsm.baseurl=https://sat.exemple.fr/pulp/content\n",
            LinuxStepTrial.Functions(Tools, "NTL_REG[server]=https://sat.exemple.fr:8443/rhsm/; ntl_registration_redhat_server faux"));
        Assert.Equal(
            "config\n--server.hostname=subscription.rhsm.redhat.com\n--server.port=443\n--server.prefix=/subscription\n",
            LinuxStepTrial.Functions(Tools, "NTL_REG[server]=subscription.rhsm.redhat.com/subscription; ntl_registration_redhat_server faux"));
    }

    [Fact]
    public void ArgumentsGivenByTheInputStayOffTheCommandLine()
    {
        if (!LinuxStepTrial.IsAvailable || LinuxStepTrial.Bash("command -v python3").Code != 0)
        {
            return;
        }

        var text = LinuxStepTrial.Functions(string.Empty, """
            program=$(mktemp)
            printf '%s\n' '#!/usr/bin/env python3' 'import sys' 'print(sys.argv[1:], "motdepasse" in open("/proc/self/cmdline").read(), __name__)' >"$program"
            ntl_registration_hidden "$program" register '--password=motdepasse à "moi"' ''
            printf '\177ELF' >"$program"
            ntl_registration_hidden "$program" register motdepasse || echo "code $?"
            rm "$program"
            """);

        Assert.StartsWith("['register', '--password=motdepasse à \"moi\"', ''] False __main__\n", text, StringComparison.Ordinal);
        Assert.EndsWith("code 1\n", text, StringComparison.Ordinal);
        Assert.Single(text.Split("motdepasse")[1..]);
    }

    [Fact]
    public void AModuleOfSuseIsCompletedFromTheSystem()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        Assert.Equal(
            "PackageHub/15.7/essai\nsle-module-x/15.6/essai\ny/1/arm\n",
            LinuxStepTrial.Functions("uname() { echo essai; }\nNTL_VERSION=15.7", "for m in PackageHub sle-module-x/15.6 y/1/arm; do ntl_registration_module \"$m\"; done"));
    }

    /// <summary>Les premières versions du programme actuel ne lisent pas « --regcode - » : le code n'y va qu'une fois les processus cachés.</summary>
    [Fact]
    public void AnOlderSuseConnectReceivesItsCodeOutOfSight()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        const string Tools = """
            declare -A NTL_REG=()
            calls=$(mktemp)
            head() { printf '\177E'; }
            mount() { echo "mount $*" >>"$calls"; }
            ntl_registration_try() { code=0; KEY=$1 ntl_registration_suse_connect connect --email a@b || code=$?; echo "code $code"; cat "$calls"; rm "$calls"; }
            connect() { echo "connect $*" >>"$calls"; case $* in *' BON') echo Fait ;; *) echo 'Unknown Registration Code.'; return 67 ;; esac; }

            """;
        Assert.Equal(
            "Fait\ncode 0\nconnect --email a@b --regcode -\nmount -o remount,hidepid=2 /proc\nconnect --email a@b --regcode BON\nmount -o remount,hidepid=0 /proc\n",
            LinuxStepTrial.Functions(Tools, "ntl_registration_try BON"));
        Assert.StartsWith("Unknown Registration Code.\ncode 67\n", LinuxStepTrial.Functions(Tools, "ntl_registration_try FAUX"), StringComparison.Ordinal);

        // Des processus déjà montrés, faute de pouvoir les cacher : le code n'y va pas.
        Assert.EndsWith("code 67\nconnect --email a@b --regcode -\n", LinuxStepTrial.Functions(Tools, "mount() { return 1; }; ntl_registration_try BON"), StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyAnActiveModuleOfSuseIsDisabled()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        const string Tools = """
            declare -A NTL_REG=()
            uname() { echo essai; }
            NTL_VERSION=15.7
            ntl_registration_suse_connect() { :; }
            connect() {
                case $1 in --status) echo '[{"identifier":"SLES","status":"Registered"},{"identifier":"actif","status":"Registered"},{"identifier":"autre","status":"Not Registered"}]' ;; *) echo "connect $*" ;; esac
            }

            """;
        Assert.Equal(
            "autre : pas activé.\nabsent/15.7 : pas activé.\nconnect --de-register --product actif/15.7/essai\nconnect --product autre/15.7/essai\n",
            LinuxStepTrial.Functions(Tools, "NTL_REG_DISABLE=(autre absent/15.7 actif) NTL_REG_ENABLE=(autre) KEY=x; ntl_registration_suse connect"));
    }

    /// <summary>Le proxy sert encore après l'enregistrement ; celui qui a un mot de passe n'est pas gardé dans un fichier lisible.</summary>
    [Theory]
    [InlineData("http://px.exemple.fr:8080/", "config --server.proxy_hostname=px.exemple.fr --server.proxy_port=8080\nconfig --server.proxy_scheme=http --server.no_proxy=.exemple.fr\n")]
    [InlineData("px.exemple.fr", "config --server.proxy_hostname=px.exemple.fr --server.proxy_port=3128\nconfig --server.proxy_scheme=http --server.no_proxy=.exemple.fr\n")]
    [InlineData("http://moi:secret@px.exemple.fr:8080", "")]
    [InlineData("", "")]
    public void RedHatKeepsTheProxyWithoutPassword(string proxy, string expected)
    {
        if (LinuxStepTrial.IsAvailable)
        {
            Assert.Equal(expected, LinuxStepTrial.Functions(
                "declare -A NTL_REG=()\nconnect() { echo \"$*\" >&3; }\nno_proxy=.exemple.fr\n", $"NTL_REG[proxy]='{proxy}'; ntl_registration_redhat_proxy connect 3>&1"));
        }
    }

    private static (IReadOnlyList<LinuxStep> Steps, List<ValidationIssue> Issues) Plan(LinuxImageInfo image, Action<LinuxRegistrationOptions> change, Action<Preset>? more = null)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        preset.Linux.Registration.Key = SecretValue.FromPlain(Secret);
        change(preset.Linux.Registration);
        more?.Invoke(preset);
        var request = new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = image };
        var common = new PlanContext(preset, request, new WorkspaceLayout(request.WorkspaceRoot), new SecretResolver(), new DefaultToolLocator(), new NoPlanInputs());
        var context = new LinuxPlanContext(common, image);
        return (context.PlanFor(context.Targets[0], [new LinuxRegistrationModule()]), [.. common.Issues]);
    }
}
