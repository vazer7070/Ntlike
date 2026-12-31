using System.Globalization;
using Ntlike.Core.Catalog;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using static Ntlike.Core.Tests.Execution.ScriptRuntime;

namespace Ntlike.Core.Tests.Execution;

/// <summary>
/// Portées et ruches résiduelles dans les scripts exportés réellement exécutés : mêmes règles que l'exécuteur natif
/// (voir <see cref="PlanExecutorScopeTests"/> et <see cref="StaleHiveTests"/>). Sans <c>pwsh</c> ou hors Unix, ces tests se
/// terminent sans vérification.
/// </summary>
public sealed class ExportedScriptScopeTests
{
    /// <summary>Deux images montées tour à tour dans une portée englobante ; <paramref name="broken"/> : action qui échoue.</summary>
    private static BuildPlan TwoImages(string order, string broken)
    {
        RunProcessAction Do(string text) => text == broken ? Sh($"echo '{text}' >> '{order}'; exit 5") : Sh($"echo '{text}' >> '{order}'");

        PlanStep Mount(int n) => TestPlans.Open(
            $"mount#{n}",
            $"image#{n}",
            [Do($"check {n}"), Do($"mount {n}"), Do($"verify {n}")],
            Do($"discard {n}"),
            Do($"cleanup {n}"));

        return TestPlans.Plan(
            TestPlans.Open("workspace", "workspace", [Do("prepare")], Do("clean workspace")),
            Mount(1),
            TestPlans.Step("work#1", Do("work 1")),
            TestPlans.Close("unmount#1", "image#1", Do("commit 1")),
            Mount(2),
            TestPlans.Step("work#2", Do("work 2")),
            TestPlans.Close("unmount#2", "image#2", Do("commit 2")),
            TestPlans.Close("finish", "workspace", Do("finish")));
    }

    [Fact]
    public void Failure_in_the_middle_of_the_opening_step_rolls_the_scope_back_once()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var order = directory.Combine("ordre.log");
        var plan = TwoImages(order, "mount 1");
        plan.Steps[1].Finally.Add(Append(order, "finally"));

        var run = Export(plan, directory);

        Assert.True(run.ExitCode == 1, run.ToString());
        Assert.Equal(["prepare", "check 1", "mount 1", "finally", "discard 1", "cleanup 1", "clean workspace"], Lines(order));
        Assert.Contains("Point de reprise conseillé : -StartAtStep 'workspace'", run.Output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Scope_without_its_required_file_is_skipped_with_a_warning(bool present)
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var order = directory.Combine("ordre.log");
        var file = directory.Combine("Winre.wim");
        if (present)
        {
            File.WriteAllText(file, "x");
        }

        var plan = TwoImages(order, "aucune");
        var mount = plan.Steps[1];
        plan.Steps[1] = new PlanStep { Id = mount.Id, Title = mount.Title, TargetLabel = "WinRE", Actions = mount.Actions, OpensScope = mount.OpensScope! with { RequiredFile = file } };

        var run = Export(plan, directory);

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Equal(
            ["prepare", .. present ? new[] { "check 1", "mount 1", "verify 1", "work 1", "commit 1" } : [], "check 2", "mount 2", "verify 2", "work 2", "commit 2", "finish"],
            Lines(order));
        Assert.Equal(!present, run.Output.Contains("AVERTISSEMENT : WinRE ignoré, fichier absent : " + file, StringComparison.Ordinal));
        Assert.Equal(!present, run.Output.Contains("[non exécutée] Fermer image#1 [unmount#1]", StringComparison.Ordinal));
    }

    [Fact]
    public void Continuing_after_a_failed_mount_undoes_it_at_once_and_skips_the_steps_of_the_image()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var order = directory.Combine("ordre.log");

        var run = Export(TwoImages(order, "mount 1"), directory, arguments: ["-ContinueOnError"]);

        Assert.True(run.ExitCode == 2, run.ToString());
        Assert.Equal(
            ["prepare", "check 1", "mount 1", "discard 1", "cleanup 1", "check 2", "mount 2", "verify 2", "work 2", "commit 2", "finish"],
            Lines(order));
        Assert.Contains("Portée « image#1 » non ouverte : 2 étapes non exécutées (work#1, unmount#1).", run.Output);
        Assert.Contains("[en échec] Ouvrir image#1 [mount#1]", run.Output);
        Assert.Contains("[non exécutée] Étape work#1 [work#1]", run.Output);
        Assert.Contains("[non exécutée] Fermer image#1 [unmount#1]", run.Output);
        Assert.Contains("[réussie] Étape work#2 [work#2]", run.Output);
        Assert.DoesNotContain("Portées encore ouvertes", run.Output);
    }

    [Fact]
    public void Continuing_after_a_failed_unmount_discards_the_image_before_the_next_one()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var order = directory.Combine("ordre.log");

        var run = Export(TwoImages(order, "commit 1"), directory, arguments: ["-ContinueOnError"]);

        Assert.True(run.ExitCode == 2, run.ToString());
        Assert.Equal(
            [
                "prepare", "check 1", "mount 1", "verify 1", "work 1", "commit 1", "discard 1", "cleanup 1",
                "check 2", "mount 2", "verify 2", "work 2", "commit 2", "finish",
            ],
            Lines(order));
        Assert.DoesNotContain("non ouverte", run.Output);
    }

    [Fact]
    public void Failed_outer_scope_skips_the_whole_scope_when_the_plan_continues()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var order = directory.Combine("ordre.log");
        var plan = TwoImages(order, "prepare");
        plan.Steps.Add(TestPlans.Step("after", Append(order, "after")));

        var run = Export(plan, directory, arguments: ["-ContinueOnError"]);

        Assert.True(run.ExitCode == 2, run.ToString());
        Assert.Equal(["prepare", "clean workspace", "after"], Lines(order));
        Assert.Contains("7 étapes non exécutées", run.Output);
    }

    [Fact]
    public void Interrupted_rollback_is_completed_without_repeating_an_action()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var order = directory.Combine("ordre.log");
        var plan = TestPlans.Plan(
            TestPlans.Open("outer", "outer", [Append(order, "outer")], Append(order, "undo-outer")),
            TestPlans.Open("inner", "inner", [Append(order, "inner"), Sh("exit 5")], Append(order, "undo-1"), Append(order, "interruption"), Append(order, "undo-3")));
        var script = new PowerShellScriptExporter().Export(plan, new ScriptExportOptions { RequireAdministrator = false, IncludeComments = false, Tools = Tools() });
        var lines = script.Split("\r\n");
        var index = Array.FindIndex(lines, l => l.Contains("echo interruption", StringComparison.Ordinal));
        Assert.True(index > 0);

        // Arrêt du script au milieu du retour arrière (comme la fermeture d'un pipeline) : seul le bloc « finally » du script s'exécute encore.
        lines[index] = "exit 9";

        var run = RunLocal(string.Join("\r\n", lines), directory);

        Assert.True(run.ExitCode != 0, run.ToString());
        Assert.Equal(["outer", "inner", "undo-1", "undo-3", "undo-outer"], Lines(order));
    }

    [Theory]
    [InlineData("aucune")]
    [InlineData("même dossier")]
    [InlineData("origine inconnue")]
    [InlineData("autre dossier")]
    [InlineData("dism tué")]
    public void Stale_hives_are_unloaded_before_the_load(string stale)
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var hives = new FakeHives(directory);
        const string mountedFile = @"\Device\HarddiskVolume3\NTLike\Mount\Install\Windows\System32\config\SOFTWARE";
        const string otherFile = @"\Device\HarddiskVolume3\Autre\Mount\Install\Windows\System32\config\SOFTWARE";
        const string dism = "{bf1a281b-ad7b-4476-ac95-f47682990ce7}C:/NTLike/Mount/Install/Windows/System32/config/SOFTWARE";
        hives.Load("NTLIKE_PE_DRIVERS", otherFile);
        switch (stale)
        {
            case "même dossier":
                hives.Load("NTLIKE_SOFTWARE", mountedFile);
                break;
            case "origine inconnue":
                hives.Load("NTLIKE_SOFTWARE", string.Empty);
                break;
            case "autre dossier":
                hives.Load("NTLIKE_SOFTWARE", otherFile);
                break;
            case "dism tué":
                hives.Load(dism, mountedFile);
                break;
        }

        var run = hives.Run(hives.Plan());

        Assert.True(run.ExitCode == 0, run.ToString());
        string[] normal = ["mount", "load NTLIKE_SOFTWARE", "apply", "unload NTLIKE_SOFTWARE", "commit"];
        Assert.Equal(
            stale switch
            {
                "aucune" => normal,
                "même dossier" => ["unload NTLIKE_SOFTWARE", .. normal],
                "dism tué" => ["unload " + dism, .. normal],
                _ => ["mount", "unload NTLIKE_SOFTWARE", .. normal[1..]],
            },
            Lines(hives.Order));
        Assert.Equal(["NTLIKE_PE_DRIVERS"], hives.Loaded);
        Assert.Contains(
            stale switch
            {
                "aucune" => "Fin de l'exécution : succès en",
                "même dossier" => $"La ruche HKLM\\NTLIKE_SOFTWARE ({mountedFile}) est restée chargée après une exécution interrompue : déchargement.",
                "origine inconnue" => "Une ruche est déjà chargée sous HKLM\\NTLIKE_SOFTWARE, reste d'une exécution interrompue : déchargement préalable.",
                "dism tué" => $"La ruche HKLM\\{dism} ({mountedFile}) est restée chargée après une exécution interrompue : déchargement.",
                _ => $"AVERTISSEMENT : La ruche d'un autre dossier de montage est déjà chargée sous HKLM\\NTLIKE_SOFTWARE ({otherFile}) : déchargement préalable.",
            },
            run.Output);
    }

    [Fact]
    public void Resuming_in_a_mounted_image_unloads_the_hives_of_the_interrupted_run()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var hives = new FakeHives(directory);
        hives.Load("NTLIKE_SOFTWARE", @"\Device\HarddiskVolume3\NTLike\Mount\Install\Windows\System32\config\SOFTWARE");
        hives.Load("NTLIKE_SYSTEM", @"\Device\HarddiskVolume3\NTLike\Mount\Install\Windows\System32\config\SYSTEM");

        var run = hives.Run(hives.Plan(), "-StartAtStep", "registry", "-ResumeInOpenScopes");

        Assert.True(run.ExitCode == 0, run.ToString());
        var order = Lines(hives.Order);
        Assert.Equal(["unload NTLIKE_SOFTWARE", "unload NTLIKE_SYSTEM"], order.Take(2).Order(StringComparer.Ordinal));
        Assert.Equal(["load NTLIKE_SOFTWARE", "apply", "unload NTLIKE_SOFTWARE", "commit"], order.Skip(2));
        Assert.Empty(hives.Loaded);
    }

    [Fact]
    public void Resuming_in_a_mounted_image_unloads_the_hives_of_a_killed_dism()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var hives = new FakeHives(directory);
        const string dism = "{bf1a281b-ad7b-4476-ac95-f47682990ce7}C:/NTLike/Mount/Install/Windows/System32/config/SOFTWARE";
        const string other = "{bf1a281b-ad7b-4476-ac95-f47682990ce7}C:/Autre/Mount/Install/Windows/System32/config/SOFTWARE";
        hives.Load(dism, @"\Device\HarddiskVolume3\NTLike\Mount\Install\Windows\System32\config\SOFTWARE");
        hives.Load(other, @"\Device\HarddiskVolume3\Autre\Mount\Install\Windows\System32\config\SOFTWARE");

        var run = hives.Run(hives.Plan(), "-StartAtStep", "registry", "-ResumeInOpenScopes");

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Equal(["unload " + dism, "load NTLIKE_SOFTWARE", "apply", "unload NTLIKE_SOFTWARE", "commit"], Lines(hives.Order));
        Assert.Equal([other.Replace('/', '!')], hives.Loaded);
    }

    [Fact]
    public void Unreadable_registry_does_not_prevent_the_load()
    {
        if (!Available())
        {
            return;
        }

        // Sans les fonctions factices : l'API du registre n'existe pas hors Windows.
        using var directory = new TempDirectory();
        var hives = new FakeHives(directory);
        var run = RunLocal(new PowerShellScriptExporter().Export(hives.Plan(), hives.Options), directory);

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Equal(["mount", "load NTLIKE_SOFTWARE", "apply", "unload NTLIKE_SOFTWARE", "commit"], Lines(hives.Order));
        var journal = File.ReadAllText(directory.Combine("journal.log"));
        Assert.Contains("[INFO  ] Ruches restées chargées : recherche impossible (", journal);
        Assert.Contains("[INFO  ] État de HKLM\\NTLIKE_SOFTWARE indéterminé (", journal);
        Assert.DoesNotContain("indéterminé", run.Output);
    }

    [Fact]
    public void Hive_file_comparison_matches_the_native_executor()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        string[] files =
        [
            @"\Device\HarddiskVolume3\NTLike\Mount\Install\Windows\System32\config\SOFTWARE",
            @"\Device\HarddiskVolume12\ntlike\MOUNT\Boot\Windows\System32\config\SYSTEM",
            @"\??\C:\NTLike\Mount\Install\Users\Default\NTUSER.DAT",
            @"C:\NTLike\Mount\WinRE\Windows\System32\config\SOFTWARE",
            @"\Device\HarddiskVolume3\Autre\Mount\Install\Windows\System32\config\SOFTWARE",
            @"\Device\HarddiskVolume3\NTLike\Mountain\config\SOFTWARE",
            @"\Device\HarddiskVolume3\NTLike\Mount",
            @"\Device\HarddiskVolume3",
            string.Empty,
        ];
        var script = EmbeddedTemplates.ReadText(PowerShellScriptExporter.PreludeTemplate).TrimStart('\uFEFF')
                     + "\r\n$script:NtlMountDirectory = 'C:\\NTLike\\Mount'\r\n"
                     + string.Join("\r\n", files.Select(f => $"Write-Output (Test-NtlHiveOfPlan -File {PowerShellCode.Literal(f)})"));

        var run = Run(script, directory, []);

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Equal(
            files.Select(f => OfflineHives.IsLoadedFrom(f, @"C:\NTLike\Mount").ToString(CultureInfo.InvariantCulture)),
            run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>reg.exe et liste des ruches factices : une ruche chargée est un fichier de <c>ruches/</c> dont le texte est son origine.</summary>
    private sealed class FakeHives
    {
        private readonly TempDirectory _directory;
        private readonly string _reg;
        private readonly string _state;

        public FakeHives(TempDirectory directory)
        {
            _directory = directory;
            _reg = directory.Combine("reg.sh");
            _state = directory.Combine("ruches");
            Directory.CreateDirectory(_state);
            File.WriteAllText(_reg, RegScript.Replace("\r\n", "\n", StringComparison.Ordinal));
            MakeExecutable(_reg);
        }

        public string Order => _directory.Combine("ordre.log");

        public IEnumerable<string> Loaded => Directory.GetFiles(_state).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal);

        public ScriptExportOptions Options => new() { RequireAdministrator = false, Tools = Tools(regPath: _reg) };

        public void Load(string name, string file) => File.WriteAllText(Path.Combine(_state, name.Replace('/', '!')), file);

        public BuildPlan Plan() => TestPlans.Plan(
            TestPlans.Open("mount", "image", [Append(Order, "mount")], Append(Order, "discard")),
            new PlanStep
            {
                Id = "registry",
                Title = "Registre",
                Actions =
                [
                    new RunProcessAction(_reg, @"load ""HKLM\NTLIKE_SOFTWARE"" ""C:\NTLike\Mount\Install\Windows\System32\config\SOFTWARE"""),
                    Append(Order, "apply"),
                ],
                Finally = [new RunProcessAction(_reg, @"unload ""HKLM\NTLIKE_SOFTWARE""")],
            },
            TestPlans.Close("unmount", "image", Append(Order, "commit")));

        public ScriptRun Run(BuildPlan plan, params string[] arguments)
        {
            var functions = $$"""
                function Test-NtlKeyExists {
                    param([string]$Key)
                    return [System.IO.File]::Exists('{{_state}}/' + $Key.Substring(5))
                }
                function Get-NtlLoadedHiveNames {
                    foreach ($path in [System.IO.Directory]::GetFiles('{{_state}}')) {
                        '\REGISTRY\MACHINE\' + [System.IO.Path]::GetFileName($path).Replace('!', '/')
                    }
                }
                function Get-NtlLoadedHiveFile {
                    param([string]$MountKey)
                    $path = '{{_state}}/' + $MountKey.Substring(5).Replace('/', '!')
                    if (-not [System.IO.File]::Exists($path)) {
                        return $null
                    }
                    return [System.IO.File]::ReadAllText($path)
                }
                """;
            var script = new PowerShellScriptExporter().Export(plan, Options);
            return RunLocal(InsertBeforePlan(script, functions), _directory, arguments);
        }

        private const string RegScript = """
            #!/bin/sh
            here="$(dirname "$0")"
            name="$(printf '%s' "$2" | sed 's/^HKLM.//')"
            printf '%s %s\n' "$1" "$name" >> "$here/ordre.log"
            hive="$here/ruches/$(printf '%s' "$name" | tr '/' '!')"
            case "$1" in
              load)
                if [ -e "$hive" ]; then echo "ERREUR : fichier utilisé par un autre processus" >&2; exit 1; fi
                printf '%s' "$3" > "$hive"
                ;;
              unload)
                if [ ! -e "$hive" ]; then echo "ERREUR : paramètre incorrect" >&2; exit 1; fi
                rm "$hive"
                ;;
            esac

            """;
    }
}
