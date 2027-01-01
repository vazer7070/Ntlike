using System.Text;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.PostSetup.PostSetupTestHelpers;

namespace Ntlike.Core.Tests.PostSetup;

/// <summary>
/// Commandes de première session du preset. Dans un fichier de réponses, un redémarrage de la phase système pendant cette session pouvait les faire
/// perdre ; FirstLogon.ps1 les lance donc après elle.
/// </summary>
public sealed class FirstLogonCommandsTests
{
    private const string FirstLogon = PostSetupPaths.FirstLogonScriptName;

    private const string CommandsFile = PostSetupPaths.FirstLogonCommandsFileName;

    /// <summary>Mot de passe écrit dans une ligne de commande : aucun journal ne doit le citer.</summary>
    private const string Password = "Pa55-Ntlike-3051";

    /// <summary>
    /// Lancement simulé : la ligne reçue va dans commandes.txt, et son premier mot dit ce qui arrive (« code N », « absente », « longue »,
    /// « arret » : l'ordinateur s'arrête pendant la commande).
    /// </summary>
    private const string Launcher = """
        function Start-NtlikeCommandLine {
            param([string]$Line, [int]$TimeoutMinutes)
            [System.IO.File]::AppendAllText((Join-Path $TestRoot 'commandes.txt'), $Line + "`n")
            $words = $Line.Split(' ')
            if ($words[0] -eq 'code') { return [int]$words[1] }
            if ($words[0] -eq 'absente') { throw 'commande non lancée : Le fichier spécifié est introuvable (erreur 2)' }
            if ($words[0] -eq 'longue') { return $null }
            if ($words[0] -eq 'arret') { [Environment]::Exit(9) }
            return 0
        }

        """;

    private const string Administrator = "function Test-NtlikeElevated { return $true }\n";

    private const string StandardUser = "function Test-NtlikeElevated { return ($script:NtlikeScriptName -ne 'FirstLogon') }\n";

    // ----- Plan -----

    [Fact]
    public void The_commands_are_in_one_file_in_their_order_and_their_lines_nowhere_else()
    {
        var preview = Preview(With(p =>
        {
            p.Unattend.FirstLogonCommands.Add(new UnattendCommand { Order = 50, CommandLine = "  net use Z: \\\\srv\\commun /user:atelier " + Password + "  ", Description = "Lecteur\r\nde l'atelier" });
            p.Unattend.FirstLogonCommands.Add(new UnattendCommand { Order = 7, CommandLine = "cmd.exe /c echo « été » & rem 100 %" });
            p.Unattend.FirstLogonCommands.Add(new UnattendCommand { Order = 1, CommandLine = "cmd.exe /c echo non", Enabled = false });
            p.Unattend.FirstLogonCommands.Add(new UnattendCommand { Order = 2, CommandLine = " " });
        }));

        var file = Assert.Single(preview.Files, f => f.FileName == CommandsFile);
        Assert.Equal("cmd.exe /c echo « été » & rem 100 %\r\nnet use Z: \\\\srv\\commun /user:atelier " + Password + "\r\n", file.Content);
        Assert.Equal((PostSetupPaths.ScriptInImage(CommandsFile), TextFileEncoding.Utf8Bom, false), (file.PathInImage, file.Encoding, file.Sensitive));
        Assert.DoesNotContain(preview.Files, f => f.FileName != CommandsFile && f.Content.Contains(Password, StringComparison.Ordinal));
        var body = Body(preview.FileContent(FirstLogon));
        Assert.Contains("Invoke-NtlikeStep -Name 'Commande 01' -ContinueOnError $true -RestartAfter 'WhenRequested' -ScriptBlock { Invoke-NtlikeFirstLogonCommand -Number 1 }", body, StringComparison.Ordinal);
        Assert.Contains("-Name 'Commande 02 : Lecteur de l''atelier' ", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Commande 03", body, StringComparison.Ordinal);
    }

    public static TheoryData<string> NativeCases() => ["fichier-a-part", "fichier-du-preset", "wim-sans-fichier", "sans-fichier", "windows-8", "une-edition-ancienne", "aucune-commande"];

    /// <summary>Dans ces cas, Windows lance les commandes lui-même ou le preset n'en a pas : rien ne change dans l'image ni dans le fichier de réponses.</summary>
    [Theory]
    [MemberData(nameof(NativeCases))]
    public void The_commands_stay_with_windows(string name)
    {
        var request = TestContexts.IsoRequest(1);
        int? build = 26200;
        var preset = With(p =>
        {
            p.Unattend.FirstLogonCommands.Add(new UnattendCommand { CommandLine = "cmd.exe /c echo ok" });
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Session", Content = "Write-Output 'x'", Phase = PostSetupPhase.FirstLogon });
            switch (name)
            {
                case "fichier-a-part":
                    request.StandaloneAnswerFiles = true;
                    break;
                case "fichier-du-preset":
                    p.Unattend.CustomAnswerFile = @"D:\Reponses\unattend.xml";
                    break;
                case "wim-sans-fichier":
                    request = TestContexts.WimRequest(indexes: 1);
                    p.Unattend.EmbedInImage = false;
                    break;
                case "sans-fichier":
                    p.Unattend.Enabled = false;
                    break;
                case "windows-8":
                    build = 9200;
                    request.KnownImages = [TestContexts.Windows11Pro(1, 9200)];
                    break;
                case "une-edition-ancienne":
                    request = TestContexts.IsoRequest(1, 2);
                    request.KnownImages = [TestContexts.Windows11Pro(1), TestContexts.Windows11Pro(2, 9200)];
                    break;
                case "aucune-commande":
                    p.Unattend.FirstLogonCommands[0].Enabled = false;
                    break;
            }
        });

        var context = Context(preset, request, build: build);
        _ = PostSetupPlanner.Apply(context).ToList();

        Assert.False(context.Contributions.RunsFirstLogonCommands);
        var preview = PostSetupPlanner.Preview(Context(preset, request, build: build), includeSensitiveContent: true);
        Assert.DoesNotContain(preview.Files, f => f.FileName == CommandsFile);
        Assert.DoesNotContain(preview.Files, f => f.Content.Contains("Invoke-NtlikeFirstLogonCommand", StringComparison.Ordinal));
    }

    /// <summary>Fichier intégré à l'image, ou posé sur son support : dans les deux cas l'image a son fichier de réponses, et le même choix vaut partout.</summary>
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void The_script_takes_the_commands_of_every_answer_file(bool embedded, bool media, bool wim)
    {
        var request = wim ? TestContexts.WimRequest(indexes: 1) : TestContexts.IsoRequest(1);
        var context = Context(
            With(p =>
            {
                (p.Unattend.EmbedInImage, p.Unattend.WriteToMedia) = (embedded, media);
                p.Unattend.FirstLogonCommands.Add(new UnattendCommand { CommandLine = "cmd.exe /c echo ok" });
            }),
            request);

        _ = PostSetupPlanner.Apply(context).ToList();

        Assert.True(context.Contributions.RunsFirstLogonCommands);
        Assert.True(context.Contributions.Clone().RunsFirstLogonCommands);
        Assert.Equal(PostSetupPlanner.FirstLogonCommandLine, Assert.Single(context.Contributions.FirstLogonCommands).CommandLine);
    }

    /// <summary>Une image préparée une seconde fois ne garde pas les commandes de la première ; le rapport nomme les nouvelles sans leur ligne.</summary>
    [Fact]
    public void A_new_build_forgets_the_old_commands_and_reports_the_new_ones()
    {
        var steps = PostSetupPlanner.Apply(Context(With(p => p.Unattend.FirstLogonCommands.Add(new UnattendCommand { CommandLine = "net use Z: " + Password, Description = "Lecteur" })))).ToList();

        var path = Scripts + @"\" + CommandsFile;
        var actions = steps.Actions().ToList();
        var deleted = actions.FindIndex(a => a is DeletePathAction d && d.Path == path);
        var written = actions.FindIndex(a => a is WriteTextFileAction w && w.Path == path);
        Assert.True(deleted >= 0 && deleted < written, $"{deleted} / {written}");
        var entries = steps.SelectMany(s => s.Report).Where(e => e.Section == ReportSections.Commands).ToList();
        Assert.Equal(["Commande 01 : Lecteur"], entries.Select(e => e.Name));

        var without = PostSetupPlanner.Apply(Context(With(p => p.PostSetup.Scripts.Add(new ScriptItem { Name = "Session", Content = "Write-Output 'x'" })))).ToList();
        Assert.Contains(without.Actions(), a => a is DeletePathAction d && d.Path == path);
        Assert.DoesNotContain(without.Actions(), a => a is WriteTextFileAction w && w.Path == path);
    }

    // ----- Exécution -----

    /// <summary>Après la phase système, dans leur ordre et avant les logiciels ; leur code de sortie est noté, jamais leur ligne ni leur mot de passe.</summary>
    [Fact]
    public void The_commands_run_after_the_system_phase_and_their_lines_stay_out_of_the_logs()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            Launcher + Administrator,
            p => p.PostSetup.Scripts.Add(new ScriptItem { Name = "Session", Content = "Write-Output 'x'", Phase = PostSetupPhase.FirstLogon }),
            "code 0 /motdepasse:" + Password,
            "code 7 « été » %COMPUTERNAME%",
            "code -1073741819");

        var run = sandbox.Run(FirstLogon);

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        Assert.Equal(["Attente de la fin de l'installation", "Commande 01", "Commande 02", "Commande 03", "Script 01 : Session"], sandbox.Steps("FirstLogon").Take(5).Select(s => s.Name));
        Assert.All(sandbox.Steps("FirstLogon"), s => Assert.Equal("Succeeded", s.Status));
        var launched = Launched(sandbox);
        Assert.Equal(3, launched.Count);
        Assert.StartsWith("code 7 « été » ", launched[1], StringComparison.Ordinal);
        Assert.Equal(!OperatingSystem.IsWindows(), launched[1].EndsWith('%'));
        var log = sandbox.Log("FirstLogon");
        Assert.Contains("Code de sortie : 7", log);
        Assert.Contains("Code de sortie : -1073741819", log);
        Assert.DoesNotContain("[ERREUR]", log);
        Assert.DoesNotContain(sandbox.AllLogs(), l => l.Contains(Password, StringComparison.Ordinal) || l.Contains("code 7", StringComparison.Ordinal));
        Assert.DoesNotContain("code 7", run.StandardOutput + run.StandardError);

        // Le fichier disparaît, et le mot de passe avec lui.
        Assert.False(File.Exists(sandbox.Payload("Scripts", CommandsFile)));
        Assert.Equal(["commandes.txt"], sandbox.FilesContaining(Password));
    }

    /// <summary>Une commande qui redémarre elle-même l'ordinateur est terminée : la suite reprend après elle, et elle n'est pas relancée.</summary>
    [Fact]
    public void A_command_that_restarts_the_computer_runs_once_and_the_next_ones_follow()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(Launcher + Administrator, null, "code 0", "arret maintenant", "code 3");

        Assert.Equal(9, sandbox.Run(FirstLogon).ExitCode);
        Assert.True(sandbox.ResumeRegistered("FirstLogon"));
        sandbox.RestartWindows();
        var run = sandbox.Run(FirstLogon, resume: true);

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        Assert.Equal(["code 0", "arret maintenant", "code 3"], Launched(sandbox));
        Assert.All(sandbox.Steps("FirstLogon"), s => Assert.Equal("Succeeded", s.Status));
        Assert.Contains("elle est considérée comme terminée", sandbox.Log("FirstLogon"));
        Assert.False(sandbox.ResumeRegistered("FirstLogon"));
        Assert.False(File.Exists(sandbox.Payload("Scripts", CommandsFile)));
    }

    /// <summary>Une coupure de courant pendant une commande : elle recommence une fois, puis la suite passe.</summary>
    [Fact]
    public void A_power_cut_starts_the_command_again_once()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            Launcher + Administrator + "function Test-NtlikePowerLost { param([datetime]$Since) return $true }\n",
            null,
            "arret brutal",
            "code 0");

        Assert.Equal(9, sandbox.Run(FirstLogon).ExitCode);
        sandbox.RestartWindows();
        Assert.Equal(9, sandbox.Run(FirstLogon, resume: true).ExitCode);
        sandbox.RestartWindows();
        var run = sandbox.Run(FirstLogon, resume: true);

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        Assert.Equal(["arret brutal", "arret brutal", "code 0"], Launched(sandbox));
    }

    /// <summary>
    /// Une commande qui demande l'arrêt de Windows rend la main avant lui : la suivante attend la reprise, au lieu de commencer pour être coupée.
    /// </summary>
    [Fact]
    public void The_next_command_waits_for_the_shutdown_that_the_last_one_asked_for()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            Launcher + Administrator + """
                $script:TestWaited = 0
                function Start-Sleep {
                    param($Seconds, $Milliseconds)
                    $script:TestWaited += $Seconds
                    if ($script:TestWaited -ge 60) { [Environment]::Exit(9) }
                }
                """,
            null,
            "shutdown.exe /r /t 30",
            "code 0");

        Assert.Equal(9, sandbox.Run(FirstLogon).ExitCode);
        Assert.Equal(["shutdown.exe /r /t 30"], Launched(sandbox));
        sandbox.RestartWindows();
        var run = sandbox.Run(FirstLogon, resume: true);

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        Assert.Equal(["shutdown.exe /r /t 30", "code 0"], Launched(sandbox));
    }

    /// <summary>
    /// Une commande qui ne démarre pas est un échec dit, mais elle ne fait pas refaire la phase ; un vrai échec la fait refaire à l'ouverture de session
    /// d'un administrateur, sans relancer les commandes.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_command_is_never_run_twice_when_the_phase_starts_again(bool failingScript)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            Launcher + "function Test-NtlikeElevated { return [System.IO.File]::Exists((Join-Path $TestRoot 'administrateur')) }\n",
            p => p.PostSetup.Scripts.Add(new ScriptItem { Name = "Session", Content = failingScript ? "throw 'refusé'" : "Write-Output 'x'", Phase = PostSetupPhase.FirstLogon }),
            "code 5",
            "absente /motdepasse:" + Password);

        sandbox.Run(FirstLogon);

        Assert.Equal(["Succeeded", "Succeeded", "Failed", failingScript ? "Failed" : "Succeeded"], sandbox.Steps("FirstLogon").Take(4).Select(s => s.Status));
        Assert.Equal("commande non lancée : Le fichier spécifié est introuvable (erreur 2)", sandbox.Messages("FirstLogon")[2]);
        Assert.Equal(!failingScript, File.Exists(Marker(sandbox)));
        Assert.DoesNotContain(sandbox.AllLogs(), l => l.Contains(Password, StringComparison.Ordinal));

        // Sans élévation, le fichier reste pour la phase, ou pour la tâche de report quand la phase est finie.
        Assert.True(File.Exists(sandbox.Payload("Scripts", CommandsFile)));
        Assert.DoesNotContain("Suppression impossible", sandbox.Log("FirstLogon"));

        File.WriteAllText(Path.Combine(sandbox.Root, "administrateur"), string.Empty);
        sandbox.Run(FirstLogon);

        Assert.Equal(["code 5", "absente /motdepasse:" + Password], Launched(sandbox));
        if (failingScript)
        {
            Assert.Equal(["Skipped", "Skipped"], sandbox.Steps("FirstLogon").Where(s => s.Name.StartsWith("Commande ", StringComparison.Ordinal)).Select(s => s.Status));
            Assert.Equal("déjà lancée", sandbox.Messages("FirstLogon")[1]);
            Assert.True(File.Exists(Marker(sandbox)));
            Assert.False(File.Exists(sandbox.Payload("Scripts", CommandsFile)));
        }
    }

    /// <summary>La commande dure encore à la fin de son délai : la suite commence, sans l'arrêter.</summary>
    [Fact]
    public void A_command_that_lasts_does_not_hold_the_next_ones()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(Launcher + Administrator, null, "longue attente", "code 0");

        Assert.Equal(0, sandbox.Run(FirstLogon).ExitCode);

        Assert.Equal(["longue attente", "code 0"], Launched(sandbox));
        Assert.Contains("Toujours en cours après 60 min : la suite commence.", sandbox.Log("FirstLogon"));
    }

    /// <summary>Un autre fichier de réponses, ajouté au déploiement, contient la même commande : Windows la lance, pas le script.</summary>
    [Fact]
    public void A_command_of_another_answer_file_is_left_to_windows()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(Launcher + Administrator, null, "code 1 <a&b>", "code 2");
        sandbox.Computer(@"windows\Panther\unattend.xml", """
            <unattend xmlns="urn:schemas-microsoft-com:unattend"><settings pass="oobeSystem"><component name="Microsoft-Windows-Shell-Setup"><FirstLogonCommands>
            <SynchronousCommand><Order>1</Order><CommandLine>code 1 &lt;a&amp;b&gt;</CommandLine></SynchronousCommand>
            </FirstLogonCommands></component></settings></unattend>
            """);

        Assert.Equal(0, sandbox.Run(FirstLogon).ExitCode);

        Assert.Equal(["code 2"], Launched(sandbox));
        Assert.Equal(("Skipped", "lancée par Windows, depuis un fichier de réponses"), (sandbox.Steps("FirstLogon")[1].Status, sandbox.Messages("FirstLogon")[1]));
    }

    /// <summary>En mode audit, Windows ne lance pas les commandes de première session ; le script non plus.</summary>
    [Fact]
    public void The_audit_mode_is_not_a_first_session_for_the_commands()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(Launcher + Administrator, null, "code 1");
        sandbox.SetSetup("ImageState", "IMAGE_STATE_GENERALIZE_RESEAL_TO_AUDIT");

        Assert.Equal(0, sandbox.Run(FirstLogon).ExitCode);

        Assert.Empty(Launched(sandbox));
        Assert.Equal(("Skipped", "mode audit"), (sandbox.Steps("FirstLogon")[1].Status, sandbox.Messages("FirstLogon")[1]));
    }

    /// <summary>
    /// Le premier utilisateur n'est pas administrateur : il lit les commandes, mais ne peut pas supprimer leur fichier. La phase système le garde tant que
    /// la première session n'est pas finie, puis la tâche de report le supprime.
    /// </summary>
    [Fact]
    public void The_file_of_a_standard_user_is_deleted_by_the_deferred_task()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(
            Launcher + StandardUser + "function Register-NtlikeDeferredTask { }\nfunction Unregister-NtlikeDeferredTask { }\n",
            p => p.PostSetup.CleanupAnswerFiles = true,
            "code 0 /motdepasse:" + Password);
        var file = sandbox.Payload("Scripts", CommandsFile);

        sandbox.Run();
        Assert.True(File.Exists(file));
        Assert.Contains(sandbox.Steps(), s => s is ("Suppression des copies du fichier de réponses", "Deferred"));

        Assert.Equal(0, sandbox.Run(FirstLogon).ExitCode);
        Assert.Equal(["code 0 /motdepasse:" + Password], Launched(sandbox));
        Assert.True(File.Exists(file));
        Assert.True(File.Exists(Marker(sandbox)));

        sandbox.Run(PostSetupPaths.DeferredScriptName);

        Assert.False(File.Exists(file), sandbox.Log("Deferred"));
        Assert.Equal(["commandes.txt"], sandbox.FilesContaining(Password));
    }

    /// <summary>Secondes que NTLike attend après une commande qui arrête Windows ; null : ce n'en est pas une.</summary>
    [Fact]
    public void The_commands_that_stop_windows_are_recognized()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var cases = new (string Line, int? Delay)[]
        {
            ("shutdown /r", 30),
            ("shutdown.exe -r -t 5 -f", 5),
            (@"""C:\Windows\System32\shutdown.exe"" /s /t 0", 0),
            (@"%SystemRoot%\System32\shutdown.exe /g /t 60 /c ""Mise à jour""", 60),
            ("cmd.exe /c shutdown /l", 0),
            ("shutdown /p", 0),
            ("shutdown /a", null),
            ("shutdown /r /t 3600", 3600),
            ("powershell.exe -Command Restart-Computer -Force", 0),
            ("powershell -c \"Stop-Computer\"", 0),
            ("logoff.exe", 0),
            ("cmd.exe /c echo shutdown", null),
            (@"C:\Outils\shutdown-planner.exe /r", null),
            ("notepad.exe", null),
        };
        using var sandbox = Create(
            Launcher + Administrator + "$TestDelays = @(foreach ($line in [System.IO.File]::ReadAllLines((Join-Path $TestRoot 'lignes.txt'))) { '{0}' -f (Get-NtlikeShutdownDelay -Line $line) })\n"
                + "[System.IO.File]::WriteAllLines((Join-Path $TestRoot 'delais.txt'), [string[]]$TestDelays)\n",
            null,
            "code 0");
        File.WriteAllLines(Path.Combine(sandbox.Root, "lignes.txt"), cases.Select(c => c.Line), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        Assert.Equal(0, sandbox.Run(FirstLogon).ExitCode);

        Assert.Equal(cases.Select(c => $"{c.Line} : {c.Delay}"), cases.Zip(File.ReadAllLines(Path.Combine(sandbox.Root, "delais.txt")), (c, d) => $"{c.Line} : {d}"));
    }

    /// <summary>Vrai lancement : Windows lit lui-même le nom du programme, rend son code de sortie et dit pourquoi il ne démarre pas.</summary>
    [WindowsFact]
    public void Windows_starts_the_line_itself()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike commandes ");
        try
        {
            var script = Path.Combine(folder.FullName, "deux mots.cmd");
            File.WriteAllText(script, "@echo %~1> \"%~dp0sortie.txt\"\r\n@exit /b 12\r\n");
            File.WriteAllText(Path.Combine(folder.FullName, "texte.exe"), "pas un programme");
            using var sandbox = Create(
                Administrator,
                null,
                "cmd.exe /d /c exit 7",
                "\"" + script + "\" \"un été\"",
                "%ComSpec% /d /c exit -5",
                @"C:\absent\programme.exe /motdepasse:" + Password,
                "\"" + Path.Combine(folder.FullName, "texte.exe") + "\"");

            var run = sandbox.Run(FirstLogon);

            var log = sandbox.Log("FirstLogon");
            Assert.True(run.ExitCode == 1, log + run.StandardError);
            Assert.Equal(["Succeeded", "Succeeded", "Succeeded", "Failed", "Failed"], sandbox.Steps("FirstLogon").Skip(1).Take(5).Select(s => s.Status));
            Assert.Contains("Code de sortie : 7", log);
            Assert.Contains("Code de sortie : 12", log);
            Assert.Contains("Code de sortie : -5", log);
            Assert.Matches(@"\(erreur [23]\)$", sandbox.Messages("FirstLogon")[4]);
            Assert.Contains("(erreur 193)", sandbox.Messages("FirstLogon")[5]);
            Assert.DoesNotContain("%1", sandbox.Messages("FirstLogon")[5]);
            Assert.DoesNotContain(Password, log);
            Assert.True(File.Exists(Path.Combine(folder.FullName, "sortie.txt")));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // ----- Aides -----

    private static Preset With(Action<Preset> configure) => NewPreset(p =>
    {
        (p.Unattend.Enabled, p.Unattend.EmbedInImage) = (true, true);
        (p.PostSetup.WaitForNetwork, p.PostSetup.CleanupAnswerFiles, p.PostSetup.DeletePayloadWhenDone) = (false, false, false);
        configure(p);
    });

    private static PostSetupSandbox Create(string doubles, Action<Preset>? configure, params string[] commands) =>
        new(
            Context(With(p =>
            {
                p.Unattend.FirstLogonCommands.AddRange(commands.Select((c, i) => new UnattendCommand { Order = i + 1, CommandLine = c }));
                configure?.Invoke(p);
            })),
            doubles);

    private static IReadOnlyList<string> Launched(PostSetupSandbox sandbox)
    {
        var path = Path.Combine(sandbox.Root, "commandes.txt");
        return File.Exists(path) ? File.ReadAllLines(path) : [];
    }

    private static string Marker(PostSetupSandbox sandbox) => Path.Combine(sandbox.Root, "programdata", "NTLike", "State", "FirstLogon.done");
}
