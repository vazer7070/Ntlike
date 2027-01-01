using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Deployment.Disks;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.PostSetup.PostSetupTestHelpers;

namespace Ntlike.Core.Tests.PostSetup;

/// <summary>
/// Déclencheurs de la phase système : ce que la construction écrit pour chaque choix, l'attente de la fin de l'installation,
/// l'exclusivité des déclencheurs et le tableau des coupures de <c>docs/dev/modules/g-postsetup.md</c>.
/// </summary>
public class PostSetupLaunchTests
{
    private const string Service = @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\NTLikeLaunch";

    private const string Setup = @"HKLM\NTLIKE_SYSTEM\Setup\FirstBoot\";

    /// <summary>Faux installateur : ajoute son nom à calls.txt.</summary>
    private const string Record = "[System.IO.File]::AppendAllText((Join-Path $env:ProgramData 'calls.txt'), (Split-Path -Leaf $PSCommandPath) + \"`n\")\r\n";

    /// <summary>« Cut » arrête le poste une seule fois à cet endroit : ni bloc finally, ni journal, comme une coupure de courant.</summary>
    private const string Cut = """
        function Cut {
            param([string]$Name)
            $path = Join-Path $TestRoot ('cut-' + $Name)
            if ([System.IO.File]::Exists($path)) { return }
            [System.IO.File]::WriteAllText($path, 'x')
            [Environment]::Exit(99)
        }

        """;

    // ----- Construction -----

    [Theory]
    [InlineData(PostSetupLaunch.Automatic, true, null, "PostOobe", true)]
    [InlineData(PostSetupLaunch.SetupComplete, true, null, null, false)]
    [InlineData(PostSetupLaunch.AfterOobe, false, null, "PostOobe", true)]
    [InlineData(PostSetupLaunch.BeforeOobe, false, "PreOobe", null, true)]
    [InlineData(PostSetupLaunch.FirstLogon, false, null, null, true)]
    public void Apply_WritesTheTriggersOfTheChoiceAndRemovesTheOthers(PostSetupLaunch launch, bool setupComplete, string? pre, string? post, bool startup)
    {
        var steps = Apply(Context(Simple(launch)));

        Assert.Equal(setupComplete, steps.ActionsOf<WriteTextFileAction>().Any(a => a.Path == SetupCompletePath));
        Assert.Equal(launch != PostSetupLaunch.SetupComplete, steps.ActionsOf<WriteTextFileAction>().Any(a => a.Path == Scripts + @"\Launch.cmd"));
        Assert.Equal(launch != PostSetupLaunch.SetupComplete, steps.ActionsOf<WriteTextFileAction>().Any(a => a.Path == Scripts + @"\Launch.xml"));
        var step = Assert.Single(steps, s => s.Id.EndsWith("postsetup.launch:001", StringComparison.Ordinal) || s.Id.Contains("postsetup.launch", StringComparison.Ordinal));
        Assert.Contains(PostSetupTriggers.Label(launch), step.Title);
        Assert.Single(step.Finally);
        var operations = step.Actions.OfType<ApplyRegistryAction>().Single().Operations;

        // Une construction précédente de la même image a pu faire un autre choix : tout est d'abord effacé.
        Assert.Equal(
            [(RegistryOperationKind.DeleteKey, Service, null), (RegistryOperationKind.DeleteValue, Setup + "PreOobe", "NTLike"), (RegistryOperationKind.DeleteValue, Setup + "PostOobe", "NTLike")],
            operations.Take(3).Select(o => (o.Kind, o.Key, o.Name)));
        var set = operations.Skip(3).ToList();
        Assert.All(set, o => Assert.Equal(RegistryOperationKind.SetValue, o.Kind));
        Assert.Equal(pre, FirstBoot("PreOobe"));
        Assert.Equal(post, FirstBoot("PostOobe"));
        var service = set.Where(o => o.Key == Service).ToDictionary(o => o.Name!, o => o.Data);
        Assert.Equal(startup, service.Count > 0);
        if (startup)
        {
            Assert.Equal(@"%SystemRoot%\System32\cmd.exe /d /q /c %SystemRoot%\Setup\NTLike\Scripts\Launch.cmd Service", service["ImagePath"]);
            Assert.Equal(("2", "16", "0", "LocalSystem", "Schedule"), (service["Start"], service["Type"], service["ErrorControl"], service["ObjectName"], service["DependOnService"]));
        }

        // Un code différent de 0 arrête l'installation de Windows : « exit /b 0 » termine toujours la ligne.
        string? FirstBoot(string trigger)
        {
            var value = set.SingleOrDefault(o => o.Key == Setup + trigger);
            if (value is not null)
            {
                Assert.Equal("NTLike", value.Name);
                Assert.Equal($@"cmd.exe /d /c %SystemRoot%\Setup\NTLike\Scripts\Launch.cmd {trigger} & exit /b 0", value.Data);
            }

            return value is null ? null : trigger;
        }
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public void BeforeOobe_AlsoUsesTheAnswerFileOfNtlike(bool embedded, bool onMedia, bool expected)
    {
        var preset = Simple(PostSetupLaunch.BeforeOobe);
        (preset.Unattend.Enabled, preset.Unattend.EmbedInImage, preset.Unattend.WriteToMedia) = (true, embedded, onMedia);
        var context = Context(preset);

        Apply(context);

        Assert.Equal(expected ? 1 : 0, context.Contributions.SpecializeCommands.Count);
        Assert.Equal(expected, PostSetupPlanner.Preview(Context(preset)).Launchers.HasFlag(PostSetupLaunchers.Specialize));
        Assert.All(context.Contributions.SpecializeCommands, c =>
        {
            Assert.Equal(@"cmd.exe /d /c %SystemRoot%\Setup\NTLike\Scripts\Launch.cmd Specialize", c.CommandLine);
            Assert.InRange(c.CommandLine.Length, 1, 259);
        });

        preset.PostSetup.Launch = PostSetupLaunch.Automatic;
        var automatic = Context(preset);
        Apply(automatic);
        Assert.Empty(automatic.Contributions.SpecializeCommands);
    }

    [Fact]
    public void LaunchScript_AlwaysSucceedsAndCleansUpWithoutPostSetup()
    {
        var content = Preview(Simple(PostSetupLaunch.Automatic)).FileContent("Launch.cmd");

        ScriptChecks.AssertBatchFile(content);
        var lines = content.Split("\r\n");
        Assert.All(lines.Where(l => l.Contains("exit", StringComparison.Ordinal) && !l.StartsWith("rem ", StringComparison.Ordinal)), l => Assert.EndsWith("exit /b 0", l, StringComparison.Ordinal));

        // PostSetup.ps1 peut supprimer Launch.cmd : cmd.exe ne doit plus rien y lire ensuite.
        Assert.Contains(lines, l => l.EndsWith("-File \"%NTL_SCRIPTS%\\PostSetup.ps1\" -Trigger %NTL_TRIGGER% >>\"%NTL_LOGDIR%\\PostSetup.console-%NTL_TRIGGER%.log\" 2>&1 & exit /b 0", StringComparison.Ordinal));
        var clean = content[IndexOf(content, ":ntl_clean")..];
        Assert.Contains(@"HKLM\SYSTEM\Setup\FirstBoot\PreOobe"" /v NTLike /f", clean);
        Assert.Contains(@"HKLM\SYSTEM\Setup\FirstBoot\PostOobe"" /v NTLike /f", clean);
        Assert.Contains(@"delete ""HKLM\SYSTEM\CurrentControlSet\Services\NTLikeLaunch"" /f", clean);
        Assert.Contains(@"/delete /tn ""\NTLike\PostSetupLaunch"" /f", clean);
        Assert.Contains(@"del /f /q ""%SystemRoot%\Setup\NTLike\State\PostSetup.restart-owed""", clean);

        // Le service ne s'efface qu'une fois la tâche créée ; « || » voit aussi un journal occupé, qui ne change pas ERRORLEVEL.
        var create = Assert.Single(lines, l => l.Contains("/create /tn", StringComparison.Ordinal));
        Assert.EndsWith(" 2>&1 || goto ntl_direct", create, StringComparison.Ordinal);
        Assert.True(IndexOf(content, create) < IndexOf(content, "\\Services\\NTLikeLaunch"));
    }

    /// <summary>
    /// cmd.exe refuse d'écrire dans un fichier qu'un autre tient ouvert, et saute alors la commande : la tâche garde le journal de sa
    /// console pendant toute l'attente. Chaque déclencheur a donc le sien.
    /// </summary>
    [Fact]
    public void Triggers_NeverShareTheLogOfTheirConsole()
    {
        var preview = Preview(Simple(PostSetupLaunch.Automatic));
        string Log(string file, string start) => Regex.Match(preview.FileContent(file), "(?m)^" + Regex.Escape(start) + ".* >>\"([^\"]+)\" 2>&1").Groups[1].Value;
        var started = Log("Launch.cmd", "\"%NTL_PS%\"");
        var logs = new[] { "Specialize", "PreOobe", "PostOobe", "Startup" }.Select(t => started.Replace("%NTL_TRIGGER%", t, StringComparison.Ordinal)).Append(Log("SetupComplete.cmd", "\"%NTL_PS%\"")).ToList();

        Assert.Equal(5, logs.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(logs, l => Assert.EndsWith(".log", l, StringComparison.Ordinal));
        // Sans la tâche, le service attend lui-même : même journal qu'elle.
        Assert.Equal(logs[3], Log("Launch.cmd", "start \"\" /b \"%NTL_PS%\""));
    }

    /// <summary>Les mêmes scripts, joués par cmd.exe : la tâche attend encore quand Windows lance les deux autres.</summary>
    [CmdFact]
    public async Task Triggers_StartWhileTheTaskIsStillWaiting()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-declencheurs-");
        try
        {
            var scripts = Directory.CreateDirectory(Path.Combine(folder.FullName, "Setup", "NTLike", "Scripts")).FullName;
            var preview = Preview(Simple(PostSetupLaunch.Automatic));
            foreach (var name in new[] { "Launch.cmd", "SetupComplete.cmd" })
            {
                // Seul PowerShell est remplacé ; la redirection reste celle de NTLike.
                var content = Regex.Replace(preview.FileContent(name), "\"%NTL_PS%\" .*?-File \"([^\"]+)\\\\PostSetup\\.ps1\"", "call \"$1\\essai.cmd\"");
                File.WriteAllText(Path.Combine(scripts, name), content.Replace("%SystemRoot%", WindowsPrograms.PathOf(folder.FullName), StringComparison.Ordinal), Encoding.ASCII);
            }

            File.WriteAllText(Path.Combine(scripts, "PostSetup.ps1"), string.Empty);
            File.WriteAllText(
                Path.Combine(scripts, "essai.cmd"),
                string.Join("\r\n", "@echo off", "echo x >\"%~dp0vu%2.txt\"", "if not \"%2\"==\"Startup\" exit /b 0", "for /l %%i in (1,1,40) do if not exist \"%~dp0fin.txt\" ping -n 2 127.0.0.1 >nul", "echo x >\"%~dp0attente.txt\"", "exit /b 0", string.Empty),
                Encoding.ASCII);
            bool Seen(string name) => File.Exists(Path.Combine(scripts, name + ".txt"));
            (int Code, string Output) Launch(string name, params string[] arguments) => WindowsPrograms.Run(WindowsPrograms.Cmd!, ["/d", "/c", WindowsPrograms.PathOf(Path.Combine(scripts, name)), .. arguments]);

            var task = Task.Run(() => Launch("Launch.cmd", "Startup"));
            for (var i = 0; i < 300 && !Seen("vuStartup") && !task.IsCompleted; i++)
            {
                await Task.Delay(200);
            }

            Assert.True(Seen("vuStartup"));
            var oobe = Launch("Launch.cmd", "PostOobe");
            var complete = Launch("SetupComplete.cmd");
            var waiting = !Seen("attente");
            File.WriteAllText(Path.Combine(scripts, "fin.txt"), "x");

            Assert.Equal((0, 0, 0), (oobe.Code, complete.Code, (await task).Code));
            Assert.True(waiting);
            Assert.True(Seen("vuPostOobe"), oobe.Output);
            Assert.True(Seen("vu"), complete.Output);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void LaunchTask_RunsAsSystemAtStartupWithoutLimit()
    {
        var file = Assert.Single(Preview(Simple(PostSetupLaunch.AfterOobe)).Files, f => f.FileName == "Launch.xml");
        var task = XDocument.Parse(file.Content);
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        string Value(string name) => task.Descendants(ns + name).Single().Value;

        // schtasks /xml refuse un fichier dont l'encodage n'est pas celui de l'en-tête.
        Assert.Equal(TextFileEncoding.Utf16LeBom, file.Encoding);
        Assert.Contains("encoding=\"UTF-16\"", file.Content);
        Assert.Equal(("S-1-5-18", "IgnoreNew", "PT0S", "false"), (Value("UserId"), Value("MultipleInstancesPolicy"), Value("ExecutionTimeLimit"), Value("DisallowStartIfOnBatteries")));
        Assert.Single(task.Descendants(ns + "BootTrigger"));
        Assert.Single(task.Descendants(ns + "RegistrationTrigger"));
        Assert.EndsWith(@"Launch.cmd Startup", Value("Arguments"), StringComparison.Ordinal);
    }

    [Fact]
    public void SetupComplete_OfTheImageComesBackWhenItIsNoLongerUsed()
    {
        var script = PostSetupPlanner.RestoreSetupCompleteScript("DOSSIER");
        ScriptChecks.AssertPowerShell51(script);
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var folder = Directory.CreateTempSubdirectory("ntlike-setupcomplete-");
        try
        {
            var current = Path.Combine(folder.FullName, "SetupComplete.cmd");
            var original = Path.Combine(folder.FullName, "SetupComplete.oem.cmd");
            void Restore() => Assert.Equal(0, PowerShellRunner.Run(script.Replace("'DOSSIER'", PowerShellLiteral.Quote(folder.FullName), StringComparison.Ordinal)).ExitCode);

            File.WriteAllText(current, "rem NTLIKE-SETUPCOMPLETE");
            File.WriteAllText(original, "echo constructeur");
            Restore();
            Assert.Equal("echo constructeur", File.ReadAllText(current));
            Assert.False(File.Exists(original));

            Restore();
            Assert.Equal("echo constructeur", File.ReadAllText(current));

            File.WriteAllText(current, "rem NTLIKE-SETUPCOMPLETE");
            Restore();
            Assert.False(File.Exists(current));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // ----- Attente -----

    /// <summary>
    /// Chaque ligne de la chronologie dure cinq secondes : S = installation, O = OOBE, W = windeploy encore présent, C = terminé,
    /// U = terminé avec une session ouverte, R = terminé avec une session à distance (Bureau à distance) et personne devant l'écran,
    /// o = OOBE avec une session ouverte ; la dernière dure sans fin.
    /// </summary>
    [Theory]
    [InlineData("SSOOCC", PostSetupLaunch.Automatic, 6, false)]
    [InlineData("SCOCC", PostSetupLaunch.Automatic, 5, false)]
    [InlineData("OWWCC", PostSetupLaunch.AfterOobe, 5, false)]
    [InlineData("CC", PostSetupLaunch.BeforeOobe, 2, false)]
    [InlineData("OCCCCU", PostSetupLaunch.FirstLogon, 6, false)]
    [InlineData("OCCCCR", PostSetupLaunch.FirstLogon, 6, false)]
    [InlineData("O", PostSetupLaunch.Automatic, null, false)]
    [InlineData("OC", PostSetupLaunch.FirstLogon, null, false)]
    [InlineData("o", PostSetupLaunch.Automatic, 121, true)]
    public void Startup_WaitsForTheEndOfTheInstallation(string timeline, PostSetupLaunch launch, int? expectedTurns, bool warning)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(Simple(launch), doubles: Timeline(timeline));
        sandbox.RegisterLaunch();

        var run = sandbox.Run(trigger: "Startup");

        var log = File.ReadAllText(Path.Combine(sandbox.Logs, "Launch.log"));
        if (expectedTurns is null)
        {
            // Trois cents tours, soit vingt-cinq minutes : la tâche attend toujours, et rien n'a été fait.
            Assert.Equal(42, run.ExitCode);
            Assert.Empty(Calls(sandbox));
            Assert.Equal(["task", "firstboot"], sandbox.Launchers);
            Assert.InRange(log.Split("Attente").Length - 1, 1, 3);
            return;
        }

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        Assert.Equal(["un.ps1"], Calls(sandbox));
        Assert.Equal((expectedTurns.Value - 1).ToString(System.Globalization.CultureInfo.InvariantCulture), File.ReadAllText(Path.Combine(sandbox.Root, "turns")));
        Assert.Equal(warning, log.Contains("alors qu'une session est ouverte", StringComparison.Ordinal));
        Assert.Contains("Déclencheur : Startup.", sandbox.Log());
    }

    /// <summary>La fonction qui interroge les services de session se compile ; hors de Windows, ils n'existent pas et la console répond.</summary>
    [Fact]
    public void SessionUsers_AreReadFromTheSessionServices()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var template = Ntlike.Core.Catalog.EmbeddedTemplates.ReadText("PostSetup/Launch.ps1").ReplaceLineEndings("\n");
        var start = template.IndexOf("function Get-NtlikeSessionUser {", StringComparison.Ordinal);
        var end = template.IndexOf("function Wait-NtlikeSetupEnd {", StringComparison.Ordinal);
        var folder = Directory.CreateTempSubdirectory("ntlike-tests-");
        try
        {
            var script = Path.Combine(folder.FullName, "essai.ps1");
            File.WriteAllText(script, template[start..end] + """
                function Get-NtlikeConsoleUser { return 'PC-01\Testeur' }
                $answer = [string](Test-NtlikeRealUser)
                Write-Output ('type=' + [bool]('NtlikeSessions' -as [type]))
                Write-Output ('session=' + $answer)
                """, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            var run = PowerShellRunner.RunFile(script, new Dictionary<string, string>(), resume: false);

            Assert.Contains("type=True", run.StandardOutput);
            Assert.Matches(OperatingSystem.IsWindows() ? "session=(True|False)" : "session=True", run.StandardOutput);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Startup_LeavesAuditModeAlone()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(Simple(PostSetupLaunch.Automatic));
        sandbox.RegisterLaunch();
        sandbox.SetSetup("ImageState", "IMAGE_STATE_SPECIALIZE_RESEAL_TO_AUDIT");

        Assert.Equal(0, sandbox.Run(trigger: "Startup").ExitCode);

        Assert.Empty(Calls(sandbox));
        Assert.Equal(["task", "firstboot"], sandbox.Launchers);

        sandbox.SetSetup("ImageState", "IMAGE_STATE_COMPLETE");
        Assert.Equal(0, sandbox.Run(trigger: "Startup").ExitCode);
        Assert.Equal(["un.ps1"], Calls(sandbox));
    }

    // ----- Exclusivité -----

    [Theory]
    [InlineData("SetupComplete", "PostOobe", "Startup")]
    [InlineData("PostOobe", "SetupComplete", "Startup")]
    [InlineData("Startup", "PostOobe", "SetupComplete")]
    public void Triggers_OneAfterTheOther_RunThePhaseOnce(params string[] triggers)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var preset = Simple(PostSetupLaunch.Automatic);
        preset.PostSetup.DeletePayloadWhenDone = false;
        using var sandbox = Create(preset);
        sandbox.RegisterLaunch();

        var runs = triggers.Select(t => sandbox.Run(trigger: t)).ToList();

        Assert.All(runs, r => Assert.True(r.ExitCode is 0 or 3, r.StandardOutput + r.StandardError));
        Assert.Equal(["un.ps1"], Calls(sandbox));
        Assert.Empty(sandbox.Launchers);
        Assert.False(sandbox.ResumeRegistered());
        var logs = string.Join('\n', sandbox.AllLogs());

        // Le journal nomme un seul déclencheur, celui qui a fait la phase ; un autre qui part dit seulement qu'il n'a rien fait.
        Assert.Equal([triggers[0]], Regex.Matches(sandbox.Log(), @"Déclencheur : (\w+)\.").Select(m => m.Groups[1].Value));
        Assert.Contains($"La phase système est déjà terminée : rien à faire. Déclencheur {triggers.First(t => t is not "Startup" && t != triggers[0])}.", logs);
    }

    [Fact]
    public async Task Triggers_AtTheSameTime_RunThePhaseOnce()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var preset = Simple(PostSetupLaunch.Automatic);
        preset.PostSetup.DeletePayloadWhenDone = false;
        using var sandbox = Create(preset, "Start-Sleep -Seconds 3\r\n" + Record);
        sandbox.RegisterLaunch();

        await Task.WhenAll(new[] { "SetupComplete", "PostOobe", "Startup" }.Select(t => Task.Run(() => sandbox.Run(trigger: t))));

        Assert.Equal(["un.ps1"], Calls(sandbox));
        Assert.Single(Regex.Matches(sandbox.Log(), @"Déclencheur : (\w+)\."));
        Assert.Empty(sandbox.Launchers);
    }

    /// <summary>
    /// PostOobe a commencé la phase et demandé un redémarrage : pendant les trente secondes qui le précèdent, SetupComplete.cmd suit, ou
    /// la tâche voit la fin de l'OOBE. Le second déclencheur laisse la suite à la reprise, avec ses secrets.
    /// </summary>
    [Theory]
    [InlineData("SetupComplete")]
    [InlineData("Startup")]
    public void Triggers_BeforeTheRestartOfAnother_LeaveTheRestAndItsSecrets(string second)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var preset = Simple(PostSetupLaunch.Automatic);
        preset.PostSetup.Software[0].RestartAfter = RestartBehavior.Always;
        preset.PostSetup.Scripts.Add(new ScriptItem { Name = "Deux", Content = "param([string]$Cle)\r\n" + Record.Replace("(Split-Path -Leaf $PSCommandPath)", "$Cle", StringComparison.Ordinal), SecretArguments = SecretValue.FromPlain("Cle-de-deux") });
        using var sandbox = Create(preset, doubles: """
            function Get-NtlikeUptime { if (Test-Path -LiteralPath (Join-Path $TestRoot 'redemarre')) { return 5000 }; return [Environment]::TickCount }
            function Start-NtlikePause { param([int]$Seconds) }
            """);
        sandbox.RegisterLaunch();
        sandbox.Run(trigger: "PostOobe");
        Assert.Equal((1, true), (sandbox.Restarts, sandbox.ResumeRegistered()));

        sandbox.Run(trigger: second);

        Assert.Contains("Redémarrage en cours", sandbox.Log());
        Assert.Equal(["un.ps1"], Calls(sandbox));
        Assert.True(Directory.Exists(sandbox.Payload("Scripts", "Secrets")));
        Assert.Equal(["PostOobe"], Regex.Matches(sandbox.Log(), @"Déclencheur : (\w+)\.").Select(m => m.Groups[1].Value));
        Assert.Equal((1, true), (sandbox.Restarts, sandbox.ResumeRegistered()));

        File.WriteAllText(Path.Combine(sandbox.Root, "redemarre"), "x");
        var end = sandbox.Run(resume: true);

        Assert.True(end.ExitCode == 0, end.StandardOutput + end.StandardError);
        Assert.Equal(["un.ps1", "Cle-de-deux"], Calls(sandbox));
        Assert.False(Directory.Exists(sandbox.Payload("Scripts", "Secrets")));
    }

    /// <summary>SetupComplete.cmd d'origine : avant tout le reste, une seule fois malgré un redémarrage, et son échec n'arrête rien.</summary>
    [Fact]
    public void OriginalSetupComplete_RunsOnceBeforeEverything()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var preset = Simple(PostSetupLaunch.Automatic);
        preset.PostSetup.Software[0].RestartAfter = RestartBehavior.Always;
        using var sandbox = Create(preset, doubles: """
            $system = $env:SystemRoot
            $env:SystemRoot = Join-Path $TestRoot 'windows'
            $process = ${function:Invoke-NtlikeProcess}
            function Invoke-NtlikeProcess {
                param([string]$FilePath, [string]$ArgumentList, [string]$WorkingDirectory, $SuccessExitCodes, $RetryExitCodes, $TimeoutMinutes, [switch]$NoThrow)
                if ($FilePath -notlike '*cmd.exe') {
                    # Windows PowerShell 5.1 ne démarre pas avec une fausse racine de Windows.
                    if ($system) { $env:SystemRoot = $system }
                    try { return (& $process @PSBoundParameters) } finally { $env:SystemRoot = Join-Path $TestRoot 'windows' }
                }
                [System.IO.File]::AppendAllText((Join-Path $env:ProgramData 'calls.txt'), $ArgumentList.Substring(0, 8) + (Split-Path -Leaf $ArgumentList.Trim('"')) + "`n")
                return 7
            }
            """);
        sandbox.Computer(@"windows\Setup\Scripts\SetupComplete.oem.cmd", "exit 7");

        var runs = sandbox.RunWithRestarts();

        Assert.Equal(2, runs.Count);
        Assert.True(runs[^1].ExitCode == 0, runs[^1].StandardOutput + runs[^1].StandardError);
        Assert.Equal(["/d /c \"\"SetupComplete.oem.cmd", "un.ps1"], Calls(sandbox));
        Assert.Contains("SetupComplete.oem.cmd a renvoyé le code 7.", sandbox.Log());
        Assert.Equal("SetupComplete.cmd d'origine", sandbox.Steps()[0].Name);
    }

    // ----- Coupures -----

    /// <summary>
    /// Une ligne du tableau des coupures par cas : l'ordinateur s'éteint à cet endroit, redémarre, et tout ce qui est enregistré
    /// au démarrage est lancé. Chaque élément est exécuté une fois, et ni tâche, ni déclencheur, ni script du preset ne restent.
    /// </summary>
    [Theory]
    [InlineData("attente", "function Start-NtlikePause { param([int]$Seconds) Cut 'x' }")]
    [InlineData("avant-reprise", "$save = ${function:Register-NtlikeResume}; function Register-NtlikeResume { Cut 'x'; & $save }")]
    [InlineData("reprise-armee", "$remove = ${function:Remove-NtlikeLaunchTask}; function Remove-NtlikeLaunchTask { Cut 'x'; & $remove }")]
    [InlineData("entre-etapes", "$save = ${function:Save-NtlikeProgress}; function Save-NtlikeProgress { param([int]$Running = 0, [int]$Tries = 1) & $save -Running $Running -Tries $Tries; if ($script:NtlikeDoneSteps.Count -eq 1) { Cut 'x' } }")]
    [InlineData("fin-notee", "$end = ${function:Unregister-NtlikeResume}; function Unregister-NtlikeResume { Cut 'x'; & $end }")]
    [InlineData("tache-retiree", "$end = ${function:Unregister-NtlikeResume}; function Unregister-NtlikeResume { & $end; Cut 'x' }")]
    [InlineData("nettoyage", "$clean = ${function:Remove-NtlikePayloadFiles}; function Remove-NtlikePayloadFiles { param([string[]]$Paths) Cut 'x'; & $clean -Paths $Paths }")]
    public void PowerCut_NeverRunsAnItemTwiceAndLeavesNoTrigger(string moment, string cut)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var preset = Simple(PostSetupLaunch.Automatic);
        preset.PostSetup.Scripts.Add(new ScriptItem { Name = "Deux", Content = Record.Replace("(Split-Path -Leaf $PSCommandPath)", "'deux'", StringComparison.Ordinal) });
        using var sandbox = Create(preset, doubles: Cut + cut);
        sandbox.RegisterLaunch();
        if (moment == "attente")
        {
            sandbox.SetSetup("OOBEInProgress", "1");
        }

        var first = sandbox.Run(trigger: "Startup");

        Assert.Equal(99, first.ExitCode);
        sandbox.SetSetup("OOBEInProgress", null);
        var starts = 0;
        while (sandbox.ResumeRegistered() || sandbox.Launchers.Contains("task"))
        {
            Assert.True(++starts <= 3, "Un déclencheur reste après trois démarrages.");
            Start(sandbox);
        }

        Assert.Equal(["un.ps1", "deux"], Calls(sandbox));
        Assert.False(File.Exists(sandbox.Payload("State", "PostSetup.resume.json")));
        Assert.True(File.Exists(sandbox.Payload("State", "PostSetup.done")));
        Assert.False(Directory.Exists(sandbox.Payload("Scripts", "Custom")));
    }

    /// <summary>
    /// Coupure juste après l'effacement de l'avancement, à la fin d'une phase arrêtée par un échec bloquant : rien ne la relancera,
    /// les secrets des étapes ignorées sont donc déjà partis.
    /// </summary>
    [Theory]
    [InlineData(PostSetupPhase.SetupComplete)]
    [InlineData(PostSetupPhase.FirstLogon)]
    public void PowerCut_AtTheEndLeavesNoSecretOfTheIgnoredSteps(PostSetupPhase phase)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var preset = Simple(PostSetupLaunch.Automatic);
        (preset.PostSetup.Software[0].Phase, preset.PostSetup.Software[0].ContinueOnError) = (phase, false);
        preset.PostSetup.Scripts.Add(new ScriptItem { Name = "Deux", Phase = phase, Content = "param($a)", SecretArguments = SecretValue.FromPlain(Secret) });
        using var sandbox = Create(preset, "exit 1", Cut + """
            function Test-NtlikeElevated { return $true }
            $end = ${function:Unregister-NtlikeResume}
            function Unregister-NtlikeResume { & $end; Cut 'x' }
            """);
        Assert.NotEmpty(sandbox.FilesContaining(Secret));

        var name = phase == PostSetupPhase.FirstLogon ? PostSetupPaths.FirstLogonScriptName : PostSetupPaths.PostSetupScriptName;
        Assert.Equal(99, sandbox.Run(name).ExitCode);

        Assert.Contains("Étape ignorée (arrêt après un échec bloquant) : Script 01 : Deux", sandbox.Log(Path.GetFileNameWithoutExtension(name)));
        Assert.False(sandbox.ResumeRegistered(Path.GetFileNameWithoutExtension(name)));
        Assert.Empty(sandbox.FilesContaining(Secret));
        Assert.False(Directory.Exists(sandbox.Payload("Scripts", "Custom")));
    }

    /// <summary>Un échec bloquant arrête la phase pour de bon : après une coupure pendant le nettoyage, les étapes ignorées ne sont pas exécutées.</summary>
    [Fact]
    public void PowerCut_AfterABlockingFailureStillIgnoresTheNextSteps()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var preset = Simple(PostSetupLaunch.Automatic);
        preset.PostSetup.Software[0].ContinueOnError = false;
        preset.PostSetup.Scripts.Add(new ScriptItem { Name = "Deux", Content = Record });
        using var sandbox = Create(preset, Record + "exit 1", Cut + """
            $clear = ${function:Clear-NtlikeProgress}
            function Clear-NtlikeProgress { Cut 'x'; & $clear }
            """);

        Assert.Equal(99, sandbox.Run().ExitCode);
        Assert.Equal(2, sandbox.Run(resume: true).ExitCode);

        Assert.Equal(["un.ps1"], Calls(sandbox));
        Assert.True(sandbox.Result().GetProperty("aborted").GetBoolean());
        Assert.Contains(("Script 01 : Deux", "Skipped"), sandbox.Steps());
        Assert.True(File.Exists(sandbox.Payload("Software", "01-un", "un.ps1")), "L'installateur reste, pour diagnostic.");
        Assert.False(sandbox.ResumeRegistered());
    }

    /// <summary>Coupure pendant la première session : elle reprend, rien n'est refait, et l'ouverture automatique se referme.</summary>
    [Fact]
    public void PowerCut_DuringTheFirstSessionResumesAndClosesTheAutomaticLogon()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var preset = Simple(PostSetupLaunch.Automatic);
        preset.PostSetup.Software[0].Phase = PostSetupPhase.FirstLogon;
        preset.PostSetup.Scripts.Add(new ScriptItem { Name = "Deux", Phase = PostSetupPhase.FirstLogon, Content = Record.Replace("(Split-Path -Leaf $PSCommandPath)", "'deux'", StringComparison.Ordinal) });
        using var sandbox = Create(preset, doubles: Cut + """
            function Test-NtlikeElevated { return $true }
            function Get-NtlikeCurrentUser { return 'PC-01\Testeur' }
            $save = ${function:Save-NtlikeProgress}
            function Save-NtlikeProgress { param([int]$Running = 0, [int]$Tries = 1) & $save -Running $Running -Tries $Tries; if ($script:NtlikeDoneSteps.Count -eq 1) { Cut 'x' } }
            """);
        foreach (var (name, value) in new[] { ("AutoAdminLogon", "1"), ("DefaultUserName", "Testeur"), ("DefaultPassword", "mot de passe"), ("AutoLogonCount", "0") })
        {
            sandbox.SetWinlogon(name, value);
        }

        File.WriteAllText(Path.Combine(sandbox.Root, "lsa-DefaultPassword"), "x");

        Assert.Equal(99, sandbox.Run(PostSetupPaths.FirstLogonScriptName).ExitCode);
        Assert.Equal("1", sandbox.Winlogon("AutoAdminLogon"));
        Assert.Equal(0, sandbox.Run(PostSetupPaths.FirstLogonScriptName, resume: true).ExitCode);
        sandbox.Run(PostSetupPaths.FirstLogonScriptName, resume: true);

        Assert.Equal(["un.ps1", "deux"], Calls(sandbox));
        Assert.Null(sandbox.Winlogon("DefaultPassword"));
        Assert.False(File.Exists(Path.Combine(sandbox.Root, "lsa-DefaultPassword")));
        Assert.NotEqual("1", sandbox.Winlogon("AutoAdminLogon"));
    }

    /// <summary>
    /// Avant l'OOBE : un redémarrage demandé attend la fin de l'installation, sauf si Windows a redémarré entre-temps. La phase
    /// reprend ensuite, et le poste ne redémarre qu'une fois par demande.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BeforeOobe_RestartWaitsForTheEndOfTheInstallation(bool windowsRestarts)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var preset = Simple(PostSetupLaunch.BeforeOobe);
        preset.PostSetup.Software[0].RestartAfter = RestartBehavior.Always;
        preset.PostSetup.Scripts.Add(new ScriptItem { Name = "Deux", Content = Record.Replace("(Split-Path -Leaf $PSCommandPath)", "'deux'", StringComparison.Ordinal) });
        using var sandbox = Create(preset, doubles: """
            function Get-NtlikeUptime {
                $path = Join-Path $TestRoot 'uptime'
                if ([System.IO.File]::Exists($path)) { return [int][System.IO.File]::ReadAllText($path) }
                return 60000
            }
            """);
        sandbox.RegisterLaunch();
        sandbox.SetSetup("SystemSetupInProgress", "1");

        var first = sandbox.Run(trigger: windowsRestarts ? "Specialize" : "PreOobe");

        Assert.True(first.ExitCode == 0, first.StandardOutput + first.StandardError);
        Assert.Equal((0, true), (sandbox.Restarts, sandbox.ResumeRegistered()));
        Assert.Equal(["task"], sandbox.Launchers);
        Assert.Contains("Redémarrage remis à la fin de l'OOBE.", sandbox.Log());
        Assert.Equal(["un.ps1"], Calls(sandbox));

        if (windowsRestarts)
        {
            // Windows redémarre de lui-même après la passe specialize : la reprise fait la suite, et rien n'est plus dû.
            // Ordinateur lent : il fonctionne depuis plus longtemps que le premier passage ne l'avait noté.
            sandbox.RestartWindows();
            File.WriteAllText(Path.Combine(sandbox.Root, "uptime"), "300000");
            Assert.Equal(0, sandbox.Run(resume: true).ExitCode);
            Assert.False(File.Exists(sandbox.Payload("State", "PostSetup.restart-owed")));
            Assert.Equal(["un.ps1", "deux"], Calls(sandbox));
        }

        sandbox.SetSetup("SystemSetupInProgress", null);
        sandbox.Run(trigger: "Startup");
        Assert.Equal(windowsRestarts ? 0 : 1, sandbox.Restarts);
        if (!windowsRestarts)
        {
            File.WriteAllText(Path.Combine(sandbox.Root, "uptime"), "5000");
            Start(sandbox);
        }

        Start(sandbox);
        Assert.Equal(["un.ps1", "deux"], Calls(sandbox));
        Assert.Empty(sandbox.Launchers);
        Assert.False(sandbox.ResumeRegistered());
    }

    /// <summary>
    /// Avant l'OOBE, avec un redémarrage à la fin : Windows redémarre de lui-même, puis une session s'ouvre bien plus tard. Rien n'est
    /// dû, et FirstLogon.ps1 n'attend pas.
    /// </summary>
    [Fact]
    public void BeforeOobe_RestartOfWindowsReplacesTheFinalOne()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var preset = Simple(PostSetupLaunch.BeforeOobe);
        preset.PostSetup.RebootWhenDone = true;
        preset.PostSetup.Scripts.Add(new ScriptItem { Name = "Session", Phase = PostSetupPhase.FirstLogon, Content = "Write-Output 'ok'" });
        using var sandbox = Create(preset, doubles: """
            function Get-NtlikeUptime { if ($script:NtlikeContext -eq 'System') { return 60000 }; return 300000 }
            function Invoke-NtlikeRestart { if ($script:NtlikeRebootWhenDone) { $null = Request-NtlikeShutdown -Comment 'essai' } }
            function Start-Sleep { param([int]$Seconds, [int]$Milliseconds) if ($Seconds -ge 5) { [System.IO.File]::AppendAllText((Join-Path $TestRoot 'waits'), "x`n") } }
            """);
        sandbox.RegisterLaunch();
        sandbox.SetSetup("SystemSetupInProgress", "1");

        Assert.Equal(0, sandbox.Run(trigger: "Specialize").ExitCode);
        Assert.True(File.Exists(sandbox.Payload("State", "PostSetup.restart-owed")));
        Assert.False(File.Exists(sandbox.Payload("Scripts", "PostSetup.ps1")));

        sandbox.RestartWindows();
        sandbox.SetSetup("SystemSetupInProgress", null);
        Assert.Equal(0, sandbox.Run(PostSetupPaths.FirstLogonScriptName).ExitCode);

        Assert.False(File.Exists(Path.Combine(sandbox.Root, "waits")));
        Assert.Equal(0, sandbox.Restarts);
        Assert.False(File.Exists(sandbox.Payload("State", "PostSetup.restart-owed")));
    }

    /// <summary>
    /// Active Setup s'exécute à l'ouverture de session, parfois avant la phase système (second déclencheur) : il l'attend, sans pouvoir
    /// lire la tâche de SYSTEM. Il ne l'attend ni si elle est finie, ni si aucun déclencheur ne la lancera, et jamais longtemps.
    /// </summary>
    [Theory]
    [InlineData(PostSetupLaunch.Automatic, "due", 3, "La phase SetupComplete est terminée.")]
    [InlineData(PostSetupLaunch.Automatic, "never", 12, "La phase SetupComplete est arrêtée")]
    [InlineData(PostSetupLaunch.Automatic, "done", 0, null)]
    [InlineData(PostSetupLaunch.SetupComplete, "never", 0, null)]
    public void UserPhase_WaitsForTheSystemPhase(PostSetupLaunch launch, string phase, int waits, string? message)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var preset = Simple(launch);
        preset.PostSetup.DeletePayloadWhenDone = false;
        preset.PostSetup.Scripts.Add(new ScriptItem { Name = "Profil", Phase = PostSetupPhase.EveryUserFirstLogon, Content = Record });
        using var sandbox = Create(preset, doubles: $$"""
            function Test-NtlikeLaunchRegistered { if ($script:NtlikeContext -eq 'User') { return $false }; return $true }
            $script:TestWaits = 0
            function Start-Sleep {
                param([int]$Seconds, [int]$Milliseconds)
                if ($Seconds -lt 5) { return }
                $script:TestWaits++
                [System.IO.File]::WriteAllText((Join-Path $TestRoot 'waits'), [string]$script:TestWaits)
                if (('{{phase}}' -eq 'due') -and ($script:TestWaits -eq 3)) { Set-NtlikePostSetupDone; [System.IO.File]::AppendAllText((Join-Path $env:ProgramData 'calls.txt'), "phase`n") }
            }
            """);
        if (phase == "done")
        {
            Assert.Equal(0, sandbox.Run().ExitCode);
        }

        var before = Calls(sandbox).Count;
        var run = sandbox.Run(PostSetupPaths.UserFirstLogonScriptName);

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        Assert.Equal(phase == "due" ? ["phase", "01-profil.ps1"] : ["01-profil.ps1"], Calls(sandbox).Skip(before));
        var turns = Path.Combine(sandbox.Root, "waits");
        Assert.Equal(waits, File.Exists(turns) ? int.Parse(File.ReadAllText(turns), System.Globalization.CultureInfo.InvariantCulture) : 0);
        if (message is not null)
        {
            Assert.Contains(message, sandbox.Log("UserFirstLogon"));
        }
    }

    /// <summary>Démarrage de l'ordinateur : la tâche de reprise puis la tâche de lancement, si elles existent.</summary>
    private static void Start(PostSetupSandbox sandbox)
    {
        var task = sandbox.Launchers.Contains("task");
        if (sandbox.ResumeRegistered() && File.Exists(sandbox.Payload("Scripts", "PostSetup.ps1")))
        {
            sandbox.Run(resume: true);
        }

        if (!task)
        {
            return;
        }

        // Launch.cmd : sans PostSetup.ps1, les déclencheurs sont retirés.
        if (File.Exists(sandbox.Payload("Scripts", "PostSetup.ps1")))
        {
            sandbox.Run(trigger: "Startup");
        }
        else
        {
            File.Delete(Path.Combine(sandbox.Root, "launch-task"));
            File.Delete(Path.Combine(sandbox.Root, "launch-firstboot"));
        }
    }

    private static string Timeline(string timeline) => $$"""
        $script:turns = 0
        function Set-TestTurn {
            $line = '{{timeline}}'
            $state = $line[[Math]::Min($script:turns, $line.Length - 1)]
            $folder = Join-Path $TestRoot 'setup'
            $null = [System.IO.Directory]::CreateDirectory($folder)
            foreach ($name in @('SystemSetupInProgress', 'OOBEInProgress', 'windeploy', 'user', 'remote-user', 'ImageState')) { [System.IO.File]::Delete((Join-Path $folder $name)) }
            $values = @{ user = 'PC-01\defaultuser0'; ImageState = 'IMAGE_STATE_COMPLETE' }
            if ($state -ceq 'S') { $values.SystemSetupInProgress = '1'; $values.OOBEInProgress = '1'; $values.ImageState = 'IMAGE_STATE_SPECIALIZE_RESEAL_TO_OOBE' }
            if ($state -eq 'O') { $values.OOBEInProgress = '1' }
            if ($state -ceq 'W') { $values.windeploy = '1' }
            if (($state -ceq 'U') -or ($state -ceq 'o')) { $values.user = 'PC-01\Testeur' }
            if ($state -ceq 'R') { $values.Remove('user'); $values['remote-user'] = 'PC-01\Testeur' }
            foreach ($name in $values.Keys) { [System.IO.File]::WriteAllText((Join-Path $folder $name), $values[$name]) }
            [System.IO.File]::WriteAllText((Join-Path $TestRoot 'turns'), [string]$script:turns)
        }
        function Start-NtlikePause {
            param([int]$Seconds)
            $script:turns++
            if ($script:turns -gt 300) { [Environment]::Exit(42) }
            Set-TestTurn
        }
        Set-TestTurn
        """;

    private static Preset Simple(PostSetupLaunch launch) => NewPreset(p =>
    {
        p.PostSetup.Launch = launch;
        p.PostSetup.WaitForNetwork = false;
        p.PostSetup.CleanupAnswerFiles = false;
        p.PostSetup.Software.Add(new SoftwareItem { Name = "Un", Kind = SoftwareKind.PowerShell, Source = @"D:\Installers\un.ps1" });
    });

    private static PostSetupSandbox Create(Preset preset, string installer = Record, string doubles = "")
    {
        var sandbox = new PostSetupSandbox(Context(preset), doubles);
        sandbox.Write(@"Software\01-un\un.ps1", installer, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return sandbox;
    }

    private static List<string> Calls(PostSetupSandbox sandbox)
    {
        var path = Path.Combine(sandbox.Root, "programdata", "calls.txt");
        return File.Exists(path) ? [.. File.ReadAllLines(path)] : [];
    }
}
