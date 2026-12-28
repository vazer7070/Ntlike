using System.Collections;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Linux.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Linux.Hosts;
using Ntlike.Core.Utilities;
using Ntlike.Tests.Shared;
using Xunit.Abstractions;

namespace Ntlike.Core.Tests.Linux.Execution;

/// <summary>Secrets d'un script exporté sans eux : questions, empreintes, textes qui en contiennent, opérations de NTLike.</summary>
public sealed class ExportedSecretsTests(ITestOutputHelper output) : IDisposable
{
    /// <summary>Tous les caractères qu'un format peut écrire autrement.</summary>
    private const string Difficult = "Pa ss'\"\\$`é&<>#:{}[]%@!|*?~^=+,;./()-_n00n";

    /// <summary>Empreinte déjà faite : la même partout, sans tirage au sort.</summary>
    private const string Hash = "$6$abcdefgh$ScaOB4pLxnCRTCV2.rqRKAoBk8RvIpvMqQxRXCxSqqGNGC2KmkGRhLa4hsfgaGjQzwLRbLgdNFgoXsQcVoYJq0";

    private readonly string _directory = LinuxMachine.IsUsable ? LinuxMachine.CreateDirectory() : Directory.CreateTempSubdirectory("ntlike-export-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    public static TheoryData<string> Images =>
        new(nameof(LinuxSamples.UbuntuServer), nameof(LinuxSamples.UbuntuDesktop), nameof(LinuxSamples.DebianInstaller), nameof(LinuxSamples.UbuntuLegacy), nameof(LinuxSamples.Mint),
            nameof(LinuxSamples.AlmaLinux), nameof(LinuxSamples.Arch), nameof(LinuxSamples.FedoraLive), nameof(LinuxSamples.Leap15), nameof(LinuxSamples.Leap16), "Disk");

    /// <summary>Un secret ajouté à un module doit l'être ici : l'essai suivant le demandera alors au script exporté.</summary>
    [Fact]
    public void Every_secret_of_the_modules_is_tried()
    {
        var tried = PresetSecrets.Find(Preset(_ => SecretValue.PromptAtBuild())).Select(s => Regex.Replace(s.Path, @"\[\d+\]", "[]")).Where(p => p.StartsWith("linux.", StringComparison.Ordinal)).Distinct().Order(StringComparer.Ordinal);

        Assert.Equal(Paths(typeof(LinuxOptions), "linux", []).Distinct().Order(StringComparer.Ordinal), tried);

        static IEnumerable<string> Paths(Type type, string path, HashSet<Type> parents)
        {
            foreach (var property in type.GetProperties().Where(p => p.GetIndexParameters().Length == 0 && p.CanWrite))
            {
                var found = property.PropertyType;
                var name = path + "." + char.ToLowerInvariant(property.Name[0]) + property.Name[1..];
                if (found.IsGenericType && typeof(IEnumerable).IsAssignableFrom(found))
                {
                    (found, name) = (found.GetGenericArguments()[^1], name + "[]");
                }

                if (found == typeof(SecretValue))
                {
                    yield return name;
                }
                else if (found.Namespace?.StartsWith("Ntlike.", StringComparison.Ordinal) == true && found.IsClass && !parents.Contains(found))
                {
                    foreach (var inner in Paths(found, name, [.. parents, type]))
                    {
                        yield return inner;
                    }
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Images))]
    public void Each_secret_is_asked_once_by_its_name(string image)
    {
        var secrets = new DeferredSecretResolver();
        var plan = Plan(image, Preset(_ => SecretValue.PromptAtBuild()), secrets);

        var script = new BashScriptExporter().Export(plan, "x.sh", secrets);

        Assert.DoesNotContain("Secret-non-resolu", script, StringComparison.Ordinal);
        Assert.DoesNotContain("NtlikeSecret", script, StringComparison.Ordinal);
        var asked = Regex.Matches(script, "^    ntl_ask (?<id>Q[0-9]+) (?<name>[A-Z0-9_]+) '(?<label>[^\n]+)' (ligne|texte) ", RegexOptions.Multiline | RegexOptions.ExplicitCapture);
        output.WriteLine(string.Join('\n', asked.Select(a => a.Groups["name"].Value + " : " + a.Groups["label"].Value)));
        Assert.Equal(secrets.Secrets.Select(s => PresetSecrets.Name(s.Path!)).Order(), asked.Select(a => a.Groups["name"].Value).Order());
        Assert.Equal(asked.Count, asked.Select(a => a.Groups["label"].Value).Distinct().Count());
        Assert.All(asked, a => Assert.DoesNotMatch("^[A-Z_0-9]+$", a.Groups["label"].Value));
        Assert.Contains(asked, a => a.Groups["label"].Value == "Mot de passe de « alice »");
        Assert.Equal(BashScriptExporter.Questions(plan, secrets).Select(q => q.Name), asked.Select(a => a.Groups["name"].Value));
        Assert.DoesNotContain("Secret-non-resolu", WslScriptExporter.Export(plan, "x.ps1", secrets), StringComparison.Ordinal);
        if (LinuxMachine.IsUsable)
        {
            File.WriteAllText(_directory + "/x.sh", script);
            Assert.Equal((0, string.Empty), LinuxMachine.Run($"bash -n {_directory}/x.sh"));
        }
    }

    /// <summary>Ce que les étapes reçoivent du script est ce que donne un plan aux secrets résolus, au caractère près.</summary>
    [Theory]
    [MemberData(nameof(Images))]
    public void Steps_receive_the_same_secrets_as_in_a_build(string image)
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        static string Value(string path) => path.EndsWith("rootPassword", StringComparison.Ordinal) || path.Contains("accounts", StringComparison.Ordinal) ? Hash
            : path.Contains("scripts", StringComparison.Ordinal) ? "un" : path + Difficult;
        var preset = Preset(path => SecretValue.FromPlain(Value(path)));
        var secrets = new DeferredSecretResolver();
        var deferred = Plan(image, preset, secrets);
        var resolved = Plan(image, preset, SecretResolver.Basic);
        var script = new BashScriptExporter().Export(deferred, "x.sh", secrets);
        Directory.CreateDirectory(_directory + "/secrets");
        foreach (var (name, _) in BashScriptExporter.Questions(deferred, secrets))
        {
            var secret = PresetSecrets.Find(preset).Single(s => PresetSecrets.Name(s.Path) == name);
            File.WriteAllText($"{_directory}/secrets/{name}", secret.Secret.Data);
        }

        // Le reste des étapes ne dépend pas des secrets : disque chiffré, archive et image FOG compris.
        Assert.Equal(resolved.Steps.Select(s => s.Id), deferred.Steps.Select(s => s.Id));
        Assert.Equal(Bodies(resolved), Bodies(deferred));

        // Les fonctions des secrets, les questions, puis chaque envoi à une étape ou à un fichier.
        var functions = script[script.IndexOf("# Secrets :", StringComparison.Ordinal)..script.IndexOf("# Ce qui manque", StringComparison.Ordinal)];
        var texts = script.IndexOf("\ntext_T", StringComparison.Ordinal) is var first and >= 0 ? script[first..script.IndexOf("\nntl_files() {", StringComparison.Ordinal)] : string.Empty;
        var asked = string.Join('\n', Regex.Matches(script, "^    ntl_(ask|hash|compose|read_secret) [^\n]*", RegexOptions.Multiline).Select(m => m.Value));
        var sent = Regex.Matches(script, @"< <\((ntl_send [^\n]*)\)$", RegexOptions.Multiline).Select(m => $"echo @@; {m.Groups[1].Value}");
        File.WriteAllText(_directory + "/essai.sh", $"set -euo pipefail\nNTL_SECRETS={_directory}/secrets\n{functions}\n{texts}\n{asked}\n{string.Join('\n', sent)}\n");
        var (code, text) = LinuxMachine.Run($"bash {_directory}/essai.sh");

        Assert.True(code == 0, text);
        var expected = resolved.Steps.SelectMany(s => s.Actions).OfType<LinuxScriptAction>().Select(a => a.Script).Where(s => s.Secrets.Count > 0).ToList();
        var received = text.ReplaceLineEndings("\n").Split("@@\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.NotEmpty(expected);
        Assert.Equal(expected.Count, received.Length);
        foreach (var (step, values) in expected.Zip(received))
        {
            // Un mot de passe à découper l'est par l'étape.
            Assert.Equal(Readable(LinuxShell.Secrets(step.Secrets)), Readable(values));
        }

        // Des arguments secrets sont découpés sur le poste : au moment du plan, ils ne sont pas connus.
        static IEnumerable<string> Bodies(BuildPlan plan) => plan.Steps.SelectMany(s => s.Actions).OfType<LinuxScriptAction>()
            .Select(a => $"{a.Script.Name} {string.Join('|', a.Script.Inputs)} {string.Join('|', a.Script.Secrets.Keys)}\n{a.Script.Body}"
                .Replace("ntl_script_words \"$SECRET_1\"\n", string.Empty, StringComparison.Ordinal).Replace("\"${NTL_WORDS[@]}\"", "\"$SECRET_1\"", StringComparison.Ordinal));

        static string Readable(string lines) => string.Join('\n', lines.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('=', 2)).Select(p => p[0] + "=" + Encoding.UTF8.GetString(Convert.FromBase64String(p[1]))));
    }

    /// <summary>Deux secrets de même contenu ont deux questions, un secret employé deux fois n'en a qu'une ; une réponse vide est redemandée.</summary>
    [Fact]
    public void Two_secrets_with_the_same_content_are_two_questions()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var secrets = new DeferredSecretResolver();
        string Ask(SecretValue secret, string purpose, string path) => secrets.Resolve(secret, purpose, path)!;
        var shared = SecretValue.FromPlain("partage");
        var plan = Simple(new LinuxScript
        {
            Name = "lire", Place = LinuxPlace.Host, Body = "printf '= %s\\n' \"$A\" \"$B\" \"$C\" \"$D\" \"$E\" \"$F\"",
            Secrets = new Dictionary<string, string>
            {
                ["A"] = Ask(SecretValue.PromptAtBuild(), "mot de passe de « alice »", "a"), ["B"] = Ask(SecretValue.PromptAtBuild(), "mot de passe de « bruno »", "b"),
                ["C"] = Ask(shared, "partage", "c"), ["D"] = Ask(shared, "partage", "c"),
                ["E"] = LinuxAccountsHash(Ask(SecretValue.PromptAtBuild("Mot de passe de root :"), "root", "e")), ["F"] = Ask(SecretValue.FromEnvironment("ESSAI_VARIABLE"), "variable", "f"),
            },
        });
        File.WriteAllText(_directory + "/x.sh", new BashScriptExporter().Export(plan, "x.sh", secrets));

        var (code, text) = LinuxMachine.Run(Terminal($"--work {_directory}/travail"), "un\n\ndeux $x\ntrois'\npasse é\n");
        output.WriteLine(text);

        Assert.Equal(0, code);
        var lines = text.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).ToList();
        Assert.Equal(["Mot de passe de « alice » :", "Mot de passe de « bruno » :", "Mot de passe de « bruno » :", "Partage :", "Mot de passe de root :"], lines.Where(l => l.EndsWith(" :", StringComparison.Ordinal)));
        var values = lines.Where(l => l.StartsWith("= ", StringComparison.Ordinal)).Select(l => l[2..]).ToList();
        Assert.Equal(["un", "deux $x", "trois'", "trois'"], values.Take(4));
        Assert.Equal(LinuxPasswordHash.Sha512("passe é", values[4].Split('$')[2]), values[4]);
        Assert.Equal("de l'environnement", values[5]);

        // Sans terminal, le script dit tout ce qu'il lui faut avant la première étape.
        (code, text) = LinuxMachine.Run($"setsid env -u ESSAI_VARIABLE bash {_directory}/x.sh --work {_directory}/travail </dev/null");
        output.WriteLine(text);
        Assert.Equal(1, code);
        Assert.Contains("Secret à donner : Mot de passe de « alice » (fichier A du dossier de --secrets)", text, StringComparison.Ordinal);
        Assert.Contains("ou variable ESSAI_VARIABLE", text, StringComparison.Ordinal);
        Assert.DoesNotContain("[001/", text, StringComparison.Ordinal);
        Assert.Contains("  A  Mot de passe de « alice »", LinuxMachine.Run($"bash {_directory}/x.sh --list").Text, StringComparison.Ordinal);
    }

    /// <summary>Les secrets d'une opération de NTLike sont demandés avant la première étape, et donnés à elle seule par son environnement.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Secrets_of_an_operation_go_by_its_environment(bool isForWindows)
    {
        if (!LinuxMachine.IsUsable || (isForWindows && !ScriptRuntime.Available()))
        {
            return;
        }

        var secrets = new DeferredSecretResolver();
        var shared = SecretValue.PromptAtBuild();
        var plan = Simple(new LinuxScript
        {
            Name = "lire", Place = LinuxPlace.Host, Body = "printf '= %s\\n' \"$A\" \"$(env | grep -c NTLIKE_SECRET)\"",
            Secrets = new Dictionary<string, string> { ["A"] = secrets.Resolve(shared, "Mot de passe SSH", "deployment.fog.ssh.password")! },
        });
        plan.Steps.Add(new PlanStep
        {
            Id = "publier", Title = "Publier",
            Actions =
            [
                new Operation(true, [new("Deployment.Fog.Ssh.Password", "Mot de passe SSH", shared, secrets), new("Deployment.Fog.ApiToken", "Jeton", SecretValue.PromptAtBuild(), secrets),
                    new("deployment.fog.userToken", "Dans le preset", SecretValue.FromPlain("clair"), secrets), new("x", "Variable", SecretValue.FromEnvironment("ESSAI_VARIABLE"), secrets)]),
            ],
        });
        plan.Steps.Add(new PlanStep { Id = "paquet", Title = "Paquet", OnFailure = FailurePolicy.Continue, Actions = [new Operation(false, [])] });
        plan.Steps.Add(new PlanStep { Id = "apres", Title = "Après", Actions = [new LinuxScriptAction(new LinuxScript { Name = "apres", Place = LinuxPlace.Host, Body = $"cat {_directory}/appel; echo = après" })] });
        Directory.CreateDirectory(_directory + "/secrets");
        File.WriteAllText(_directory + "/secrets/DEPLOYMENT_FOG_SSH_PASSWORD", "l'un é\n");
        File.WriteAllText(_directory + "/secrets/DEPLOYMENT_FOG_APITOKEN", "l\"autre$");
        File.WriteAllText(_directory + "/ici.json", "{}");
        File.WriteAllText(_directory + "/ntlike", $"#!/bin/bash\n{{ printf '%s ' \"$@\"; echo; env | grep -E '^(NTLIKE_SECRET|ESSAI)' | sort; }} >>{_directory}/appel\n");
        var name = isForWindows ? "x.ps1" : "x.sh";
        string command;
        if (isForWindows)
        {
            Directory.CreateDirectory(_directory + "/bin");
            Directory.CreateDirectory(_directory + "/temp");
            File.WriteAllText(_directory + "/x.ps1", WslScriptExporter.Export(plan, name, secrets), WslScriptExporter.FileEncoding);
            File.WriteAllText(_directory + "/bin/wsl.exe", "#!/bin/bash\nshift 5\nexec \"$@\"\n");
            command = $"env TMPDIR={_directory}/temp PATH={_directory}/bin:$PATH ESSAI_VARIABLE=\"d'ici\" {ScriptRuntime.Pwsh} -NoProfile -File x.ps1 -Work {_directory}/travail -Workspace sortie -Preset ici.json";
        }
        else
        {
            File.WriteAllText(_directory + "/x.sh", new BashScriptExporter().Export(plan, name, secrets));
            command = $"ESSAI_VARIABLE=\"d'ici\" bash x.sh --work {_directory}/travail --workspace sortie --preset ici.json";
        }

        LinuxMachine.Run($"chmod 755 {_directory}/bin/* {_directory}/ntlike");
        var option = isForWindows ? "-" : "--";
        var (code, missing) = LinuxMachine.Run($"cd {_directory} && {command} {option}secrets secrets");
        Assert.Equal(1, code);
        Assert.Contains($"ntlike (option {option}ntlike)", missing.Replace("-Ntlike", "-ntlike", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("[001/", missing, StringComparison.Ordinal);

        (code, var text) = LinuxMachine.Run($"cd {_directory} && {command} {option}secrets secrets {option}ntlike ./ntlike");
        output.WriteLine(text);

        Assert.Equal(0, code);
        Assert.Equal(["= l'un é", "= 0", "= après"], text.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("= ", StringComparison.Ordinal)));
        Assert.Equal(
            [
                isForWindows ? $"fog publish {_directory}/ici.json --yes --workspace {_directory}/sortie " : $"fog publish ici.json --yes --workspace {_directory}/sortie ",
                "ESSAI_VARIABLE=d'ici", "NTLIKE_SECRET_DEPLOYMENT_FOG_APITOKEN=l\"autre$", "NTLIKE_SECRET_DEPLOYMENT_FOG_SSH_PASSWORD=l'un é",
                isForWindows ? $"fog publish {_directory}/ici.json --workspace {_directory}/sortie " : $"fog publish ici.json --workspace {_directory}/sortie ",
                "ESSAI_VARIABLE=d'ici",
            ],
            File.ReadAllLines(_directory + "/appel"));
    }

    /// <summary>Une adresse de proxy avec un compte est un secret : elle n'est jamais dans le script.</summary>
    [Theory]
    [MemberData(nameof(Images))]
    public void A_proxy_with_a_password_is_asked(string image)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        preset.Linux.Install.Enabled = true;
        preset.Linux.Identity.Accounts.Add(new() { Name = "alice", Password = SecretValue.PromptAtBuild() });
        preset.Linux.Network.Proxy.Url = "http://marie:motdepasse@proxy:3128";
        var secrets = new DeferredSecretResolver();

        var script = new BashScriptExporter().Export(Plan(image, preset, secrets), "x.sh", secrets);

        Assert.DoesNotContain("motdepasse", script, StringComparison.Ordinal);
        Assert.Contains(" LINUX_NETWORK_PROXY_URL 'Adresse du proxy' ", script, StringComparison.Ordinal);
    }

    /// <summary>Un contenu secret que rien ne permet de demander arrête l'export, au lieu d'être écrit dans le script.</summary>
    [Fact]
    public void An_unknown_secret_stops_the_export()
    {
        var plan = Simple(new LinuxScript { Name = "lire", Place = LinuxPlace.Host, Body = ":", Secrets = new Dictionary<string, string> { ["CLE"] = "calculée" } });

        var error = Assert.Throws<NotSupportedException>(() => new BashScriptExporter().Export(plan, "x.sh", new DeferredSecretResolver()));

        Assert.Contains("--sensitive-dir", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("calculée", error.Message, StringComparison.Ordinal);
    }

    private static string LinuxAccountsHash(string marker) => DeferredSecret.HashOf(marker)!;

    /// <summary>Le script, dans un terminal.</summary>
    private string Terminal(string options) => $"script -qefc \"ESSAI_VARIABLE=\\\"de l'environnement\\\" bash {_directory}/x.sh {options}\" /dev/null";

    private static BuildPlan Simple(LinuxScript script)
    {
        var plan = new BuildPlan { Title = "Essai", System = PresetSystem.Linux, PresetFile = "/x.json", Layout = new WorkspaceLayout("/travail") };
        plan.Steps.Add(new PlanStep { Id = "etape", Title = "Étape", Actions = [new LinuxScriptAction(script)] });
        return plan;
    }

    private sealed record Operation(bool Confirmed, IReadOnlyList<HostedSecret> Used) : HostedAction
    {
        public override string Summary => "Publier";

        public override string? Command => "fog publish";

        public override IReadOnlyList<string> Details => [];

        public override bool AsksConfirmation => Confirmed;

        public override IReadOnlyList<HostedSecret> CommandSecrets => Used;

        public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>Tous les secrets de tous les modules, chacun à sa place.</summary>
    private static Preset Preset(Func<string, SecretValue> secret)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        var linux = preset.Linux;
        linux.Image.Passphrase = secret("linux.image.passphrase");
        linux.Identity.RootPassword = secret("linux.identity.rootPassword");
        linux.Identity.Accounts.Add(new() { Name = "alice", Password = secret("linux.identity.accounts[0].password") });
        linux.Identity.Accounts.Add(new() { Name = "bruno", Password = secret("linux.identity.accounts[1].password") });
        linux.Boot.Password = secret("linux.boot.password");
        linux.Install.Enabled = true;
        linux.Install.DiskPassphrase = secret("linux.install.diskPassphrase");
        linux.Install.RecoveryPassphrase = secret("linux.install.recoveryPassphrase");
        linux.Network.Wifi.Add(new() { Ssid = "Bureau", Key = secret("linux.network.wifi[0].key") });
        (linux.Domain.Enabled, linux.Domain.Domain, linux.Domain.Account, linux.Domain.Password) = (true, "exemple.lan", "jonction", secret("linux.domain.password"));
        (linux.Registration.Key, linux.Registration.Account, linux.Registration.Password) = (secret("linux.registration.key"), "marie", secret("linux.registration.password"));
        linux.Shares.Add(new() { Source = "//srv/commun", SignIn = Core.Linux.Devices.LinuxShareSignIn.Account, Account = "marie", Password = secret("linux.shares[0].password") });
        linux.Printers.Add(new() { Name = "Hall", Address = "ipp://imprimante/ipp/print", SignIn = Core.Linux.Devices.LinuxPrinterSignIn.Account, Account = "marie", Password = secret("linux.printers[0].password") });
        linux.Software.Items.Add(new() { Name = "Agent", Source = "https://exemple.org/agent.run", SecretArguments = secret("linux.software.items[0].secretArguments") });
        linux.Scripts.Items.Add(new() { Name = "Fin", Content = "echo", Arguments = "a", SecretArguments = secret("linux.scripts.items[0].secretArguments") });
        (linux.Kernel.Signing.CertificateFile, linux.Kernel.Signing.EnrollmentPassword) = ("/cles/pilotes.der", secret("linux.kernel.signing.enrollmentPassword"));
        (linux.Output.Disk.Enabled, linux.Output.Disk.Partitions, linux.Output.Archive.Enabled) = (true, LinuxDiskPartitions.Install, true);
        var fog = preset.Deployment.Fog;
        (fog.Enabled, fog.ServerUrl, fog.Capture.Enabled, fog.Ssh.Host, fog.Ssh.Password) = (true, "http://fog.exemple.lan/fog", true, "fog.exemple.lan", secret("deployment.fog.ssh.password"));
        return preset;
    }

    private static BuildPlan Plan(string image, Preset preset, ISecretResolver secrets) => new PlanBuilder(inputs: new InMemoryPlanInputs()).Build(preset, new BuildRequest
    {
        SourcePath = "/images/source",
        WorkspaceRoot = "/travail",
        PresetFile = "/presets/essai.json",
        Timestamp = new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero),
        LinuxImage = image switch
        {
            nameof(LinuxSamples.UbuntuServer) => LinuxSamples.UbuntuServer(),
            nameof(LinuxSamples.UbuntuDesktop) => LinuxSamples.UbuntuDesktop(),
            nameof(LinuxSamples.DebianInstaller) => LinuxSamples.DebianInstaller(),
            nameof(LinuxSamples.UbuntuLegacy) => LinuxSamples.UbuntuLegacy(),
            nameof(LinuxSamples.Mint) => LinuxSamples.Mint(),
            nameof(LinuxSamples.AlmaLinux) => LinuxSamples.AlmaLinux(),
            nameof(LinuxSamples.Arch) => LinuxSamples.Arch(),
            nameof(LinuxSamples.FedoraLive) => LinuxSamples.FedoraLive(),
            nameof(LinuxSamples.Leap15) => LinuxSamples.Leap15(),
            nameof(LinuxSamples.Leap16) => LinuxSamples.Leap16(),
            _ => new LinuxImageInfo
            {
                Kind = LinuxImageKind.Disk, Family = LinuxFamily.Debian, Distribution = "debian",
                Disk = new LinuxDiskInfo(Core.Linux.Images.Disks.DiskFormat.Raw, 4L << 30) { Partitions = [new Core.Linux.Images.Disks.DiskPartition(1, 1 << 20, 3L << 30)] },
            },
        },
    }, secrets);
}
