using System.Text;
using Ntlike.Core.Linux.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Linux.Hosts;
using Xunit.Abstractions;

namespace Ntlike.Core.Tests.Linux.Execution;

/// <summary>Script exporté : contenu partout, exécution réelle sous Linux et en root.</summary>
public sealed class BashScriptExporterTests(ITestOutputHelper output) : IDisposable
{
    private const string Origin = @"D:\Atelier";

    private readonly string _directory = LinuxMachine.IsUsable ? LinuxMachine.CreateDirectory() : Directory.CreateTempSubdirectory("ntlike-export-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Secrets_are_asked_never_written()
    {
        var plan = Plan();
        var script = new BashScriptExporter().Export(plan, "essai.sh");

        Assert.DoesNotContain("s3cret", script, StringComparison.Ordinal);
        Assert.DoesNotContain("cle-privee", script, StringComparison.Ordinal);
        Assert.Contains("sudo bash essai.sh", script, StringComparison.Ordinal);
        Assert.DoesNotContain("@@", script, StringComparison.Ordinal);
        var secrets = BashScriptExporter.Secrets(plan);
        Assert.Equal(["1-acces.conf", "PASSWORD_ecrire", "PASSWORD_relire"], secrets.Keys);
        Assert.Equal("s3cret d'un autre\n", secrets["PASSWORD_relire"]);
    }

    [Fact]
    public void Windows_actions_are_refused_by_name()
    {
        var plan = Plan();
        plan.Steps[0].Actions.Add(new RunProcessAction("oscdimg.exe", "-x") { Description = "Créer l'ISO" });

        var error = Assert.Throws<NotSupportedException>(() => new BashScriptExporter().Export(plan));

        Assert.Contains("Créer l'ISO", error.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => new BashScriptExporter().Export(new BuildPlan { Layout = new WorkspaceLayout(Origin) }));
    }

    [Fact]
    public void Script_lists_its_steps_and_everything_missing_at_once()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var plan = Plan();
        plan.Steps[1].Actions.Add(new LinuxScriptAction(new LinuxScript
        {
            Name = "ailleurs", Place = LinuxPlace.Host, Body = ":", HostPaths = new Dictionary<string, string> { ["OUTPUT"] = @"D:\Images\x.iso" },
        }));
        var script = Export(plan);

        var (code, list) = Bash($"bash {script} --list");
        Assert.Equal(0, code);
        Assert.Contains("002  Écrire d'un secret", list, StringComparison.Ordinal);

        (code, var missing) = Bash($"cd {_directory} && env PATH=/usr/bin:/bin:/usr/sbin:/sbin bash {script} --work travail");
        output.WriteLine(missing);
        Assert.Equal(1, code);
        Assert.Contains("Programme absent : programme-inconnu", missing, StringComparison.Ordinal);
        Assert.Contains(@"Introuvable : D:\Fichiers\source.txt (option --map)", missing, StringComparison.Ordinal);
        Assert.Contains(@"Chemin de Windows : D:\Images\x.iso (option --map)", missing, StringComparison.Ordinal);
        Assert.Contains("Preset introuvable", missing, StringComparison.Ordinal);
        Assert.DoesNotContain("[001/", missing, StringComparison.Ordinal);
        Assert.Equal(["cache"], Directory.GetDirectories(_directory + "/travail/ntlike").Select(d => Path.GetFileName(d)!));

        Assert.Equal(64, Bash($"bash {script} --inconnu").Code);
        Assert.Equal(64, Bash($"bash {script} --map sans-valeur").Code);
    }

    [Fact]
    public void Exported_script_runs_alone()
    {
        if (!LinuxMachine.IsUsable || Bash("command -v pwsh").Code != 0)
        {
            return;
        }

        var plan = Plan();
        plan.Steps[1].Actions.RemoveAt(0);
        var script = Export(plan);
        Directory.CreateDirectory(_directory + "/secrets");
        foreach (var (name, content) in BashScriptExporter.Secrets(plan))
        {
            File.WriteAllText($"{_directory}/secrets/{name}", content);
        }

        Directory.CreateDirectory(_directory + "/fichiers");
        File.WriteAllText(_directory + "/fichiers/source.txt", "contenu");
        File.WriteAllText(_directory + "/ici.json", "{}");
        File.WriteAllText(_directory + "/ntlike", $"#!/bin/bash\nprintf '%s\\n' \"$@\" >{_directory}/appel\n");
        Bash($"chmod 755 {_directory}/ntlike");

        var (code, text) = Bash($"bash {script} --work {_directory}/travail --workspace {_directory}/sortie --secrets {_directory}/secrets "
            + $"--map 'D:\\Fichiers={_directory}/fichiers' --preset {_directory}/ici.json --ntlike {_directory}/ntlike");
        output.WriteLine(text);

        // Une étape facultative a échoué : le reste est fait, et le code le dit.
        Assert.Equal(2, code);
        Assert.DoesNotContain("s3cret", text, StringComparison.Ordinal);
        Assert.Contains("AVERTISSEMENT : étape facultative", text, StringComparison.Ordinal);
        Assert.Contains("rangement", text, StringComparison.Ordinal);
        Assert.Equal("avant BeforeBuild " + _directory + "/sortie/Output", File.ReadAllText(_directory + "/sortie/Output/avant.txt").Trim());
        Assert.Equal("s3cret d'ici\\n|contenu", File.ReadAllText(_directory + "/sortie/Output/resultat.txt"));
        Assert.Equal("s3cret d'un autre", File.ReadAllText(_directory + "/sortie/Output/autre.txt"));
        Assert.Equal("cle-privee\n", File.ReadAllText(_directory + "/sortie/Output/acces.conf"));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, OperatingSystem.IsWindows() ? default : File.GetUnixFileMode(_directory + "/sortie/Output/acces.conf"));
        Assert.Equal("é", Encoding.Unicode.GetString(File.ReadAllBytes(_directory + "/sortie/Output/seize.txt")[2..]));
        Assert.Equal("après", File.ReadAllText(_directory + "/sortie/Output/apres.txt").Trim());
        Assert.Equal(["fog", "publish", "--image", "Ubuntu 26", _directory + "/ici.json", "--yes", "--workspace", _directory + "/sortie"], File.ReadAllLines(_directory + "/appel"));
        Assert.Equal(["cache"], Directory.GetDirectories(_directory + "/travail/ntlike").Select(d => Path.GetFileName(d)!));
        Assert.DoesNotContain(_directory, File.ReadAllText("/proc/mounts"), StringComparison.Ordinal);
    }

    /// <summary>Le script lit ce que disent les outils : la langue de la personne n'y change rien.</summary>
    [Fact]
    public void Tools_answer_in_english()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var plan = new BuildPlan { Title = "Essai", System = PresetSystem.Linux, Layout = new WorkspaceLayout(Origin) };
        plan.Steps.Add(Step("Langue", new MessageAction("début")));
        var script = Export(plan);
        File.WriteAllText(script, File.ReadAllText(script).Replace("ntl_list() {", "printf 'langue : %s, %s.\\n' \"$LC_ALL\" \"$LANGUAGE\"\nntl_list() {", StringComparison.Ordinal));

        var (_, text) = Bash($"env LC_ALL=fr_FR.UTF-8 LANGUAGE=fr_FR:fr bash {script} --list 2>&1");

        Assert.Contains("langue : C.UTF-8, .", text, StringComparison.Ordinal);
    }

    /// <summary>Le noyau refuse toujours la suppression de ce fichier.</summary>
    [Fact]
    public void A_refused_deletion_is_a_warning_when_it_is_tolerated()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        (int Code, string Text) Run(bool tolerated)
        {
            var plan = new BuildPlan { Title = "Essai", System = PresetSystem.Linux, Layout = new WorkspaceLayout(Origin) };
            plan.Steps.Add(Step("Ranger", new DeletePathAction("/proc/version") { AllowFailure = tolerated }, new MessageAction("la suite")));
            return Bash($"bash {Export(plan)} --work {_directory}/travail --workspace {_directory}/sortie");
        }

        var refused = Run(tolerated: false);
        Assert.True(refused.Code != 0 && !refused.Text.Contains("la suite", StringComparison.Ordinal), refused.Text);
        var (code, text) = Run(tolerated: true);
        Assert.True(code == 0, text);
        Assert.Contains("AVERTISSEMENT : /proc/version n'a pas pu être supprimé.", text, StringComparison.Ordinal);
        Assert.Contains("la suite", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Script_for_Windows_carries_the_same_script()
    {
        var plan = Plan();
        plan.Steps[0].Actions.Add(new WriteTextFileAction(@"D:\Atelier\Output\texte.txt", "avant\n'@\naprès") { Encoding = TextFileEncoding.Utf8 });

        var script = WslScriptExporter.Export(plan, "Mon script.ps1");

        Assert.DoesNotContain("s3cret", script, StringComparison.Ordinal);
        Assert.DoesNotContain("@@", script, StringComparison.Ordinal);
        Assert.Contains("-File \"Mon script.ps1\"", script, StringComparison.Ordinal);
        Assert.Contains("$Distribution = 'NTLike'", script, StringComparison.Ordinal);
        Assert.Equal(2, script.Split("\n'@").Length);
        Assert.Equal("powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"D:\\Mes scripts\\a.ps1\" -Secrets D:\\Secrets", WslScriptExporter.Command(@"D:\Mes scripts\a.ps1", @"D:\Secrets"));
    }

    /// <summary>WSL est joué par un programme du même nom, qui lance la même commande ici.</summary>
    [Fact]
    public void Script_for_Windows_runs_in_WSL_and_returns_its_code()
    {
        if (!LinuxMachine.IsUsable || !ScriptRuntime.Available())
        {
            return;
        }

        var plan = Plan();
        plan.Steps[1].Actions.RemoveAt(0);
        plan.Steps[0].Actions.Add(new WriteTextFileAction(@"D:\Atelier\Output\texte.txt", "avant\n'@\naprès"));
        var script = _directory + "/construction.ps1";
        File.WriteAllText(script, WslScriptExporter.Export(plan), WslScriptExporter.FileEncoding);
        foreach (var folder in new[] { "secrets", "fichiers", "bin", "temp" })
        {
            Directory.CreateDirectory(_directory + "/" + folder);
        }

        foreach (var (name, content) in BashScriptExporter.Secrets(plan))
        {
            File.WriteAllText($"{_directory}/secrets/{name}", content);
        }

        File.WriteAllText(_directory + "/fichiers/source.txt", "contenu");
        File.WriteAllText(_directory + "/ici.json", "{}");
        // Windows PowerShell met une marque d'ordre des octets devant les secrets quand sa console est en UTF-8.
        File.WriteAllText(_directory + "/bin/wsl.exe", $"#!/bin/bash\nprintf '%s\\n' \"$*\" >>{_directory}/wsl.txt\n[ \"$2\" = Ubuntu ] || exit 1\n"
            + "case \"$*\" in *'--secrets -'*) shift 5; { printf '\\xEF\\xBB\\xBF'; cat; } | \"$@\"; exit ;; esac\nshift 5\nexec \"$@\"\n");
        File.WriteAllText(_directory + "/ntlike.exe", $"#!/bin/bash\nprintf '%s\\n' \"$@\" >{_directory}/appel\n");
        Bash($"chmod 755 {_directory}/bin/* {_directory}/ntlike.exe");
        var start = $"cd {_directory} && env TMPDIR={_directory}/temp PATH={_directory}/bin:$PATH {ScriptRuntime.Pwsh} -NoProfile -File construction.ps1";

        // Le programme et le preset sont cherchés avant tout le reste ; rien n'est construit s'ils manquent.
        var (code, absent) = Bash(start);
        Assert.Equal(1, code);
        Assert.Contains("Programme absent : ntlike (option -Ntlike)", absent.ReplaceLineEndings(" "), StringComparison.Ordinal);
        (code, absent) = Bash(start + $" -Ntlike {_directory}/ntlike.exe");
        Assert.Equal(1, code);
        Assert.Contains(@"Preset introuvable : D:\Presets\essai.ntlike.json (option -Preset)", absent.ReplaceLineEndings(" "), StringComparison.Ordinal);
        (code, absent) = Bash(start + $" -Ntlike {_directory}/ntlike.exe -Preset ici.json");
        Assert.Equal(1, code);
        Assert.Contains("Distribution WSL absente ou en panne", absent.ReplaceLineEndings(" "), StringComparison.Ordinal);

        (code, var list) = Bash(start + " -Distribution Ubuntu -List");
        Assert.Equal(0, code);
        Assert.Contains("002  Écrire d'un secret", list, StringComparison.Ordinal);

        (code, var text) = Bash(start + $" -Distribution Ubuntu -Work {_directory}/travail -Workspace sortie -Secrets secrets -Preset ici.json -Ntlike {_directory}/ntlike.exe -Map 'D:\\Fichiers=fichiers|D:\\Autres=/srv'");
        output.WriteLine(text);
        Assert.Equal(2, code);
        Assert.Equal("s3cret d'ici\\n|contenu", File.ReadAllText(_directory + "/sortie/Output/resultat.txt"));
        Assert.Equal("avant\n'@\naprès", File.ReadAllText(_directory + "/sortie/Output/texte.txt"));
        Assert.Equal(["fog", "publish", "--image", "Ubuntu 26", _directory + "/ici.json", "--yes", "--workspace", _directory + "/sortie"], File.ReadAllLines(_directory + "/appel"));
        Assert.Contains("--distribution Ubuntu --user root --exec /bin/bash " + _directory + "/temp/ntlike-", File.ReadAllText(_directory + "/wsl.txt"), StringComparison.Ordinal);
        Assert.Empty(Directory.GetDirectories(_directory + "/temp", "ntlike-*"));

        // Le script enregistré avec des fins de ligne de Windows marche encore.
        File.WriteAllText(script, File.ReadAllText(script).ReplaceLineEndings("\r\n"), WslScriptExporter.FileEncoding);
        (code, list) = Bash(start + " -Distribution Ubuntu -List");
        Assert.Equal(0, code);
        Assert.Contains("002  Écrire d'un secret", list, StringComparison.Ordinal);
    }

    private static (int Code, string Text) Bash(string command) => LinuxMachine.Run(command);

    private string Export(BuildPlan plan)
    {
        var script = _directory + "/construction.sh";
        File.WriteAllText(script, new BashScriptExporter().Export(plan, "construction.sh"));
        var (code, text) = Bash($"bash -n {script}");
        Assert.True(code == 0, text);
        return script;
    }

    /// <summary>Plan complet : commandes libres du moteur, étapes de la machine, fichiers, publication.</summary>
    private static BuildPlan Plan()
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        preset.Commands.Add(new()
        {
            Name = "Avant",
            Stage = BuildStage.BeforeBuild,
            Content = "New-Item -ItemType Directory -Force \"$env:NTLIKE_OUTPUT\" | Out-Null\n\"avant $env:NTLIKE_STAGE {output}\" | Set-Content '{output}/avant.txt'",
        });
        preset.Commands.Add(new() { Name = "Après", Stage = BuildStage.AfterBuild, Content = "'après' | Set-Content \"$env:NTLIKE_OUTPUT/apres.txt\"" });
        var built = new PlanBuilder().Build(preset, new BuildRequest
        {
            SourcePath = @"D:\ISO\x.iso",
            WorkspaceRoot = Origin,
            PresetFile = @"D:\Presets\essai.ntlike.json",
            LinuxImage = new LinuxImageInfo { Kind = LinuxImageKind.Casper, Family = LinuxFamily.Debian, Layers = [new LinuxLayer("minimal", 2048, 4096)] },
        });
        var commands = built.Steps.Where(s => s.Phase == PlanPhase.Commands).ToList();
        Assert.Equal(2, commands.Count);
        var results = built.Layout.OutputDirectory;
        var plan = new BuildPlan { Title = "Essai\nsur deux lignes", System = PresetSystem.Linux, PresetFile = built.PresetFile, Layout = built.Layout };
        plan.Steps.AddRange([
            commands[0],
            Step("Écrire d'un secret",
                new OpenLinuxSessionAction { Tools = ["programme-inconnu"] },
                new LinuxScriptAction(new LinuxScript
                {
                    Name = "ecrire",
                    Place = LinuxPlace.Host,
                    Body = "printf '%s|' \"$PASSWORD\" >\"$OUTPUT\"\ncat -- \"$NTL_DIR/inputs/source\" >>\"$OUTPUT\"\nntl_progress 50",
                    Inputs = [new LinuxInput("source", @"D:\Fichiers\source.txt")],
                    HostPaths = new Dictionary<string, string> { ["OUTPUT"] = results + @"\resultat.txt" },
                    Secrets = new Dictionary<string, string> { ["PASSWORD"] = "s3cret d'ici\\n" },
                })),
            Step("Relire",
                new LinuxScriptAction(new LinuxScript
                {
                    Name = "relire",
                    Place = LinuxPlace.Host,
                    Body = "printf '%s' \"$PASSWORD\" >\"$OUTPUT\"",
                    HostPaths = new Dictionary<string, string> { ["OUTPUT"] = results + @"\autre.txt" },
                    Secrets = new Dictionary<string, string> { ["PASSWORD"] = "s3cret d'un autre\n" },
                }),
                new WriteTextFileAction(results + @"\acces.conf", "cle-privee\n") { Sensitive = true },
                new WriteTextFileAction(results + @"\seize.txt", "é") { Encoding = TextFileEncoding.Utf16LeBom }),
            Step("Facultatif", FailurePolicy.Continue, [new MessageAction("rangement")],
                new LinuxScriptAction(new LinuxScript { Name = "facultatif", Place = LinuxPlace.Host, Body = "ntl_warn 'étape facultative'\nfalse" })),
            Step("Publier", new PublishAction()),
            commands[1],
            Step("Fermer", new CloseLinuxSessionAction()),
        ]);
        return plan;
    }

    private static PlanStep Step(string title, params PlanAction[] actions) => Step(title, FailurePolicy.Abort, [], actions);

    private static PlanStep Step(string title, FailurePolicy policy, List<PlanAction> cleanup, params PlanAction[] actions) =>
        new() { Id = "essai:" + title, Title = title, OnFailure = policy, Actions = [.. actions], Finally = cleanup };

    private sealed record PublishAction : HostedAction
    {
        public override string Summary => "Publier";

        public override string? Command => "fog publish";

        public override string? CommandOptions => "--image \"Ubuntu 26\"";

        public override IReadOnlyList<string> Details => [];

        public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
