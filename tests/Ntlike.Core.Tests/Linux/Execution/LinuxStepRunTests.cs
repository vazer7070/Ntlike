using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Execution;
using Ntlike.Core.Linux.FirstBoot;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Linux.Hosts;
using Ntlike.Core.Tests.TestSupport;
using Xunit.Abstractions;

namespace Ntlike.Core.Tests.Linux.Execution;

/// <summary>
/// Étapes exécutées dans une petite racine, par une session puis par le script exporté : les deux donnent la même chose. Linux et root
/// seulement ; <c>/etc/resolv.conf</c> y est toujours un leurre.
/// </summary>
public sealed partial class LinuxStepRunTests(ITestOutputHelper output) : IDisposable
{
    /// <summary>Racine faite des programmes de cette machine, sur une superposition jetable.</summary>
    private const string OpenRoot = """
        cd "$NTL_ROOT"
        mkdir -p etc usr var "$NTL_SESSION/over/upper" "$NTL_SESSION/over/work"
        for name in bin sbin lib lib64; do ln -s "usr/$name" "$name"; done
        mount -t overlay -o "lowerdir=/usr,upperdir=$NTL_SESSION/over/upper,workdir=$NTL_SESSION/over/work" essai usr
        cp -L -- /etc/os-release etc/os-release
        ntl_enter_root
        """;

    private readonly string _directory = LinuxMachine.IsUsable ? LinuxMachine.CreateDirectory() : string.Empty;

    public void Dispose()
    {
        if (_directory.Length > 0)
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Names_are_lent_to_each_step_and_the_image_keeps_its_own(bool isExported)
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        (string Name, string Make)[] own =
        [
            ("absent", ":"),
            ("lien", "ln -s ../run/systemd/resolve/stub-resolv.conf \"$f\""),
            ("fichier", "echo 'nameserver 192.0.2.1' >\"$f\"; chmod 640 \"$f\"; chown 1:2 \"$f\"; touch -d @1000000000 \"$f\""),
        ];
        const string kept = "le sien";
        (string Name, string Body, string Expected)[] steps =
        [
            ("rien", "true", kept),
            ("echec", "exit 3", kept),
            ("ecrit", "echo nouveau >/etc/resolv.conf", "regular file 644 0:0 nouveau"),
            ("remplace", "rm /etc/resolv.conf; ln -s /ailleurs /etc/resolv.conf", "symbolic link /ailleurs"),
            ("retire", "rm /etc/resolv.conf", "absent"),
        ];
        var expected = new Dictionary<string, string>
        {
            ["absent"] = "absent",
            ["lien"] = "symbolic link ../run/systemd/resolve/stub-resolv.conf",
            ["fichier"] = "regular file 640 1:2 1000000000 nameserver 192.0.2.1",
        };
        const string show = """
            f=$NTL_ROOT/etc/resolv.conf
            if [ -L "$f" ]; then echo "= $1 symbolic link $(readlink "$f")"
            elif [ ! -e "$f" ]; then echo "= $1 absent"
            else date=$(stat -c %Y "$f"); [ "$date" = 1000000000 ] || date=''; echo "= $1 $(stat -c '%F %a %u:%g' "$f") ${date:+$date }$(cat "$f")"; fi
            """;
        var scripts = new List<LinuxScript> { Host("ouvrir", OpenRoot) };
        var wanted = new List<string>();
        foreach (var (name, make) in own)
        {
            foreach (var step in steps)
            {
                var id = $"{name}-{step.Name}";
                scripts.Add(Host("avant-" + id, $"f=$NTL_ROOT/etc/resolv.conf; rm -f \"$f\"; {make}"));
                scripts.Add(new LinuxScript { Name = id, Body = $"if grep -qx 'nameserver 192.0.2.53' /etc/resolv.conf && [ -x /usr/sbin/policy-rc.d ]; then echo '= {id} noms'; fi\n{step.Body}" });
                scripts.Add(Host("apres-" + id, show.Replace("$1", id, StringComparison.Ordinal)));
                wanted.Add($"= {id} noms");
                wanted.Add($"= {id} {(step.Expected == kept ? expected[name] : step.Expected)}");
            }
        }

        // Une étape qui change les fichiers de l'image voit les siens.
        scripts.Add(Host("avant-siens", "rm -f \"$NTL_ROOT/etc/resolv.conf\"; echo 'nameserver 192.0.2.1' >\"$NTL_ROOT/etc/resolv.conf\""));
        scripts.Add(new LinuxScript { Name = "siens", UsesImageFiles = true, Body = "echo \"= siens $(cat /etc/resolv.conf)\"\nsed -i s/192/198/ /etc/resolv.conf" });
        scripts.Add(Host("apres-siens", "echo \"= siens $(cat \"$NTL_ROOT/etc/resolv.conf\")\"\n[ -e \"$NTL_ROOT/usr/sbin/policy-rc.d\" ] || echo '= aucun reste'\nntl_leave_root"));
        wanted.AddRange(["= siens nameserver 192.0.2.1", "= siens nameserver 198.0.2.1", "= aucun reste"]);

        var lines = await RunAsync(scripts, isExported);

        Assert.Equal(wanted, lines.Where(l => l.StartsWith("= ", StringComparison.Ordinal)));
        Assert.Equal(LinuxMachine.Names, File.ReadAllText(LinuxMachine.DecoyOf(_directory)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_input_name_serves_again_for_a_file_or_a_folder(bool isExported)
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        Directory.CreateDirectory(_directory + "/dossier");
        File.WriteAllText(_directory + "/dossier/a", "du dossier");
        File.WriteAllText(_directory + "/un", "du premier fichier");
        File.WriteAllText(_directory + "/deux", "du second fichier");
        const string read = "echo \"= $(cat /run/ntlike/inputs/entrée* 2>/dev/null || cat /run/ntlike/inputs/entrée*/a)\"";
        LinuxScript Read(string name, string source) => new() { Name = name, Body = read, Inputs = [new LinuxInput("entrée d'ici", $"{_directory}/{source}")] };

        var lines = await RunAsync(
            [
                Host("ouvrir", OpenRoot),
                Read("a", "un"),
                Host("entre", "echo \"= reste $(find \"$NTL_SHARE/inputs\" \"$NTL_SESSION/sources\" -mindepth 1 | wc -l)\""),
                Read("b", "deux"), Read("c", "dossier"), Read("d", "un"),
                new LinuxScript { Name = "e", Place = LinuxPlace.Host, Body = "echo \"= $(cat \"$NTL_DIR/inputs/entrée d'ici\")\"", Inputs = [new LinuxInput("entrée d'ici", _directory + "/deux")] },
                Host("fermer", "ntl_leave_root"),
            ],
            isExported);

        Assert.Equal(
            ["= du premier fichier", "= reste 0", "= du second fichier", "= du dossier", "= du premier fichier", "= du second fichier"],
            lines.Where(l => l.StartsWith("= ", StringComparison.Ordinal)));
        Assert.Equal("du dossier", File.ReadAllText(_directory + "/dossier/a"));
    }

    /// <summary>Un dossier de paquets, ajouté comme dépôt par une étape, est lu par celles qui la suivent.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_input_can_stay_for_the_following_steps(bool isExported)
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        foreach (var name in new[] { "depot", "autre" })
        {
            Directory.CreateDirectory(_directory + "/" + name);
            File.WriteAllText($"{_directory}/{name}/Packages", "liste " + name);
        }

        const string read = "echo \"= $(cat /run/ntlike/inputs/depot-1/Packages) : $(ls /run/ntlike/inputs)\"";
        LinuxInput Folder(string source, bool stays) => new("depot-1", $"{_directory}/{source}") { Stays = stays };
        LinuxScript Add(string name, string source) => new() { Name = name, Body = "true", Inputs = [Folder(source, true), new LinuxInput("cle", _directory + "/depot/Packages")] };
        LinuxScript Read(string name, params LinuxInput[] inputs) => new() { Name = name, Body = read, Inputs = inputs };

        var lines = await RunAsync(
            [
                Host("ouvrir", OpenRoot),
                Add("a", "depot"), Read("b"), Read("c"),
                Add("d", "autre"), Read("e"),
                Read("f", Folder("depot", false)),
                Host("fin", "echo \"= reste $(find \"$NTL_SHARE/inputs\" \"$NTL_SESSION/sources\" \"$NTL_SESSION/stays\" -mindepth 1 | wc -l)\"\nntl_leave_root"),
            ],
            isExported);

        Assert.Equal(
            ["= liste depot : depot-1", "= liste depot : depot-1", "= liste autre : depot-1", "= liste depot : depot-1", "= reste 0"],
            lines.Where(l => l.StartsWith("= ", StringComparison.Ordinal)));
        Assert.Equal("liste depot", File.ReadAllText(_directory + "/depot/Packages"));
    }

    /// <summary>Les clés SSH de la machine qui construit partent à la fermeture ; le service qui en fait sur chaque poste est écrit dans l'image.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_image_is_closed_with_a_service_that_makes_its_host_keys(bool isExported)
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var image = _directory + "/image";
        foreach (var folder in new[] { "etc/ssh", "usr", "var" })
        {
            Directory.CreateDirectory(image + "/" + folder);
        }

        var open = $$"""
            for name in bin sbin lib lib64; do ln -s "usr/$name" '{{image}}'/"$name"; done
            ntl_open_layers essai '{{image}}' 0:0:directory:
            mkdir "$NTL_SESSION/haut" "$NTL_SESSION/travail"
            mount -t overlay -o "lowerdir=/usr,upperdir=$NTL_SESSION/haut,workdir=$NTL_SESSION/travail" essai "$NTL_ROOT/usr"
            mkdir -p "$NTL_ROOT/usr/lib/systemd/system"
            : >"$NTL_ROOT/usr/lib/systemd/system/ssh.service"
            for name in ssh-keygen systemctl; do printf '#!/bin/sh\necho "= %s $*"\n' "$name" >"$NTL_ROOT/usr/bin/$name.essai"; chmod 755 "$NTL_ROOT/usr/bin/$name.essai"; mv -f "$NTL_ROOT/usr/bin/$name.essai" "$NTL_ROOT/usr/bin/$name"; done
            """;
        var lines = await RunAsync(
            [
                Host("ouvrir", open),
                new LinuxScript { Name = "cles", Body = "for name in rsa ed25519; do echo secret >/etc/ssh/ssh_host_${name}_key; echo \"ssh-$name AAAA root@$(uname -n)\" >/etc/ssh/ssh_host_${name}_key.pub; done" },
                Host("fermer", "ntl_close_layers essai\n(cd \"$NTL_SESSION/essai/upper\" && find . -type f -printf '= %P\\n' | sort)\nntl_drop_layers essai"),
            ],
            isExported);

        Assert.Equal(["= systemctl enable ntlike-ssh-keys.service", "= etc/systemd/system/ntlike-ssh-keys.service"], lines.Where(l => l.StartsWith("= ", StringComparison.Ordinal)));
        Assert.DoesNotContain(lines, l => l.Contains("Clés SSH", StringComparison.Ordinal));
    }

    /// <summary>Le noyau écrit une espace « \\040 » dans la liste des montages : ceux d'un dossier à espaces sont démontés comme les autres.</summary>
    [Fact]
    public void Nothing_stays_mounted_in_a_folder_with_spaces()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var plan = Plan([Host("ouvrir", OpenRoot), Host("fermer", "ntl_leave_root\n! ls \"$NTL_ROOT/proc/self\" 2>/dev/null || exit 3\nmountpoint -q \"$NTL_ROOT/usr\" && exit 4\necho \"= ${NTL_SESSION%/ntlike/*}\"")]);

        var (code, text) = Export(plan, $"--work \"{_directory}/l'été à \\$deux\"");

        Assert.True(code == 0, text);
        Assert.Contains($"= {_directory}/l'été à $deux\n", text, StringComparison.Ordinal);
    }

    /// <summary>Le script exporté s'arrête où une construction s'arrête, même au milieu d'une fonction.</summary>
    [Fact]
    public void An_exported_step_stops_at_its_first_error()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        File.WriteAllText(_directory + "/fichier", string.Empty);
        var plan = Plan([]);
        plan.Steps.Add(new PlanStep
        {
            Id = "1", Title = "Copie", OnFailure = FailurePolicy.Continue,
            Actions = [new CopyAction(_directory + "/fichier", _directory + "/fichier/x/y"), new LinuxScriptAction(Host("jamais", "echo jamais"))],
            Finally = [new LinuxScriptAction(Host("rangement", "echo rangement"))],
        });
        plan.Steps.Add(new PlanStep
        {
            Id = "2", Title = "Entrée", OnFailure = FailurePolicy.Continue,
            Actions = [new DeletePathAction(_directory + "/fichier"), new LinuxScriptAction(new LinuxScript { Name = "absente", Place = LinuxPlace.Host, Body = "echo jamais", Inputs = [new LinuxInput("x", _directory + "/fichier")] })],
        });
        plan.Steps.Add(new PlanStep { Id = "3", Title = "Suite", Actions = [new LinuxScriptAction(Host("suite", "echo suite"))] });
        plan.Steps.Add(new PlanStep { Id = "4", Title = "Rangement raté", Actions = [new LinuxScriptAction(Host("ok", "true"))], Finally = [new LinuxScriptAction(Host("rate", "exit 7"))] });

        var (code, text) = Export(plan);

        output.WriteLine(text);
        Assert.Equal(1, code);
        Assert.DoesNotContain("jamais", text, StringComparison.Ordinal);
        Assert.Contains("  rangement\n", text, StringComparison.Ordinal);
        Assert.Contains("  suite\n", text, StringComparison.Ordinal);
        Assert.Equal(["001", "002", "004"], Regex.Matches(text, @"\[(\d+)\] ÉCHEC").Select(m => m.Groups[1].Value));
    }

    /// <summary>Le programme et un script exporté se servent du même dossier de travail : le second attend, sans rien effacer.</summary>
    [Fact]
    public async Task A_build_and_an_exported_script_take_turns()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var host = new PrivateLinuxHost(_directory);
        await using (var session = await host.OpenAsync())
        {
            Assert.Equal(0, await session.RunAsync(Host("avant", "echo gardé >\"$NTL_SESSION/x\""), _ => { }));
            var (_, waiting) = Export(Plan([Host("a", "echo passé")]), $"--work {_directory}/work", limit: 3);
            Assert.Contains("attente de sa fin", waiting, StringComparison.Ordinal);
            Assert.DoesNotContain("passé", waiting, StringComparison.Ordinal);
            Assert.Equal(0, await session.RunAsync(Host("apres", "grep -q gardé \"$NTL_SESSION/x\""), _ => { }));
        }

        Assert.Contains("  passé\n", Export(Plan([Host("a", "echo passé")]), $"--work {_directory}/work").Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_full_disk_is_named()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var (code, text) = Export(Plan([Host("a", "mkdir \"$NTL_SESSION/m\"; mount -t tmpfs -o size=1m essai \"$NTL_SESSION/m\"; head -c 2M /dev/zero >\"$NTL_SESSION/m/x\"")]));

        output.WriteLine(text);
        Assert.Equal(2, code);
        Assert.Contains("ÉCHEC : disque plein", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_exported_script_asks_each_secret_of_the_first_boot(bool isTyped)
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        const string first = " p'a\"ss $wörd", second = "autre";
        var context = new LinuxPlanContext(TestContexts.Create(new Preset { System = PresetSystem.Linux }, kind: null), new LinuxImageInfo { Kind = LinuxImageKind.Casper, Layers = [new LinuxLayer("a", 0, 1)] });
        var files = LinuxPayload.Files(context,
        [
            new LinuxStep { Name = "jonction", Title = "Jonction", Body = "true", Secrets = new Dictionary<string, string> { ["MOT"] = first, ["CLE"] = second } },
            new LinuxStep { Name = "agent", Title = "Agent", Body = "true", Secrets = new Dictionary<string, string> { ["MOT"] = second } },
        ]);
        var secrets = files.Where(f => f.Sensitive).ToList();
        var embedded = LinuxFileScript.For(files, "/var/lib/ntlike", "x");
        const string read = "(ntl_secrets <\"$FILE\"; printf '= %s|%s\\n' \"$MOT\" \"${CLE:-}\"; stat -c '= %a' \"$FILE\")";
        LinuxScript Read(string name, string path) => new() { Name = name, Place = LinuxPlace.Host, Body = read.Replace("$FILE", path, StringComparison.Ordinal) };

        // Dans l'image d'abord, puis à côté d'un support : les mêmes questions servent aux deux.
        var plan = Plan([new LinuxScript { Name = "deposer", Place = LinuxPlace.Host, Body = embedded.Body, Inputs = embedded.Inputs, Secrets = embedded.Secrets }]);
        plan.Steps.Add(new PlanStep
        {
            Id = "support", Title = "Support",
            Actions = [.. secrets.Select((s, i) => new WriteTextFileAction($"{_directory}/support/{i}/{s.Path}", s.Content!) { Sensitive = true })],
        });
        plan.Steps.Add(new PlanStep
        {
            Id = "lire", Title = "Lire",
            Actions =
            [
                .. secrets.Select((s, i) => new LinuxScriptAction(Read("image" + i, "$NTL_ROOT/var/lib/ntlike/" + s.Path))),
                .. secrets.Select((s, i) => new LinuxScriptAction(Read("support" + i, $"{_directory}/support/{i}/{s.Path}"))),
            ],
        });
        var asked = BashScriptExporter.Secrets(plan);
        Assert.Equal(["CLE_jonction", "MOT_agent", "MOT_jonction"], asked.Keys);
        Assert.Equal([second, second, first], asked.Values);

        // Au clavier, dans l'ordre des questions du script.
        string text;
        int code;
        if (isTyped)
        {
            var order = Regex.Matches(new BashScriptExporter().Export(plan, "x.sh"), @"^    ntl_ask \w+ (\w+) ", RegexOptions.Multiline).Select(m => asked[m.Groups[1].Value]);
            (code, text) = Export(plan, input: string.Concat(order.Select(s => s + "\n")));
        }
        else
        {
            BashScriptExporter.WriteSecrets(plan, _directory + "/secrets");
            (code, text) = Export(plan, $"--secrets {_directory}/secrets");
        }

        output.WriteLine(text);
        Assert.Equal(0, code);
        string[] expected = [$"= {first}|{second}", "= 600", $"= {second}|", "= 600"];
        Assert.Equal([.. expected, .. expected], text.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("= ", StringComparison.Ordinal)));
    }

    [Fact]
    public void Names_read_in_an_image_never_run()
    {
        var image = new LinuxImageInfo
        {
            Kind = LinuxImageKind.Casper, Family = LinuxFamily.Debian, Layers = [new LinuxLayer("minimal", 2048, 4096)],
            Variants = [new LinuxVariant { Id = "Poste d'essai $(touch /tmp/ntlike-danger)`id`;x", Name = "Poste $(id)", Layers = ["minimal"] }],
        };
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        preset.Linux.Packages.Remove.Add("snapd");
        var plan = new PlanBuilder().Build(preset, new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = image });

        var script = new BashScriptExporter().Export(plan, "x.sh");

        Assert.All(plan.Steps.SelectMany(s => s.Actions).OfType<LinuxScriptAction>(), a => Assert.DoesNotContain("$(touch", a.Script.Text(), StringComparison.Ordinal));
        Assert.DoesNotContain("$(touch", script, StringComparison.Ordinal);
        Assert.Contains("Poste-d-essai---touch", script, StringComparison.Ordinal);
        if (LinuxMachine.IsUsable)
        {
            File.WriteAllText(_directory + "/x.sh", script);
            Assert.Equal((0, string.Empty), LinuxMachine.Run($"bash -n {_directory}/x.sh"));
        }
    }

    [Theory]
    [InlineData("a b")]
    [InlineData("../x")]
    [InlineData("-x")]
    [InlineData("$(id)")]
    [InlineData("x\n")]
    [InlineData("")]
    public void A_step_name_enters_a_script_as_it_is(string name) => Assert.Throws<ArgumentException>(() => new LinuxScript { Name = name, Body = "true" });

    private static LinuxScript Host(string name, string body) => new() { Name = name, Place = LinuxPlace.Host, Body = body };

    private static BuildPlan Plan(IEnumerable<LinuxScript> scripts)
    {
        var plan = new BuildPlan { Title = "Essai", System = PresetSystem.Linux, PresetFile = "/x.json", Layout = new WorkspaceLayout("/travail") };
        plan.Steps.AddRange(scripts.Select(s => new PlanStep { Id = s.Name, Title = s.Name, OnFailure = FailurePolicy.Continue, Actions = [new LinuxScriptAction(s)] }));
        return plan;
    }

    private async Task<IReadOnlyList<string>> RunAsync(IReadOnlyList<LinuxScript> scripts, bool isExported)
    {
        var lines = new List<string>();
        if (isExported)
        {
            lines.AddRange(Export(Plan(scripts)).Text.Split('\n').Select(l => l.Trim()));
        }
        else
        {
            await using var session = await new PrivateLinuxHost(_directory).OpenAsync();
            foreach (var script in scripts)
            {
                lines.Add($"{script.Name} : {await session.RunAsync(script, lines.Add)}");
            }
        }

        output.WriteLine(string.Join('\n', lines));
        return lines;
    }

    /// <param name="plan">Plan exporté puis exécuté.</param>
    /// <param name="options">Options du script.</param>
    /// <param name="limit">Secondes laissées au script ; 0 : autant qu'il faut.</param>
    /// <param name="input">Ce qui est saisi au clavier, dans un terminal ; null : aucun terminal.</param>
    private (int Code, string Text) Export(BuildPlan plan, string options = "", string? input = null, int limit = 0)
    {
        File.WriteAllText(_directory + "/x.sh", new BashScriptExporter().Export(plan, "x.sh"));
        var command = (limit > 0 ? $"timeout {limit} " : string.Empty) + LinuxMachine.Isolated(_directory, $"{_directory}/x.sh --work {_directory}/travail {options}");
        return LinuxMachine.Run(input is null ? command : $"script -qefc \"{command.Replace("\"", "\\\"", StringComparison.Ordinal).Replace("$", "\\$", StringComparison.Ordinal)}\" /dev/null", input);
    }
}
