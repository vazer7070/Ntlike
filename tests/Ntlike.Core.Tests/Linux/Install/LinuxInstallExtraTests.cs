using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Tests.Linux.Install.LinuxAnswerTexts;

namespace Ntlike.Core.Tests.Linux.Install;

/// <summary>Ce que l'utilisateur ajoute aux réponses, et le contrôle des fichiers joints.</summary>
public sealed class LinuxInstallExtraTests
{
    /// <summary>Les commandes ajoutées à la main s'exécutent après celles de NTLike, sans les remplacer.</summary>
    [Fact]
    public void Commands_of_the_user_join_those_of_ntlike()
    {
        var yaml = Yaml(LinuxSamples.UbuntuServer(), o =>
        {
            Account(o);
            o.Install.Layout = LinuxDiskLayout.Custom;
            o.Install.Partitions.Add(new() { Mount = "/" });
            o.Install.Extra = "early-commands:\n  # avant\n  - echo avant\nupdates: all\nlate-commands: [echo bonjour, [ls, -l]]\ntimezone: Asia/Tokyo\n";
        });
        Assert.Equal("echo avant", (string?)yaml["early-commands"]!.AsArray()[^1]);
        Assert.Equal(2, yaml["early-commands"]!.AsArray().Count);
        var after = yaml["late-commands"]!.AsArray();
        Assert.Contains("install.sh", (string?)after[0], StringComparison.Ordinal);
        Assert.Equal("echo bonjour", (string?)after[^2]);
        Assert.Equal("""["ls","-l"]""", after[^1]!.ToJsonString());
        Assert.Equal("all", (string?)yaml["updates"]);
        Assert.Equal("Asia/Tokyo", (string?)yaml["timezone"]);

        var legacy = Of(LinuxSamples.UbuntuLegacy(), o =>
        {
            o.Install.CommandsAfter.Add("echo un");
            o.Install.Extra = "# la suite\nd-i preseed/late_command string echo deux; \\\n  echo trois\nd-i preseed/early_command string true\n";
        });
        Assert.Contains("d-i preseed/late_command string echo un; echo deux; echo trois; true\n", legacy);
        Assert.Single(legacy.Split('\n'), l => l.Contains("late_command", StringComparison.Ordinal));
        Assert.EndsWith("# la suite\nd-i preseed/early_command string true\n", legacy, StringComparison.Ordinal);
        var mint = Of(LinuxSamples.Mint(), o => { Account(o); o.Install.Extra = "ubiquity ubiquity/success_command string echo deux"; });
        Assert.Contains("ntlike/install.sh; fi; echo deux; true\n", mint);
        Assert.DoesNotContain("Lignes ajoutées", mint);

        var agama = JsonNode.Parse(Of(LinuxSamples.Leap16(), o => { Account(o); o.Install.Extra = """{"scripts": {"post": [{"name": "a.sh", "content": "echo a"}], "pre": [{"name": "b.sh", "content": "echo b"}]}}"""; }))!;
        Assert.Equal(["ntlike.sh", "a.sh"], agama["scripts"]!["post"]!.AsArray().Select(s => (string?)s!["name"]));
        Assert.Single(agama["scripts"]!["pre"]!.AsArray());

        XNamespace y = "http://www.suse.com/1.0/yast2ns";
        var scripts = XDocument.Parse(Of(LinuxSamples.Leap15(), o =>
        {
            Account(o);
            o.Install.Extra = "<scripts><chroot-scripts config:type=\"list\"><script><filename>a.sh</filename></script></chroot-scripts><init-scripts config:type=\"list\"><script><filename>b.sh</filename></script></init-scripts></scripts>";
        })).Root!.Element(y + "scripts")!;
        Assert.Equal(["ntlike.sh", "a.sh", "ntlike-end.sh"], scripts.Element(y + "chroot-scripts")!.Elements().Select(s => (string?)s.Element(y + "filename")));
        Assert.Single(scripts.Element(y + "init-scripts")!.Elements());

        var arch = JsonNode.Parse(Of(LinuxSamples.Arch(), o => { Account(o); o.Install.Extra = """{"packages": ["vim"]}"""; }))!["packages"]!.AsArray().Select(p => (string?)p).ToList();
        Assert.Contains("grub", arch);
        Assert.Equal("vim", arch[^1]);
    }

    /// <summary>Réunies sur une ligne, les commandes s'exécutent toutes, chacune comme si elle était seule.</summary>
    [Fact]
    public void A_command_never_silences_the_next_one()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        string[] commands = ["echo un # note", "true &", "if true\nthen echo '50%\\'\nfi", "echo deux;", "echo \"trois $((1 + 2))\""];
        var line = Of(LinuxSamples.UbuntuLegacy(), o => o.Install.CommandsBefore.AddRange(commands)).Split('\n').Single(l => l.StartsWith("d-i partman/early_command string ", StringComparison.Ordinal));
        line = line["d-i partman/early_command string ".Length..];
        Assert.Equal("un\n50%\\\ndeux\ntrois 3\n", Shell(line[..line.IndexOf("; a=$(", StringComparison.Ordinal)]));
    }

    /// <summary>partman n'écrit que les options qu'il connaît : le fstab du système installé reçoit celles du preset.</summary>
    [Fact]
    public void Mount_options_reach_the_installed_system()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        const string Fstab = """
            # / was on /dev/sda2 during installation
            UUID=1111 /               btrfs   noatime,subvol=@ 0       1
            UUID=1111 /home           btrfs   noatime,subvol=@home 0       2
            UUID=2222 /data           ext4    noexec          0       2
            UUID=2222 /data/b         ext4    defaults        0       2
            UUID=3333 none            swap    sw              0       0

            """;
        foreach (var image in new[] { LinuxSamples.UbuntuLegacy(), LinuxSamples.Mint() })
        {
            var text = Of(image, o =>
            {
                o.Install.Layout = LinuxDiskLayout.Custom;
                o.Install.Partitions.AddRange(
                [
                    new() { Mount = "/", FileSystem = "btrfs", Megabytes = 9000, Options = "compress=zstd, noatime" }, new() { Mount = "/data", Options = "nofail,noexec" },
                    new() { Mount = "swap", Megabytes = 1000, Options = "pri=5" }, new() { Mount = "/data/b", Megabytes = 1000 },
                ]);
            });
            var command = text.Split('\n').Single(l => l.Contains("late_command", StringComparison.Ordinal) || l.Contains("success_command", StringComparison.Ordinal)).Split(" string ", 2)[1];
            var file = Path.GetTempFileName();
            try
            {
                File.WriteAllText(file, Fstab);
                Shell(command.Replace("/target/etc/fstab", file, StringComparison.Ordinal));
                Assert.Equal(
                    Fstab.Replace("noatime,subvol=@ ", "compress=zstd,noatime,subvol=@ ", StringComparison.Ordinal).Replace("noexec ", "nofail,noexec ", StringComparison.Ordinal).Replace("sw   ", "pri=5   ", StringComparison.Ordinal),
                    File.ReadAllText(file));
            }
            finally
            {
                File.Delete(file);
            }
        }
    }

    /// <summary>Le plan relit chaque fichier de réponses : l'ajout qui le casse est une erreur, le fichier de l'utilisateur part tel quel.</summary>
    [Fact]
    public void Answers_are_read_again_by_the_plan()
    {
        var issues = Issues(LinuxSamples.UbuntuServer(), o => { o.Install.Extra = "apt: [\n"; o.Install.Profiles.Add(new() { Name = "Salle" }); });
        var issue = Assert.Single(issues, i => i.Code == "NTL-LINS-002");
        Assert.Equal((IssueSeverity.Error, "linux.install.extra"), (issue.Severity, issue.Path));

        issues = Issues(LinuxSamples.UbuntuServer(), o => o.Install.Profiles.Add(new() { Name = "Salle", AnswerFile = "/preset/casse.yaml" }), new InMemoryPlanInputs().AddText("/preset/casse.yaml", "version: 1\nidentity: [\n"));
        issue = Assert.Single(issues, i => i.Code == "NTL-LINS-002");
        Assert.Equal((IssueSeverity.Warning, "linux.install.profiles[0].answerFile"), (issue.Severity, issue.Path));
        Assert.InRange(issue.Message.Length, 1, 120);
    }

    /// <summary>Un préréglage ordinaire ne donne aucun écart, quel que soit l'installeur ; toutes ses installations sont contrôlées.</summary>
    [Fact]
    public void Every_format_is_correct_for_a_full_preset()
    {
        foreach (var image in EveryImage())
        {
            var issues = Issues(image, o =>
            {
                Account(o);
                o.Identity.RootPassword = Plain("racine");
                o.Identity.HostName = "PC-{SERIAL:6}";
                o.Install.DiskPassphrase = Plain("phrase");
                o.Install.Mirror = "https://miroir.example.test/depot";
                o.Install.CommandsBefore.Add("echo avant # note");
                o.Install.CommandsAfter.Add("echo après &");
                o.Install.Profiles.Add(new() { Name = "Salle", HostName = "SALLE-{SERIAL:4}", Layout = LinuxDiskLayout.Custom, Partitions = [new() { Mount = "/", Megabytes = 20000 }, new() { Mount = "/srv", Lvm = false, Options = "nofail" }] });
                o.Install.Profiles.Add(new() { Name = "À la main", Layout = LinuxDiskLayout.Lvm, FileSystem = "ext4" });
            });
            Assert.True(issues.All(i => i.Severity < IssueSeverity.Warning), image.Installer + "\n" + string.Join('\n', issues));
        }
    }

    [Fact]
    public void Mirror_reaches_ubiquity()
    {
        var text = Of(LinuxSamples.Mint(), o => { Account(o); o.Install.Mirror = "http://miroir.example.test:8080/ubuntu"; });
        Assert.Contains("d-i mirror/protocol select http\nd-i mirror/http/hostname string miroir.example.test:8080\nd-i mirror/http/directory string /ubuntu\n", text);
        Assert.DoesNotContain("mirror/", Of(LinuxSamples.Mint(), Account));
    }

    /// <summary>Le support garde les secrets des étapes de fin d'installation : ils sont nommés, les empreintes des comptes non.</summary>
    [Fact]
    public void Secrets_left_on_the_media_are_named()
    {
        Action<LinuxOptions> change = o =>
        {
            Account(o);
            o.Scripts.Items.Add(new() { Name = "clé", Moment = LinuxScriptMoment.Install, Content = "echo", SecretArguments = Plain("valeur"), Arguments = "{secret}" });
        };
        var issue = Assert.Single(Issues(LinuxSamples.UbuntuServer(), change), i => i.Code == "NTL-LINS-003");
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Contains("Script « clé »", issue.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Compte", issue.Detail, StringComparison.Ordinal);
        Assert.All(EveryImage(), image => Assert.DoesNotContain(Issues(image, Account), i => i.Code == "NTL-LINS-003"));

        // Un script de première session garde le sien dans l'image, avec ou sans système racine.
        Action<LinuxOptions> login = o =>
        {
            Account(o);
            o.Scripts.Items.Add(new() { Name = "agent", Moment = LinuxScriptMoment.FirstLogin, Content = "echo", SecretArguments = Plain("valeur") });
            o.Scripts.Items.Add(new() { Name = "sans secret", Moment = LinuxScriptMoment.FirstLogin, Content = "echo" });
            o.Scripts.Items.Add(new() { Name = "outil", Moment = LinuxScriptMoment.FirstLogin, Content = "echo", SecretArguments = Plain("autre") });
        };
        Assert.All([LinuxSamples.UbuntuServer(), LinuxSamples.UbuntuLegacy(), LinuxSamples.AlmaLinux()], image =>
            Assert.EndsWith(" : Script « agent », Script « outil »", Assert.Single(Issues(image, login), i => i.Code == "NTL-LINS-003").Detail, StringComparison.Ordinal));

        // Servi par le réseau, le support a déjà son avertissement, qui nomme tous les secrets.
        Assert.DoesNotContain(Issues(LinuxSamples.UbuntuServer(), change, also: p => p.Deployment.Pxe.Linux.Enabled = true), i => i.Code == "NTL-LINS-003");

        // Sans système racine, la jonction voyage aussi sur le support.
        issue = Assert.Single(
            Issues(LinuxSamples.UbuntuLegacy(), o =>
            {
                (o.Domain.Enabled, o.Domain.Domain, o.Domain.Account, o.Domain.Password) = (true, "contoso.com", "jonction", Plain("secret-domaine"));
                o.Domain.When = LinuxDomainTime.Install;
            }),
            i => i.Code == "NTL-LINS-003");
        Assert.Contains("Jonction", issue.Detail, StringComparison.Ordinal);
    }

    /// <summary>Même règle pour l'image qui attend son premier démarrage : une installation manuelle y laisse les étapes de la fin d'installation.</summary>
    [Fact]
    public void Secrets_left_in_the_image_are_named()
    {
        static void Manual(Preset preset) => preset.Linux.Install.KeepManual = true;
        Action<LinuxOptions> change = o =>
        {
            Account(o);
            o.Scripts.Items.Add(new() { Name = "clé", Moment = LinuxScriptMoment.FirstBoot, Content = "echo", SecretArguments = Plain("valeur"), Arguments = "{secret}" });
        };

        // Une remarque par système installé ; le plan n'en garde qu'une.
        var details = Issues(LinuxSamples.UbuntuServer(), change, also: Manual).Where(i => i.Code == "NTL-LFBT-001").Select(i => i.Detail).Distinct();
        Assert.EndsWith(" : Script « clé »", Assert.Single(details), StringComparison.Ordinal);
        Assert.All(EveryImage(), image => Assert.DoesNotContain(Issues(image, Account, also: Manual), i => i.Code == "NTL-LFBT-001"));
    }

    private static List<ValidationIssue> Issues(LinuxImageInfo image, Action<LinuxOptions> change, IPlanInputs? inputs = null, Action<Preset>? also = null)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        preset.Linux.Install.Enabled = true;
        preset.Linux.Install.KeepManual = false;
        change(preset.Linux);
        also?.Invoke(preset);
        var request = new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = image };
        var common = new PlanContext(preset, request, new WorkspaceLayout(request.WorkspaceRoot), new SecretResolver(), new DefaultToolLocator(), inputs ?? new NoPlanInputs());
        LinuxPlanBuilder.Collect(new LinuxPlanContext(common, image), LinuxModules.All);
        return [.. common.Issues];
    }

    private static string Shell(string command)
    {
        using var process = Process.Start(new ProcessStartInfo("sh") { ArgumentList = { "-c", command }, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var text = process.StandardOutput.ReadToEnd();
        Assert.Equal(string.Empty, process.StandardError.ReadToEnd());
        process.WaitForExit();
        return text;
    }
}
