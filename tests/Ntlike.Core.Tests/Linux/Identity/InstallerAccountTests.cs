using System.Text.Json.Nodes;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Linux.Install;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Tests.Linux.Install.LinuxAnswerTexts;

namespace Ntlike.Core.Tests.Linux.Identity;

/// <summary>Comptes que l'installeur refuse ou dont il change les droits, et comptes de l'image qui empêchent la session live de démarrer.</summary>
public sealed class InstallerAccountTests
{
    private static readonly LinuxIdentityModule Module = new();

    private static LinuxImageInfo Image(string name) => name switch
    {
        "serveur" => LinuxSamples.UbuntuServer(),
        "bureau" => LinuxSamples.UbuntuDesktop(),
        "debian" => LinuxSamples.DebianInstaller(),
        "ancien" => LinuxSamples.UbuntuLegacy(),
        "mint" => LinuxSamples.Mint(),
        "alma" => LinuxSamples.AlmaLinux(),
        "arch" => LinuxSamples.Arch(),
        "leap15" => LinuxSamples.Leap15(),
        _ => LinuxSamples.Leap16(),
    };

    private static Action<LinuxOptions> With(string name, Action<LinuxOptions>? also = null) => o =>
    {
        o.Install.Enabled = true;
        o.Identity.HostName = "poste";
        o.Identity.Accounts.Add(new() { Name = name, FullName = "Compte d'essai", Administrator = true, Password = Plain("secret") });
        also?.Invoke(o);
    };

    /// <summary>Une installation sans question s'arrêterait sur ce nom : NTLike crée le compte dans l'image, et l'installeur n'en crée aucun.</summary>
    [Theory]
    [InlineData("serveur", "admin")]
    [InlineData("serveur", "jean.dupont")]
    [InlineData("serveur", "lxd")]
    [InlineData("bureau", "admin")]
    [InlineData("debian", "admin")]
    [InlineData("ancien", "Technicien")]
    [InlineData("mint", "admin")]
    public void Refused_name_is_created_by_ntlike(string image, string name)
    {
        Assert.Null(LinuxAccounts.OfInstaller(Image(image), Options(With(name))));
        var steps = LinuxPlans.Steps(Module, With(name), Image(image));
        Assert.Contains($"ntl_identity_account '{name}'", Assert.Single(steps, s => s is { Name: "accounts", Moment: LinuxMoment.Image }).Body, StringComparison.Ordinal);
        Assert.DoesNotContain(steps, s => s.Moment == LinuxMoment.Install && s.Body.Contains("ntl_identity_account", StringComparison.Ordinal));
        Assert.DoesNotContain("$6$", Of(Image(image), With(name)), StringComparison.Ordinal);
    }

    /// <summary>« useradd » échoue quand le groupe du nouveau compte existe déjà dans l'image.</summary>
    [Fact]
    public void Group_of_the_preset_with_the_same_name_counts()
    {
        var change = With("paul", o => o.Identity.Groups.Add(new() { Name = "paul" }));
        Assert.Null(LinuxAccounts.OfInstaller(LinuxSamples.UbuntuServer(), Options(change)));
        Assert.Null(LinuxAccounts.OfInstaller(LinuxSamples.AlmaLinux(), Options(change)));
        Assert.Null(LinuxAccounts.OfInstaller(LinuxSamples.Arch(), Options(change)));
    }

    [Theory]
    [InlineData("alma")]
    [InlineData("arch")]
    [InlineData("leap15")]
    [InlineData("leap16")]
    public void Other_installers_take_every_name(string image)
    {
        Assert.Equal("admin", LinuxAccounts.OfInstaller(Image(image), Options(With("admin")))?.Name);
        Assert.Contains("admin", Of(Image(image), With("admin")), StringComparison.Ordinal);
    }

    /// <summary>« useradd » s'arrête sur un groupe qui existe déjà, et sur un nom fait de chiffres : l'étape emploie « -g » et « --badname ».</summary>
    [Theory]
    [InlineData("alma", "video")]
    [InlineData("alma", "wheel")]
    [InlineData("alma", "1234")]
    [InlineData("arch", "http")]
    [InlineData("arch", "video")]
    [InlineData("arch", "log")]
    [InlineData("leap15", "users")]
    [InlineData("leap16", "users")]
    public void Name_useradd_refuses_is_left_to_the_steps(string image, string name)
    {
        Assert.Null(LinuxAccounts.OfInstaller(Image(image), Options(With(name))));
        Assert.DoesNotContain(Content(Image(image), With(name)).Files, f => f.Content?.Contains("$6$", StringComparison.Ordinal) == true);
        var steps = LinuxPlans.Steps(Module, With(name), Image(image));
        Assert.Contains($"ntl_identity_account '{name}'", Assert.Single(steps, s => s.Name == "accounts").Body, StringComparison.Ordinal);
        Assert.DoesNotContain(Issues(image, With(name)), i => i.Code == "NTL-LINS-125");

        // Sans les étapes, le fichier crée le compte lui-même ; archinstall écrirait l'empreinte dans son journal.
        if (image != "arch")
        {
            Assert.Contains($"| grep -qxF '{name}'", Alone(Image(image), With(name)), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("alma", false)]
    [InlineData("serveur", false)]
    [InlineData("arch", true)]
    [InlineData("leap15", true)]
    [InlineData("leap16", true)]
    public void Digits_only_are_refused_where_nothing_creates_them(string image, bool isError) =>
        Assert.Equal(isError, Issues(image, With("1234")).Any(i => i is { Code: "NTL-LINS-125", Path: "linux.identity.accounts[0].name" }));

    [Fact]
    public void Account_script_of_a_file_given_alone_runs()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        var text = Alone(LinuxSamples.AlmaLinux(), With("video", o => o.Identity.Accounts[0].Uid = 1500));
        var script = text[(text.IndexOf("set -- -m", StringComparison.Ordinal))..];
        script = script[..script.IndexOf("\n%end", StringComparison.Ordinal)].Replace("/etc/group", "/dev/stdin <<<video:x:39:", StringComparison.Ordinal);
        var (code, output) = LinuxStepTrial.Bash("useradd() { echo \"useradd $*\"; case $1 in --badname) ;; *) return 1 ;; esac; }\nusermod() { echo \"usermod $*\"; }\ngroupadd() { echo \"groupadd $*\"; }\nchpasswd() { echo \"chpasswd $*\"; sed 's/6.*/6/'; }\n" + script);
        Assert.Equal((0, "useradd -m -s /bin/bash -c Compte d'essai -u 1500 -g video -- video\nuseradd --badname -m -s /bin/bash -c Compte d'essai -u 1500 -g video -- video\nchpasswd -e\nvideo:$6\ngroupadd -rf wheel\nusermod -aG wheel -- video\n"), (code, output));
    }

    /// <summary>Subiquity exige « user-data » sans compte ; donné seul, le fichier y met celui que l'installeur refuse.</summary>
    [Fact]
    public void Server_answers_leave_the_account_to_the_image()
    {
        var media = Yaml(LinuxSamples.UbuntuServer(), With("admin"));
        Assert.Null(media["identity"]);
        Assert.Equal("""{"users":[],"hostname":"poste"}""", media["user-data"]!.ToJsonString());

        foreach (var image in new[] { LinuxSamples.UbuntuServer(), LinuxSamples.UbuntuDesktop() })
        {
            var alone = Yaml(Alone(image, With("admin", o =>
            {
                o.Identity.Accounts[0].PasswordlessSudo = true;
                o.Identity.Accounts[0].SshKeys.Add("ssh-ed25519 AAAA essai");
                o.Identity.Accounts[0].Groups.Add("docker");
                o.Identity.Accounts[0].Uid = 1500;
            })));
            Assert.Null(alone["identity"]);
            var user = Assert.Single(alone["user-data"]!["users"]!.AsArray())!;
            Assert.StartsWith("$6$", (string?)user["passwd"], StringComparison.Ordinal);
            user["passwd"] = null;
            Assert.Equal(
                """{"name":"admin","gecos":"Compte d\u0027essai","shell":"/bin/bash","lock_passwd":"false","passwd":null,"uid":"1500","groups":["adm","cdrom","dip","plugdev","sudo","docker"],"sudo":"ALL=(ALL) NOPASSWD:ALL","ssh_authorized_keys":["ssh-ed25519 AAAA essai"]}""",
                user.ToJsonString());
        }

        Assert.Equal("paul", (string?)Yaml(Alone(LinuxSamples.UbuntuServer(), With("paul")))["identity"]!["username"]);
    }

    /// <summary>Sans compte ni root, l'installeur de Debian poserait la question : root reçoit une empreinte que rien n'ouvre.</summary>
    [Theory]
    [InlineData("debian")]
    [InlineData("ancien")]
    [InlineData("mint")]
    public void Debian_answers_leave_the_account_to_the_steps(string image)
    {
        var text = Of(Image(image), With("admin"));
        Assert.Contains("passwd/root-login boolean true\n", text, StringComparison.Ordinal);
        Assert.Contains("passwd/root-password-crypted password *\n", text, StringComparison.Ordinal);
        Assert.Contains("passwd/make-user boolean false\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("useradd", text, StringComparison.Ordinal);

        // Écran gardé : c'est l'utilisateur qui crée le compte.
        var asked = Of(Image(image), With("admin", o => o.Install.Questions.Add("passwd/username")));
        Assert.DoesNotContain("root-password-crypted", asked, StringComparison.Ordinal);
        Assert.DoesNotContain("passwd/make-user boolean false", asked, StringComparison.Ordinal);
    }

    /// <summary>La commande d'un fichier donné seul, avec le sh de cet ordinateur et de faux outils.</summary>
    [Theory]
    [InlineData("admin", "root:x:0:\nadmin:x:110:\n", "useradd -m -s /bin/bash -c Compte d'essai -g admin admin\n")]
    [InlineData("jean.dupont", "root:x:0:\njeanXdupont:x:110:\n", "useradd -m -s /bin/bash -c Compte d'essai jean.dupont\nuseradd --badname -m -s /bin/bash -c Compte d'essai jean.dupont\n")]
    public void File_given_alone_creates_the_account(string name, string groups, string expected)
    {
        var text = Alone(LinuxSamples.DebianInstaller(), With(name, o => o.Identity.Accounts[0].Groups.Add("docker")));
        var line = Assert.Single(text.Split('\n'), l => l.Contains("preseed/late_command", StringComparison.Ordinal));
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/etc/group", groups);
        var command = line[(line.IndexOf(" string ", StringComparison.Ordinal) + 8)..].Replace("/etc/group", trial.In("/etc/group"), StringComparison.Ordinal);
        const string Tools = """
            chroot() { shift; "$@"; }
            id() { return 1; }
            useradd() { echo "useradd $*"; case "$*" in --badname*) ;; *.*) return 1 ;; esac; }
            usermod() { echo "usermod $*"; }
            groupadd() { echo "groupadd $*"; }
            export -f id useradd usermod groupadd; ln -s /bin/bash "$PWD/sh"; PATH=$PWD:$PATH

            """;
        var (code, output) = LinuxStepTrial.Bash("cd '" + trial.Root + "'\n" + Tools + command.Replace("/bin/sh", "sh", StringComparison.Ordinal));
        Assert.True(code == 0, output);
        Assert.StartsWith(expected + "usermod -p $6$", output, StringComparison.Ordinal);
        Assert.EndsWith($"groupadd -rf docker\nusermod -aG docker {name}\n", output, StringComparison.Ordinal);
        Assert.Contains($"usermod -aG sudo {name}\n", output, StringComparison.Ordinal);
    }

    /// <summary>Quand root a un mot de passe, l'installeur de Debian n'installe pas sudo.</summary>
    [Theory]
    [InlineData("debian", true, true)]
    [InlineData("debian", false, false)]
    [InlineData("ancien", true, false)]
    public void Sudo_comes_with_an_administrator(string image, bool isAdministrator, bool isAdded) =>
        Assert.Equal(isAdded, Of(Image(image), With("paul", o =>
        {
            o.Identity.RootPassword = Plain("racine");
            o.Identity.Accounts[0].Administrator = isAdministrator;
        })).Contains("d-i pkgsel/include string sudo\n", StringComparison.Ordinal));

    /// <summary>L'installeur fait du premier compte un administrateur ; le preset décide.</summary>
    [Fact]
    public void Rights_of_the_installer_follow_the_preset()
    {
        string Body(Action<LinuxAccount> change) => Assert.Single(
            LinuxPlans.Steps(Module, With("paul", o => change(o.Identity.Accounts[0]))), s => s.Moment == LinuxMoment.Install && s.Body.Contains("'paul'", StringComparison.Ordinal)).Body;
        Assert.DoesNotContain("ntl_identity_plain", Body(_ => { }), StringComparison.Ordinal);
        Assert.EndsWith("ntl_identity_plain 'paul'", Body(a => a.Administrator = false).TrimEnd(), StringComparison.Ordinal);
        Assert.Contains("ntl_identity_plain 'paul' 'adm' 'salle'", Body(a => { a.Administrator = false; a.Groups.AddRange(["adm", "salle"]); }), StringComparison.Ordinal);
    }

    [Fact]
    public void Numbers_and_removed_sudo_are_told_to_the_steps()
    {
        var steps = LinuxPlans.Steps(Module, With("paul", o =>
        {
            o.Identity.Accounts.AddRange([new() { Name = "eleve" }, new() { Name = "prof", Uid = 1000 }]);
            o.Packages.Remove.Add("sudo");
        }));
        Assert.All(steps.Where(s => s.Body.Contains("ntl_identity_account", StringComparison.Ordinal)), s => Assert.StartsWith("NTL_IDENTITY_NUMBERS='1000'\nNTL_IDENTITY_SUDO=1\n", s.Body, StringComparison.Ordinal));
        Assert.Equal(2, steps.Count(s => s.Body.Contains("NTL_IDENTITY_NUMBERS", StringComparison.Ordinal)));

        // Sans numéro donné, ceux du système conviennent.
        Assert.DoesNotContain(LinuxPlans.Steps(Module, With("paul")), s => s.Body.Contains("NTL_IDENTITY_", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("eleve", "", "1000 1002", "-u 1001 -m -s /bin/bash")]
    [InlineData("eleve", "1002", "1000 1002", "-u 1002 -m -s /bin/bash")]
    [InlineData("eleve", "", "", "-m -s /bin/bash")]
    [InlineData("present", "", "1500", "")]
    [InlineData("present", "", "1003", "-u 1000 -- present")]
    public void Numbers_of_the_preset_stay_free(string name, string number, string numbers, string expected)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/etc/passwd", "root:x:0:0:root:/root:/bin/bash\npresent:x:1003:1004::/home/present:/bin/bash\n").WithFile("/etc/group", "root:x:0:\npresent:x:1004:\n").WithFile("/etc/login.defs").WithFile("/bin/bash");
        var text = trial.InRoot("useradd() { echo \"$*\"; }\nusermod() { echo \"$*\"; }\nntl_identity_skeleton() { :; }\n", $"NTL_IDENTITY_NUMBERS='{numbers}'\nntl_identity_account {name} '{number}' '' '' ''", hasTarget: true);
        Assert.StartsWith(expected, text.Trim(), StringComparison.Ordinal);
        Assert.Equal(expected.Length == 0, text.Trim().Length == 0);
    }

    [Fact]
    public void Rights_of_the_installer_are_taken_back()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/etc/group", "adm:x:4:syslog,paul\nsudo:x:27:paul\nplugdev:x:46:paul\nlpadmin:x:120:pauline\nlxd:x:130:paul,autre\n");
        Assert.Equal("-d paul sudo\n-d paul lxd\n", trial.InRoot("gpasswd() { echo \"$*\" >&2; }\n", "ntl_identity_plain paul adm", hasTarget: true));
    }

    /// <summary>
    /// casper et live-config ne créent pas leur utilisateur si <c>is_system_user</c> trouve un compte, et échouent si son numéro est pris : ni session
    /// live, ni installeur.
    /// </summary>
    [Theory]
    [InlineData("root:x:0:0::/root:/bin/sh\n", "999", "999")]
    [InlineData("root:x:0:0::/root:/bin/sh\nadmin:x:1000:1000::/home/admin:/bin/bash\n", "999", "999")]
    [InlineData("root:x:0:0::/root:/bin/sh\nadmin:x:1000:1000::/home/admin:/bin/bash\n", "1000", "")]
    [InlineData("service:x:999:999::/:/bin/false\n", "999", "")]
    public void Live_user_is_created_beside_the_accounts(string passwd, string number, string expected)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/etc/passwd", passwd).WithFile("/etc/group", "root:x:0:\n").WithFile("/usr/lib/user-setup/functions.sh", """
            # Returns a true value if there seems to be a system user account.
            is_system_user () {
            	if ! [ -e $ROOT/etc/passwd ]; then
            		return 1
            	fi

            	# Assume NIS, or any uid from 1000 to 59999,  means there is a user.
            	if grep -q '^+:' $ROOT/etc/passwd || grep -q '^[^:]*:[^:]*:[1-9][0-9][0-9][0-9]:' $ROOT/etc/passwd; then
            		return 0
            	fi

            	return 1
            }

            password_is_empty () { :; }

            """);
        var text = trial.InRoot(string.Empty, $$"""
            ntl_identity_live
            ntl_identity_live
            uid={{number}}
            db_get() { RET=$uid; }
            db_set() { uid=$2; }
            ROOT=$NTL_TARGET
            . "$NTL_TARGET/usr/lib/user-setup/functions.sh"
            if is_system_user; then echo présent; else echo absent; fi
            echo "$uid"
            """, hasTarget: true);
        Assert.Equal($"absent\n{expected}\n", text);
        Assert.Single(trial.Read("/usr/lib/user-setup/functions.sh").Split('\n'), l => l.Contains("NTLike", StringComparison.Ordinal));
    }

    /// <summary>Contrôle d'un fichier écrit à la main.</summary>
    [Theory]
    [InlineData(LinuxInstaller.Subiquity, "version: 1\nidentity:\n  username: admin\n  hostname: a\n  password: b\n", 3)]
    [InlineData(LinuxInstaller.Subiquity, "version: 1\nidentity:\n  username: jean.dupont\n  hostname: a\n  password: b\n", 3)]
    [InlineData(LinuxInstaller.Subiquity, "version: 1\nidentity:\n  username: _jean\n  hostname: a\n  password: b\n", null)]
    [InlineData(LinuxInstaller.DebianInstaller, "d-i passwd/username string admin\nd-i passwd/make-user boolean true\n", 1)]
    [InlineData(LinuxInstaller.DebianInstaller, "d-i passwd/make-user boolean false\nd-i passwd/username string admin\n", null)]
    [InlineData(LinuxInstaller.DebianInstaller, "d-i passwd/username string _jean\n", 1)]
    [InlineData(LinuxInstaller.Ubiquity, "d-i passwd/username string Jean\n", 1)]
    [InlineData(LinuxInstaller.Ubiquity, "d-i passwd/username string jean\n", null)]
    public void Refused_names_are_found_in_a_file(LinuxInstaller installer, string text, int? line)
    {
        var problems = LinuxAnswerWriter.For(installer)!.Validate(text, LinuxAnswerFiles.Sample(installer));
        Assert.Equal(line is null ? [] : new int?[] { line }, problems.Select(p => (int?)p.Line));
        Assert.All(problems, p => Assert.True(p is { IsError: true, Message.Length: <= 120 } && p.Message.Contains("installeur", StringComparison.Ordinal), p.Message));
    }

    /// <summary>Verrouillé par l'installeur ou par le preset, root n'administre rien : il faut quelqu'un.</summary>
    [Fact]
    public void Someone_must_administer()
    {
        static void Plain(LinuxOptions o) => o.Identity.Accounts[0].Administrator = false;
        Assert.Equal("linux.identity.accounts", Assert.Single(Issues("serveur", With("paul", Plain)), i => i.Code == "NTL-LSYS-119").Path);
        Assert.Equal("linux.identity.lockRoot", Assert.Single(Issues("serveur", With("paul", o => { Plain(o); o.Identity.LockRoot = true; })), i => i.Code == "NTL-LSYS-119").Path);
        foreach (var (image, name, change) in new (string, string, Action<LinuxOptions>)[]
        {
            ("serveur", "paul", _ => { }),
            ("serveur", "paul", o => { Plain(o); o.Identity.Accounts[0].Groups.Add("sudo"); }),
            ("serveur", "paul", o => { Plain(o); o.Identity.Groups.Add(new() { Name = "sudo", Members = { "paul" } }); }),
            ("serveur", "paul", o => { Plain(o); o.Identity.SudoRules.Add("paul ALL=(ALL) ALL"); }),
            ("serveur", "paul", o => { Plain(o); o.Identity.RootSshKeys.Add("ssh-ed25519 AAAA essai"); }),
            ("serveur", "paul", o => { Plain(o); o.Identity.RootPassword = LinuxAnswerTexts.Plain("racine"); }),
            ("serveur", "paul", o => { Plain(o); o.Install.Questions.Add("identity"); }),
            ("serveur", "paul", o => { Plain(o); o.Install.Enabled = false; }),
            ("serveur", "paul", o => { Plain(o); o.Identity.LockRoot = true; o.Domain.Enabled = true; o.Domain.Domain = "exemple.fr"; o.Domain.Administrators.Add("support"); }),
            ("serveur", "admin", Plain),
        })
        {
            Assert.DoesNotContain(Issues(image, With(name, change)), i => i.Code == "NTL-LSYS-119");
        }
    }

    [Theory]
    [InlineData("serveur", "admin", true)]
    [InlineData("mint", "admin", true)]
    [InlineData("debian", "admin", false)]
    [InlineData("alma", "admin", false)]
    [InlineData("alma", "wheel", true)]
    [InlineData("debian", "sudo", true)]
    [InlineData("debian", "wheel", false)]
    public void Name_that_gives_every_right_is_told(string image, string name, bool isTold)
    {
        Assert.Equal(isTold, Issues(image, With(name, o => o.Identity.Accounts[0].Administrator = false)).Any(i => i.Code == "NTL-LSYS-122"));
        Assert.DoesNotContain(Issues(image, With(name)), i => i.Code == "NTL-LSYS-122");
    }

    /// <summary>Fichier absent de l'ordinateur : une seule erreur, sur le compte dont c'est l'image.</summary>
    [Fact]
    public void Missing_picture_is_told_on_its_account()
    {
        var missing = Issues("serveur", l => l.Identity.Accounts.AddRange([new() { Name = "paul" }, new() { Name = "eleve", Picture = "/images/absente.png" }]), new InMemoryPlanInputs())
            .Where(i => i.Code == "NTL-LDSK-001");
        Assert.Equal("linux.identity.accounts[1].picture", Assert.Single(missing).Path);
    }

    private static LinuxOptions Options(Action<LinuxOptions> change)
    {
        var options = new LinuxOptions();
        change(options);
        return options;
    }

    private static IReadOnlyList<Core.Validation.ValidationIssue> Issues(string image, Action<LinuxOptions> change, IPlanInputs? inputs = null)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        change(preset.Linux);
        return new PlanBuilder(inputs: inputs).Build(preset, new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = Image(image) }).Issues;
    }
}
