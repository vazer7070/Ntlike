using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Identity;

public sealed class LinuxIdentityModuleTests
{
    private static readonly LinuxIdentityModule Module = new();

    [Fact]
    public void Empty_options_plan_nothing() => Assert.Empty(LinuxPlans.Steps(Module, _ => { }));

    [Fact]
    public void No_clear_password_is_in_the_steps()
    {
        var steps = LinuxPlans.Steps(Module, l =>
        {
            l.Identity.RootPassword = SecretValue.FromPlain("secret-de-root");
            l.Identity.Accounts.Add(new() { Name = "admin", Password = SecretValue.FromPlain("secret-admin"), Administrator = true });
        });

        var step = Assert.Single(steps, s => s.Name == "accounts");
        Assert.All(step.Secrets.Values, v => Assert.StartsWith("$6$", v, StringComparison.Ordinal));
        Assert.Equal(["PASSWORD_0", "ROOT"], step.Secrets.Keys.Order(StringComparer.Ordinal));
        Assert.All(steps, s =>
        {
            Assert.DoesNotContain("$6$", s.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("secret", s.Body + string.Join(' ', s.Lines), StringComparison.Ordinal);
        });
        Assert.Contains("ntl_identity_admin 'admin'", step.Body, StringComparison.Ordinal);
    }

    /// <summary>L'installeur réécrit nom, langue, clavier et heure ; sans les réponses de NTLike, cloud-init recommence au premier démarrage.</summary>
    [Theory]
    [InlineData(false, null, new[] { LinuxMoment.Image, LinuxMoment.Install, LinuxMoment.FirstBoot })]
    [InlineData(true, null, new[] { LinuxMoment.Image, LinuxMoment.Install })]
    [InlineData(true, @"C:\reponses.yaml", new[] { LinuxMoment.Image, LinuxMoment.Install, LinuxMoment.FirstBoot })]
    public void Region_is_done_again_after_the_installer(bool answers, string? file, LinuxMoment[] expected)
    {
        var steps = LinuxPlans.Steps(Module, l =>
        {
            l.Identity.TimeZone = "Europe/Paris";
            l.Install.Enabled = answers;
            l.Install.AnswerFile = file;
        });

        Assert.Equal(expected, steps.Select(s => s.Moment));
        Assert.All(steps, s => Assert.Equal(s.Moment == LinuxMoment.FirstBoot, s.Body.StartsWith("ntl_identity_after_cloud_init", StringComparison.Ordinal)));
    }

    [Fact]
    public void Installers_without_a_root_do_it_once()
    {
        var step = Assert.Single(LinuxPlans.Steps(Module, l => l.Identity.HostName = "poste1", LinuxSamples.DebianInstaller()));

        Assert.Equal((LinuxMoment.Image, "ntl_identity_host 'poste1'"), (step.Moment, step.Body));
    }

    [Fact]
    public void Names_with_tokens_wait_for_the_first_boot()
    {
        var step = Assert.Single(LinuxPlans.Steps(Module, l => l.Identity.HostName = "PC-{SERIAL:8}"));

        Assert.Equal((LinuxMoment.FirstBoot, LinuxStage.Start, "ntl_identity_host_token 'PC-{SERIAL:8}'"), (step.Moment, step.Stage, step.Body));
    }

    /// <summary>Le premier compte ordinaire est créé par l'installeur : il ne doit pas exister dans l'image.</summary>
    [Fact]
    public void Account_of_the_installer_is_completed_at_the_end_of_the_installation()
    {
        var steps = LinuxPlans.Steps(Module, l =>
        {
            l.Install.Enabled = true;
            l.Identity.Accounts.AddRange([new() { Name = "sauvegarde", System = true }, new() { Name = "paul", Groups = { "docker" } }, new() { Name = "eleve" }]);
            l.Identity.Groups.Add(new() { Name = "salle", Members = { "paul", "eleve" } });
        });

        var image = Assert.Single(steps, s => s is { Name: "accounts", Moment: LinuxMoment.Image });
        Assert.DoesNotContain("'paul'", image.Body, StringComparison.Ordinal);
        Assert.Contains("ntl_identity_members 'salle' 'eleve'", image.Body, StringComparison.Ordinal);
        var installed = Assert.Single(steps, s => s.Moment == LinuxMoment.Install);
        Assert.Contains("ntl_identity_member 'paul' 'docker'", installed.Body, StringComparison.Ordinal);
        Assert.Contains("ntl_identity_members 'salle' 'paul'", installed.Body, StringComparison.Ordinal);
    }

    /// <summary>L'image d'un compte l'emporte sur l'image commune ; le compte de l'installeur reçoit la sienne à la fin.</summary>
    [Fact]
    public void Accounts_get_their_picture_after_their_folder()
    {
        var steps = LinuxPlans.Steps(Module, l =>
        {
            l.Install.Enabled = true;
            l.Desktop.UserPicture = "/usr/share/pixmaps/logo.png";
            l.Identity.Accounts.AddRange([new() { Name = "paul" }, new() { Name = "eleve", Picture = "/usr/share/pixmaps/eleve.png" }, new() { Name = "sans" }]);
        }).Where(s => s.Name == "accounts-pictures").ToList();

        Assert.Equal([LinuxMoment.Image, LinuxMoment.Install], steps.Select(s => s.Moment).Order());
        var image = steps.Single(s => s.Moment == LinuxMoment.Image).Body;
        Assert.Contains("ntl_desktop_face '/usr/share/pixmaps/eleve.png'", image, StringComparison.Ordinal);
        Assert.DoesNotContain("'paul'", image, StringComparison.Ordinal);
        Assert.DoesNotContain("'sans'", image, StringComparison.Ordinal);
        Assert.Contains("ntl_desktop_face_user \"$NTL_FACE\" 'paul'", steps.Single(s => s.Moment == LinuxMoment.Install).Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("poste1", "poste1")]
    [InlineData("PC-{SERIAL:8}", "PC")]
    [InlineData("{MAC}", "linux")]
    public void Installer_gets_a_name_without_tokens(string? name, string? expected) => Assert.Equal(expected, LinuxAccounts.InstallerHostName(name));

    [Theory]
    [InlineData("poste-1")]
    [InlineData("poste1.exemple.fr")]
    [InlineData("PC-{SERIAL:8}")]
    [InlineData("{ASSET}")]
    public void Possible_names(string name) => Assert.Null(LinuxHostName.Problem(name));

    [Theory]
    [InlineData("-poste")]
    [InlineData("poste..fr")]
    [InlineData("été")]
    [InlineData("PC-{NUMERO}")]
    public void Impossible_names(string name) => Assert.NotNull(LinuxHostName.Problem(name));

    [Fact]
    public void Secrets_have_a_label()
    {
        var options = new Core.Linux.LinuxOptions();
        options.Identity.Accounts.Add(new() { Name = "admin" });

        Assert.Equal("Mot de passe de « admin »", Module.DescribeSecret(options, "linux.identity.accounts[0].password"));
        Assert.Equal("Mot de passe de « root »", Module.DescribeSecret(options, "linux.identity.rootPassword"));
        Assert.Null(Module.DescribeSecret(options, "linux.identity.accounts[4].password"));
        Assert.Null(Module.DescribeSecret(options, "linux.domain.password"));
    }

    /// <summary>La commande refait toutes les langues déclarées, ce qui prend plusieurs minutes sur une petite machine.</summary>
    [Theory]
    [InlineData("fr_FR.utf8", "")]
    [InlineData("en_US.utf8", "langues refaites\n")]
    public void Languages_already_there_are_not_made_again(string known, string expected)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial().WithFile("/etc/locale.gen", "en_US.UTF-8 UTF-8\n# fr_FR.UTF-8 UTF-8\n").WithFile("/etc/default/locale").WithFile("/langues", known + "\n");
        var tools = $"locale() {{ cat '{trial.In("/langues")}'; }}\nlocale-gen() {{ echo 'langues refaites'; echo fr_FR.utf8 >>'{trial.In("/langues")}'; }}\n";

        Assert.Equal(expected, trial.InRoot(tools, "ntl_identity_language fr_FR.UTF-8", hasTarget: true));
        Assert.Contains("\nfr_FR.UTF-8 UTF-8\n", trial.Read("/etc/locale.gen"), StringComparison.Ordinal);
        Assert.Equal("LANG=fr_FR.UTF-8\n", trial.Read("/etc/default/locale"));
    }

    [Fact]
    public void Installer_account_is_the_first_ordinary_one()
    {
        var options = new Core.Linux.LinuxOptions();
        options.Install.Enabled = true;
        options.Identity.Accounts.AddRange([new() { Name = "service", System = true }, new() { Name = "root" }, new() { Name = "paul" }]);

        Assert.Equal("paul", LinuxAccounts.OfInstaller(LinuxSamples.UbuntuServer(), options)?.Name);
        options.Install.Enabled = false;
        Assert.Null(LinuxAccounts.OfInstaller(LinuxSamples.UbuntuServer(), options));
        Assert.Equal(("wheel", "sudo"), (LinuxAccounts.AdministratorGroup(LinuxFamily.RedHat), LinuxAccounts.AdministratorGroup(LinuxFamily.Debian)));
    }
}
