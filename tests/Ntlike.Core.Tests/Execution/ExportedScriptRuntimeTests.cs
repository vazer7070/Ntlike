using System.Text;
using Ntlike.Core.Components;
using Ntlike.Core.Components.System;
using Ntlike.Core.Catalog;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Dism;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using static Ntlike.Core.Tests.Execution.ScriptRuntime;

namespace Ntlike.Core.Tests.Execution;

/// <summary>
/// Scripts exportés réellement exécutés par <c>pwsh</c> (commandes <c>/bin/sh</c>, DISM factice) : mêmes règles que
/// l'exécuteur natif. Sans <c>pwsh</c> ou hors Unix, ces tests se terminent sans vérification.
/// </summary>
public sealed class ExportedScriptRuntimeTests
{
    [Fact]
    public void Failure_runs_finally_blocks_then_rolls_back_open_scopes_in_reverse_order()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var order = directory.Combine("ordre.log");
        var plan = TestPlans.Plan(
            TestPlans.Open("mount", "image", [Append(order, "mount")], Append(order, "rollback-image-1"), Sh("exit 6"), Append(order, "rollback-image-2")),
            TestPlans.Open("hives", "ruches", [Append(order, "hives")], Append(order, "rollback-ruches")),
            new PlanStep
            {
                Id = "work",
                Title = "Travail",
                Actions = [Append(order, "work"), Sh("echo boom; exit 3"), Append(order, "jamais")],
                Finally = [Append(order, "finally-1"), Sh("exit 9"), Append(order, "finally-3")],
            },
            TestPlans.Close("unload", "ruches", Append(order, "unload")),
            TestPlans.Close("unmount", "image", Append(order, "unmount")));

        var run = Export(plan, directory);

        Assert.True(run.ExitCode == 1, run.ToString());
        Assert.Equal(["mount", "hives", "work", "finally-1", "finally-3", "rollback-ruches", "rollback-image-1", "rollback-image-2"], Lines(order));
        Assert.Contains("code de sortie 3 ; dernières lignes : boom", run.Output);
        Assert.Contains("Point de reprise conseillé : -StartAtStep 'mount'", run.Output);
        Assert.Contains("[non exécutée] Fermer ruches [unload]", run.Output);
        var journal = File.ReadAllLines(directory.Combine("journal.log"));
        Assert.All(journal.Where(l => l.Length > 0), l => Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} \[(INFO  |AVERT |ERREUR|SORTIE)\] ", l));
        Assert.Contains(journal, l => l.Contains("[ERREUR] Retour arrière de la portée « image » : ", StringComparison.Ordinal) && l.Contains("code de sortie 6", StringComparison.Ordinal));
        Assert.Contains(journal, l => l.Contains("[ERREUR] ", StringComparison.Ordinal) && l.Contains("code de sortie 9", StringComparison.Ordinal));
    }

    [Fact]
    public void Resume_rules_and_exit_codes_match_the_native_executor()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var order = directory.Combine("ordre.log");
        var plan = TestPlans.Plan(
            TestPlans.Step("prep", Append(order, "prep")),
            TestPlans.Open("mount", "image", [Append(order, "mount")], Append(order, "rollback")),
            TestPlans.Step("work", Append(order, "work")),
            TestPlans.Close("unmount", "image", Append(order, "unmount")),
            new PlanStep { Id = "optional", Title = "Facultative", OnFailure = FailurePolicy.Continue, Actions = [Sh("exit 4")] },
            new PlanStep { Id = "kept", Title = "Gardée", CleanSince = "work", Actions = [Append(order, "kept")] },
            new PlanStep { Id = "after", Title = "Après", CleanSince = "kept", Actions = [Append(order, "after")] },
            TestPlans.Step("final", Append(order, "final")));

        var complete = Export(plan, directory);
        Assert.True(complete.ExitCode == 2, complete.ToString());
        Assert.Equal(["prep", "mount", "work", "unmount", "after", "final"], Lines(order));
        Assert.Contains("Point de reprise conseillé : -StartAtStep 'optional'", complete.Output);
        Assert.Contains("Gardée : non faite, échec de « Facultative »", complete.Output);

        File.Delete(order);
        var inside = Export(plan, directory, arguments: ["-StartAtStep", "work"]);
        Assert.True(inside.ExitCode == 3, inside.ToString());
        Assert.Contains("Reprise refusée : l'étape « work » se trouve dans la portée « image » ouverte par l'étape « mount »", inside.Output);
        Assert.Empty(Lines(order));

        var resumed = Export(plan, directory, arguments: ["-StartAtStep", "WORK", "-ResumeInOpenScopes"]);
        Assert.True(resumed.ExitCode == 2, resumed.ToString());
        Assert.Equal(["work", "unmount", "after", "final"], Lines(order));
        Assert.Contains("[ignorée (reprise)] Étape prep [prep]", resumed.Output);

        var unknown = Export(plan, directory, arguments: ["-StartAtStep", "inconnue"]);
        Assert.True(unknown.ExitCode == 3, unknown.ToString());
        Assert.Contains("Étape de reprise introuvable dans le plan : « inconnue ».", unknown.Output);
    }

    [Fact]
    public void Plan_errors_refuse_the_run_unless_allowed_and_continue_on_error_goes_on()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var order = directory.Combine("ordre.log");
        var plan = TestPlans.Plan(
            TestPlans.Step("fails", Append(order, "fails"), Sh("exit 5")),
            TestPlans.Step("after", Append(order, "after")));
        plan.Issues.Add(new ValidationIssue(IssueSeverity.Error, "NTL-TEST-001", "Preset invalide"));

        var refused = Export(plan, directory);
        Assert.True(refused.ExitCode == 3, refused.ToString());
        Assert.Contains("[Erreur] NTL-TEST-001 : Preset invalide", refused.Output);
        Assert.Empty(Lines(order));

        var forced = Export(plan, directory, arguments: ["-AllowPlanErrors", "-ContinueOnError"]);
        Assert.True(forced.ExitCode == 2, forced.ToString());
        Assert.Equal(["fails", "after"], Lines(order));
    }

    [Fact]
    public void Files_are_written_copied_and_deleted_exactly()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var output = directory.Combine("sortie");
        var source = directory.Combine("source");
        Directory.CreateDirectory(Path.Combine(source, "sous", "profond"));
        File.WriteAllText(Path.Combine(source, "a.txt"), "a");
        File.WriteAllText(Path.Combine(source, "sous", "profond", "b.txt"), "b");
        Directory.CreateDirectory(Path.Combine(source, "System Volume Information"));
        Directory.CreateDirectory(Path.Combine(source, "$RECYCLE.BIN"));
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "conserve.txt"), "ancien");
        File.WriteAllText(Path.Combine(output, "lecture-seule.txt"), "ancien");
        File.SetAttributes(Path.Combine(output, "lecture-seule.txt"), FileAttributes.ReadOnly);
        var doomed = directory.Combine("a-supprimer");
        Directory.CreateDirectory(Path.Combine(doomed, "x"));
        File.WriteAllText(Path.Combine(doomed, "x", "protégé.txt"), "x");
        File.SetAttributes(Path.Combine(doomed, "x", "protégé.txt"), FileAttributes.ReadOnly);

        var tricky = string.Join("\n", ExportTestPlans.TrickyValues);
        var files = new List<WriteTextFileAction>
        {
            new(Path.Combine(output, "lf.txt"), "un\ndeux\n"),
            new(Path.Combine(output, "crlf.txt"), "un\r\ndeux\r\n") { Encoding = TextFileEncoding.Utf8Bom },
            new(Path.Combine(output, "mixte.txt"), "a\r\nb\nc\rd"),
            new(Path.Combine(output, "sans-fin.txt"), "pas de fin de ligne"),
            new(Path.Combine(output, "vide.txt"), string.Empty),
            new(Path.Combine(output, "utf16.txt"), "é 日本\r\n") { Encoding = TextFileEncoding.Utf16LeBom },
            new(Path.Combine(output, "ascii.cmd"), "@echo off\r\nexit /b 0\r\n") { Encoding = TextFileEncoding.Ascii },
            new(Path.Combine(output, "délicat.txt"), tricky),
            new(Path.Combine(output, "terminateur.txt"), "ligne\n'@\nfin") { Encoding = TextFileEncoding.Utf8Bom },
            new(Path.Combine(output, "dossier", "créé", "c.txt"), "parents créés"),
        };
        var plan = TestPlans.Plan(
            new PlanStep { Id = "files", Title = "Fichiers", Actions = [.. files] },
            TestPlans.Step(
                "copy",
                new WriteTextFileAction(Path.Combine(output, "conserve.txt"), "nouveau") { Overwrite = false },
                new WriteTextFileAction(Path.Combine(output, "lecture-seule.txt"), "nouveau"),
                new CreateDirectoryAction(Path.Combine(output, "vide", "imbriqué")),
                new CopyAction(source, Path.Combine(output, "copie")),
                new CopyAction(source, Path.Combine(output, "copie-plate")) { Recurse = false },
                new CopyAction(Path.Combine(source, "a.txt"), Path.Combine(output, "conserve.txt")) { Overwrite = false },
                new CopyAction(Path.Combine(source, "a.txt"), Path.Combine(output, "vide")) { IntoExistingFolder = true },
                new CopyAction(Path.Combine(source, "a.txt"), Path.Combine(output, "renommé")) { IntoExistingFolder = true },
                new DeletePathAction(doomed),
                new DeletePathAction(directory.Combine("absent"))));

        var run = Export(plan, directory);

        Assert.True(run.ExitCode == 0, run.ToString());
        foreach (var file in files)
        {
            Assert.Equal(TextFileEncodings.GetBytes(file.Content, file.Encoding), File.ReadAllBytes(file.Path));
        }

        Assert.Equal("ancien", File.ReadAllText(Path.Combine(output, "conserve.txt")));
        Assert.Equal("nouveau", File.ReadAllText(Path.Combine(output, "lecture-seule.txt")));
        Assert.True(Directory.Exists(Path.Combine(output, "vide", "imbriqué")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(output, "copie", "sous", "profond", "b.txt")));
        Assert.Equal(["sous"], Directory.EnumerateDirectories(Path.Combine(output, "copie")).Select(Path.GetFileName));
        Assert.True(File.Exists(Path.Combine(output, "copie-plate", "a.txt")));
        Assert.False(Directory.Exists(Path.Combine(output, "copie-plate", "sous")));
        Assert.False(Directory.Exists(doomed));
        Assert.True(File.Exists(Path.Combine(output, "vide", "a.txt")));
        Assert.True(File.Exists(Path.Combine(output, "renommé")));
    }

    [Fact]
    public void A_refused_deletion_is_a_warning_when_it_is_tolerated()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var full = directory.Combine("plein");
        Directory.CreateDirectory(Path.Combine(full, "reste"));
        var order = directory.Combine("ordre.log");
        BuildPlan Plan(bool tolerated) => TestPlans.Plan(TestPlans.Step("menage", new DeletePathAction(full) { Recurse = false, AllowFailure = tolerated }, Append(order, "suite")));

        var refused = Export(Plan(tolerated: false), directory);
        Assert.True(refused.ExitCode != 0, refused.ToString());
        Assert.Empty(Lines(order));

        var run = Export(Plan(tolerated: true), directory);
        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Contains($"{full} n'a pas pu être supprimé : ", run.Output);
        Assert.Contains("succès avec avertissements", run.Output);
        Assert.Equal(["suite"], Lines(order));
        Assert.True(Directory.Exists(full));
    }

    /// <remarks>Le code 3010 (redémarrage requis) n'est pas testable ici : Unix tronque les codes de sortie à 8 bits.</remarks>
    [Fact]
    public void Processes_get_exact_arguments_retries_success_codes_timeouts_and_tolerated_failures()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var counter = directory.Combine("compteur");
        var work = directory.Combine("travail");
        Directory.CreateDirectory(work);
        var values = ExportTestPlans.TrickyValues;
        var echo = values.Select((value, i) => new RunProcessAction(
            Shell,
            "-c " + CommandLine.QuoteAlways($"printf '%s' \"$1\" > '{directory.Combine("arg" + i)}'") + " sh " + CommandLine.QuoteAlways(value)));
        var plan = TestPlans.Plan(
            new PlanStep { Id = "arguments", Title = "Arguments", Actions = [.. echo] },
            TestPlans.Step(
                "options",
                Sh($"n=$(cat '{counter}' 2>/dev/null || echo 0); n=$((n+1)); echo $n > '{counter}'; [ $n -ge 3 ]") with { Retries = 2, RetryDelaySeconds = 0 },
                Sh("exit 3") with { SuccessExitCodes = [0, 3] },
                Sh("pwd > ../pwd.txt") with { WorkingDirectory = work },
                Sh("echo toléré; exit 7") with { AllowFailure = true },
                Sh("sleep 30") with { TimeoutSeconds = 1, AllowFailure = true }));

        var started = DateTime.UtcNow;
        var run = Export(plan, directory);

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(25), "Le délai maximal n'a pas arrêté le processus.");
        for (var i = 0; i < values.Length; i++)
        {
            Assert.Equal(values[i], File.ReadAllText(directory.Combine("arg" + i)));
        }

        Assert.Equal("3", File.ReadAllText(counter).Trim());
        Assert.Equal(work, File.ReadAllText(directory.Combine("pwd.txt")).Trim());
        Assert.Contains("code de sortie 7 ; dernières lignes : toléré — échec toléré.", run.Output);
        Assert.Contains("délai maximal dépassé (1 s) : processus arrêté — échec toléré.", run.Output);
        Assert.Contains("succès avec avertissements", run.Output);
    }

    [Fact]
    public void Sensitive_contents_come_from_the_content_directory_and_are_never_logged()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var output = directory.Combine("media");
        var unattend = new WriteTextFileAction(
            Path.Combine(output, "autounattend.xml"),
            $"<?xml version=\"1.0\"?>\r\n<Password>\r\n  <Value>{ExportTestPlans.Secret}</Value>\r\n</Password>\r\n")
        {
            Sensitive = true,
            Encoding = TextFileEncoding.Utf16LeBom,
        };
        var second = new WriteTextFileAction(Path.Combine(output, "sous", "autounattend.xml"), ExportTestPlans.Secret) { Sensitive = true };
        var plan = TestPlans.Plan(TestPlans.Step("unattend", unattend, second));
        var secrets = directory.Combine("secrets");
        PowerShellScriptExporter.WriteSensitiveContentFiles(plan, secrets);

        var run = Export(plan, directory, arguments: ["-SensitiveContentDirectory", secrets]);

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Equal(TextFileEncodings.GetBytes(unattend.Content, unattend.Encoding), File.ReadAllBytes(unattend.Path));
        Assert.Equal(Encoding.UTF8.GetBytes(ExportTestPlans.Secret), File.ReadAllBytes(second.Path));
        Assert.DoesNotContain(ExportTestPlans.Secret, run.Output + run.Errors);
        Assert.DoesNotContain(ExportTestPlans.Secret, File.ReadAllText(directory.Combine("journal.log")));

        Directory.Delete(output, recursive: true);
        var missing = Export(plan, directory);
        Assert.True(missing.ExitCode == 3, missing.ToString());
        Assert.Contains("-Sensitive1", missing.Output);
        Assert.False(File.Exists(unattend.Path));
    }

    [Fact]
    public void Dynamic_dism_and_powershell_actions_use_the_configured_tools()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var dism = directory.Combine("dism.sh");
        File.WriteAllText(dism, FakeDism.Replace("\r\n", "\n", StringComparison.Ordinal));
        MakeExecutable(dism);
        var mount = directory.Combine("montage");
        var marker = directory.Combine("powershell.txt");
        var plan = TestPlans.Plan(
            TestPlans.Step(
                "components",
                new RemoveCapabilitiesAction(mount, ["App.StepsRecorder", "Browser.*", "Media.*"]),
                new RemoveProvisionedAppxAction(mount, ["Microsoft.Bing*", "*Xbox*", "Nom[1]"]),
                new DisableFeaturesAction(mount, ["SMB1Protocol*"]) { RemovePayload = true },
                new RemoveDriversAction(mount, ["prnms*.inf", "oem9.inf"]),
                new RemovePackagesAction(mount, ["Absent*"]),
                new RemoveProvisionedAppxAction(mount, ["*Xbox*", "!Microsoft.XboxApp"]) { Protected = [new("l'impression", "Microsoft.XboxApp")] },
                new RemoveProvisionedAppxAction(mount, ["Absent*"]) { Returned = true },
                new RemoveProvisionedAppxAction(mount, ["*Xbox*"]) { Returned = true }),
            TestPlans.Step(
                "scripts",
                new PowerShellAction($"Set-Content -LiteralPath {PowerShellCode.Literal(marker)} -Value 'écrit' -Encoding utf8\r\nWrite-Output \"Bonjour l'équipe\"\r\nexit 0"),
                new PowerShellAction("Write-Output 'échec'\nexit 4") { AllowFailure = true },
                new PowerShellAction("Write-Output 'AVERTISSEMENT : service requis'\nexit 0"),
                // Le fichier temporaire garde les fins de ligne du script d'origine, comme avec l'exécuteur natif.
                new PowerShellAction("$texte = [System.IO.File]::ReadAllText($PSCommandPath)\nif ($texte.Contains(\"`r\")) { exit 7 }\nexit 0"),
                new PowerShellAction("$texte = [System.IO.File]::ReadAllText($PSCommandPath)\r\nif (-not $texte.Contains(\"`r`n\")) { exit 8 }\r\nexit 0")));
        var options = new ScriptExportOptions { RequireAdministrator = false, Tools = Tools(dism) };

        var run = Export(plan, directory, options);

        Assert.True(run.ExitCode == 0, run.ToString());
        var item = $"/Image:{mount} ";
        var tail = @" /English /LogPath:C:\NTLike\Logs\dism.log /ScratchDir:C:\NTLike\Scratch";
        Assert.Equal(
            [
                item + @"/Get-Capabilities /English /Format:List /LogPath:C:\NTLike\Logs\dism.log",
                item + "/Remove-Capability /CapabilityName:App.StepsRecorder~~~~0.0.1.0" + tail,
                item + "/Remove-Capability /CapabilityName:Media.WindowsMediaPlayer~~~~0.0.12.0" + tail,
                item + @"/Get-ProvisionedAppxPackages /English /LogPath:C:\NTLike\Logs\dism.log",
                item + "/Remove-ProvisionedAppxPackage /PackageName:Microsoft.BingNews_1.0_x64__8wekyb3d8bbwe" + tail,
                item + "/Remove-ProvisionedAppxPackage /PackageName:Microsoft.XboxApp_1.0_x64__8wekyb3d8bbwe" + tail,
                item + @"/Get-Features /English /Format:List /LogPath:C:\NTLike\Logs\dism.log",
                item + "/Disable-Feature /FeatureName:SMB1Protocol /Remove" + tail,
                item + "/Disable-Feature /FeatureName:SMB1Protocol-Client /Remove" + tail,
                item + @"/Get-Drivers /English /Format:List /LogPath:C:\NTLike\Logs\dism.log",
                item + "/Remove-Driver /Driver:oem3.inf" + tail,
                item + "/Remove-Driver /Driver:oem9.inf" + tail,
                item + @"/Get-Packages /English /Format:List /LogPath:C:\NTLike\Logs\dism.log",
                item + @"/Get-ProvisionedAppxPackages /English /LogPath:C:\NTLike\Logs\dism.log",
                item + @"/Get-ProvisionedAppxPackages /English /LogPath:C:\NTLike\Logs\dism.log",
                item + @"/Get-ProvisionedAppxPackages /English /LogPath:C:\NTLike\Logs\dism.log",
                item + "/Remove-ProvisionedAppxPackage /PackageName:Microsoft.XboxApp_1.0_x64__8wekyb3d8bbwe" + tail,
            ],
            Lines(directory.Combine("calls.log")));
        Assert.Contains("Conservé pour l'impression : Microsoft.XboxApp.", run.Output);
        Assert.Contains("Rien n'est revenu parmi les applications provisionnées.", run.Output);
        Assert.Contains("Revenus ou restés après les ajouts, retirés : Microsoft.XboxApp", run.Output);
        Assert.Contains("Motifs sans correspondance : Browser.*.", run.Output);
        Assert.Contains("(erreur DISM 0x80070005)", run.Output);
        Assert.Contains("Aucun élément ne correspond aux motifs « Absent* » parmi les paquets", run.Output);
        Assert.Contains("Bonjour l'équipe", run.Output);
        Assert.Single(run.Output.Split('\n'), l => l.Contains("AVERTISSEMENT : service requis", StringComparison.Ordinal));
        Assert.Contains("code de sortie 4 ; dernières lignes : échec — échec toléré.", run.Output);
        Assert.Equal("écrit", File.ReadAllText(marker).Trim());
        Assert.Single(Directory.GetFiles(directory.Combine("temp")));
    }

    [Fact]
    public void Dism_output_of_a_powershell_script_is_parsed_and_sensitive_copies_are_not_logged()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var source = directory.Combine("source.xml");
        File.WriteAllText(source, $"<Password>{ExportTestPlans.Secret}</Password>");
        var target = directory.Combine("media", "unattend.xml");
        const string dismLines = "Write-Output '[==========                 18.0%                          ]'\nWrite-Output 'Error: 0x800f0950'\nWrite-Output 'Sources introuvables'\nexit 1";
        var plan = TestPlans.Plan(
            TestPlans.Step("copy", new CopyAction(source, target) { Sensitive = true }),
            TestPlans.Step(
                "dism",
                new PowerShellAction(dismLines) { Description = "Avec analyse", AllowFailure = true, OutputKind = ProcessOutputKind.Dism },
                new PowerShellAction(dismLines) { Description = "Sans analyse", AllowFailure = true }));

        var run = Export(plan, directory);

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Contains("Avec analyse : code de sortie 1 (erreur DISM 0x800f0950) ; dernières lignes : Error: 0x800f0950 | Sources introuvables — échec toléré.", run.Output);
        Assert.Contains("Sans analyse : code de sortie 1 ; dernières lignes : [==========                 18.0%                          ] | Error: 0x800f0950 | Sources introuvables — échec toléré.", run.Output);
        Assert.Equal(File.ReadAllText(source), File.ReadAllText(target));
        var journal = File.ReadAllText(directory.Combine("journal.log"));
        Assert.Contains($"Copié : {source} -> {target} (contenu sensible non journalisé)", journal);
        Assert.Single(journal.Split('\n'), l => l.Contains("18.0%", StringComparison.Ordinal) && l.Contains("[SORTIE]", StringComparison.Ordinal));
        Assert.DoesNotContain(ExportTestPlans.Secret, run.Output + run.Errors + journal);
    }

    [Fact]
    public void Output_is_split_into_lines_like_the_native_executor()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var cases = OutputLineSplitterTests.Cases.Select(row => (Text: (string)row[0], Dism: (bool)row[1], Lines: (IReadOnlyList<string>)(string[])row[2])).ToList();

        // Combinaisons tirées au sort (graine fixe), comparées au découpage natif.
        var random = new Random(20261222);
        string[] parts = ["a", " ", "\t", "\r", "\n", "\r\n", "]", "Error: 87", OutputLineSplitterTests.Bar10, OutputLineSplitterTests.Bar100];
        for (var i = 0; i < 200; i++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(2, 9)).Select(_ => parts[random.Next(parts.Length)]));
            var dism = random.Next(3) > 0;
            cases.Add((text, dism, OutputLineSplitterTests.Split(dism, text)));
        }

        var script = new StringBuilder(EmbeddedTemplates.ReadText(PowerShellScriptExporter.PreludeTemplate).TrimStart('\uFEFF')).Append("""

            function Test-Split {
                param([string]$Text, [string]$OutputKind, [int]$Size)
                $reader = New-Object System.IO.StringReader('')
                $stream = New-NtlOutputStream -Reader $reader -OutputKind $OutputKind
                $all = New-Object System.Collections.Generic.List[string]
                for ($i = 0; $i -lt $Text.Length; $i += $Size) {
                    foreach ($line in (Split-NtlOutput -Stream $stream -Text $Text.Substring($i, [Math]::Min($Size, $Text.Length - $i)))) {
                        $all.Add($line)
                    }
                }
                if ($stream['Line'].Length -gt 0) {
                    $all.Add($stream['Line'])
                }
                Write-Output (($all | ForEach-Object { '<' + $_ + '>' }) -join '')
            }

            """);
        foreach (var (text, dism, _) in cases)
        {
            var value = $"([System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('{Convert.ToBase64String(Encoding.UTF8.GetBytes(text))}')))";
            foreach (var size in new[] { 4096, 1, 7 })
            {
                script.AppendLine($"Test-Split -Text {value} -OutputKind {(dism ? "Dism" : "Plain")} -Size {size}");
            }
        }

        var run = Run(script.ToString(), directory, []);

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Equal(
            cases.SelectMany(c => Enumerable.Repeat(string.Concat(c.Lines.Select(l => $"<{l}>")), 3)),
            run.Output.TrimEnd('\n').Split('\n'));
    }

    [Fact]
    public void Dism_progress_is_displayed_as_it_arrives_and_the_final_message_is_logged_alone()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        string[] bars = [OutputLineSplitterTests.Bar10, OutputLineSplitterTests.Bar55];
        var command = string.Concat(bars.Select((bar, i) =>
                          $"printf '\\r{bar.Replace("%", "%%", StringComparison.Ordinal)}'; "
                          + $"n=0; while [ ! -e ack{i} ]; do n=$((n+1)); [ $n -gt 200 ] && exit 9; sleep 0.05; done; "))
                      + $"printf '\\r{OutputLineSplitterTests.Bar100.Replace("%", "%%", StringComparison.Ordinal)} Terminé.\\r\\n'";
        var plan = TestPlans.Plan(TestPlans.Step("dism", Sh(command) with { OutputKind = ProcessOutputKind.Dism, WorkingDirectory = directory.FullName, TimeoutSeconds = 60 }));
        var script = new PowerShellScriptExporter().Export(plan, new ScriptExportOptions { RequireAdministrator = false, Tools = Tools() });

        // Chaque état affiché crée l'accusé de réception que le programme attend avant d'écrire la suite.
        script = InsertBeforePlan(script, $$"""
            $script:Received = 0
            function Write-Progress {
                param([string]$Activity, [string]$Status, [int]$PercentComplete, [switch]$Completed)
                if (-not $Completed) {
                    Write-Host ('PROGRESSION ' + $Status)
                    [System.IO.File]::WriteAllText('{{directory.FullName}}/ack' + $script:Received, '')
                    $script:Received++
                }
            }
            """);

        var run = RunLocal(script, directory);

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Equal(
            ["PROGRESSION 10.0 %", "PROGRESSION 55.5 %", "PROGRESSION 100.0 %"],
            run.Output.Split('\n').Where(l => l.StartsWith("PROGRESSION", StringComparison.Ordinal)));
        Assert.Contains("\n    Terminé.\n", run.Output);
        Assert.DoesNotContain("====", File.ReadAllText(directory.Combine("journal.log")).Split("> /bin/sh", StringSplitOptions.None)[^1].Split('\n', 2)[1]);
    }

    [Fact]
    public void Talkative_program_does_not_prevent_the_timeout()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var plan = TestPlans.Plan(TestPlans.Step(
            "bavard",
            Sh("i=0; while [ $i -lt 300 ]; do echo ligne $i; i=$((i+1)); sleep 0.05; done") with { TimeoutSeconds = 1 }));

        var run = Export(plan, directory);

        Assert.True(run.ExitCode == 1, run.ToString());
        Assert.Contains("délai maximal dépassé (1 s) : processus arrêté", run.Output);
        Assert.DoesNotContain("ligne 200", run.Output);
    }

    /// <summary>DISM factice : consigne ses arguments et simule les listes (/Format:List) et les suppressions.</summary>
    private const string FakeDism = """
        #!/bin/sh
        echo "$*" >> "$(dirname "$0")/calls.log"
        case "$*" in
          *Get-Capabilities*) cat <<'LIST'
        Deployment Image Servicing and Management tool
        Version: 10.0.26100.1

        Capability listing:

        Capability Identity : App.StepsRecorder~~~~0.0.1.0
        State : Installed

        Capability Identity : Browser.InternetExplorer~~~~0.0.11.0
        State : Not Present

        Capability Identity : Media.WindowsMediaPlayer~~~~0.0.12.0
        State : Installed

        The operation completed successfully.
        LIST
            ;;
          *Get-ProvisionedAppxPackages*) cat <<'LIST'
        DisplayName : Microsoft.BingNews
        Version : 1.0
        PackageName : Microsoft.BingNews_1.0_x64__8wekyb3d8bbwe

        Displayname : Microsoft.XboxApp
        PackageName : Microsoft.XboxApp_1.0_x64__8wekyb3d8bbwe

        DisplayName : Nom1
        PackageName : Nom1_1.0_neutral__abc
        LIST
            ;;
          *Get-Features*) cat <<'LIST'
        Feature Name : SMB1Protocol
        State : Enabled

        Feature Name : SMB1Protocol-Client
        State : Disabled

        Feature Name : SMB1Protocol-Server
        State : Disabled with Payload Removed
        LIST
            ;;
          *Get-Drivers*) cat <<'LIST'
        Published Name : oem3.inf
        Original File Name : prnms001.inf
        Inbox : No

        Published Name : oem4.inf
        Original File Name : prnms009.inf
        Inbox : Yes

        Published Name : oem9.inf
        Original File Name : netwtw.inf
        Inbox : No
        LIST
            ;;
          *Get-Packages*) cat <<'LIST'
        Package Identity : Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.1.1.1
        State : Installed
        LIST
            ;;
          *Remove-ProvisionedAppxPackage*Xbox*) echo "Error: 0x80070005"; exit 5 ;;
          *Remove-Capability*) echo '[==========================100.0%==========================]'; echo 'The operation completed successfully.' ;;
        esac
        exit 0
        """;

    /// <summary>DISM ne liste pas « Connexion Bureau à distance », mais la décrit et la désactive par son nom.</summary>
    [Theory]
    [InlineData("Microsoft-RemoteDesktop*", "Enabled", 1)]
    [InlineData("Microsoft-RemoteDesktopConnection", "Disabled", 0)]
    [InlineData("Microsoft-RemoteDesktopConnection", null, 0)]
    public void Feature_dism_never_lists_is_turned_off_by_its_name(string pattern, string? state, int disabled)
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var dism = directory.Combine("dism.sh");
        var information = directory.Combine("information.txt");
        File.WriteAllText(information, DismSamples.Read("get-featureinfo.txt").Replace("State : Enabled", "State : " + state, StringComparison.Ordinal));
        File.WriteAllText(dism, $$"""
            #!/bin/sh
            case "$*" in
              *Get-Features*) printf 'Feature Name : TelnetClient\nState : Enabled\n' ;;
              *Get-FeatureInfo*) {{(state is null ? "echo 'Error: 0x800f080c'; exit 12" : $"cat '{information}'")}} ;;
              *Disable-Feature*) echo "$*" >> '{{directory.Combine("desactivees.log")}}' ;;
            esac
            exit 0
            """.Replace("\r\n", "\n", StringComparison.Ordinal));
        MakeExecutable(dism);

        var run = Export(TestPlans.Plan(TestPlans.Step("features", new DisableFeaturesAction(directory.Combine("montage"), [pattern]))), directory, new ScriptExportOptions { RequireAdministrator = false, Tools = Tools(dism) });

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Equal(disabled == 0, run.Output.Contains("Aucun élément ne correspond", StringComparison.Ordinal));
        Assert.Equal(disabled, File.Exists(directory.Combine("desactivees.log")) ? Lines(directory.Combine("desactivees.log")).Count(l => l.Contains("/FeatureName:Microsoft-RemoteDesktopConnection ", StringComparison.Ordinal)) : 0);
    }

    /// <summary>Comme la construction par NTLike : un pilote refusé est dit, et la suite se fait ; une réponse coupée reste un échec.</summary>
    [Theory]
    [InlineData(2, 0)]
    [InlineData(3, 1)]
    public void Refused_driver_does_not_stop_the_script(int announced, int exitCode)
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var dism = directory.Combine("dism.sh");
        File.WriteAllText(dism, $$"""
            #!/bin/sh
            printf '%s\n' 'Installing 1 of {{announced}} - D:\p\a.inf: The driver package was successfully installed.'
            printf '%s\n' 'Installing 2 of {{announced}} - D:\p\b.inf: Error - An error occurred. The driver package could not be installed.'
            echo 'Error: 50'
            exit 50
            """.Replace("\r\n", "\n", StringComparison.Ordinal));
        MakeExecutable(dism);
        var order = directory.Combine("ordre.log");
        var plan = TestPlans.Plan(TestPlans.Step("drivers", new RunProcessAction(dism, @"/Add-Driver /Driver:D:\p") { OutputKind = ProcessOutputKind.Dism }, Append(order, "suite")));

        var run = Export(plan, directory, new ScriptExportOptions { RequireAdministrator = false, Tools = Tools(dism) });

        Assert.True(run.ExitCode == exitCode, run.ToString());
        Assert.Equal(exitCode == 0, run.Output.Contains(@"Pilote refusé par DISM : D:\p\b.inf (50)", StringComparison.Ordinal));
        Assert.Equal(exitCode == 0, File.Exists(order));
    }

    /// <summary>Retirer une version d'un paquet peut retirer l'autre : dism.exe ne la trouve plus.</summary>
    [Theory]
    [InlineData("Removed", true)]
    [InlineData("Installed", false)]
    public void Package_removed_with_another_one_is_not_a_failure(string after, bool expected)
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var dism = directory.Combine("dism.sh");
        File.WriteAllText(dism, $$"""
            #!/bin/sh
            seen="$(dirname "$0")/seen"
            case "$*" in
              *Get-Packages*)
                printf 'Package Identity : Fond~~amd64~~1.1742\nState : %s\n\n' "$([ -f "$seen" ] && echo Removed || echo Staged)"
                printf 'Package Identity : Fond~~amd64~~1.6584\nState : %s\n' "$([ -f "$seen" ] && echo {{after}} || echo Installed)" ;;
              *Remove-Package*1742*) touch "$seen" ;;
              *Remove-Package*) echo 'Error: 0x800f0805'; exit 5 ;;
            esac
            exit 0
            """.Replace("\r\n", "\n", StringComparison.Ordinal));
        MakeExecutable(dism);
        var plan = TestPlans.Plan(TestPlans.Step("components", new RemovePackagesAction(directory.Combine("montage"), ["Fond~*"])));

        var run = Export(plan, directory, new ScriptExportOptions { RequireAdministrator = false, Tools = Tools(dism) });

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Equal(expected, run.Output.Contains("Déjà retiré avec un autre paquet : Fond~~amd64~~1.6584.", StringComparison.Ordinal));
        Assert.Contains(expected ? "2 éléments retirés." : "1 élément retiré, 1 en échec.", run.Output);
    }

    /// <summary>« !dossier\enfant » reste dans l'image quand « dossier » est supprimé ; tout le reste du dossier part.</summary>
    [Fact]
    public void Kept_content_of_a_removed_folder_stays_in_the_image()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        foreach (var file in new[] { "Web/4K/a.jpg", "Web/Screen/b.jpg", "Web/Screen/Thème/c.jpg", "Web/d.txt", "Web/Wallpaper/img0.jpg", "Web/Wallpaper/img1.jpg", "Aide/e.txt" })
        {
            var path = directory.Combine("image", file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "x");
        }

        var preset = new Preset();
        preset.Components.RemovePaths = ["Web", @"!web\Screen\", @"! Web\Wallpaper\img0.*", @"!Web\absent"];
        var step = Assert.Single(SystemContentPlanner.Remove(Ntlike.Core.Tests.TestSupport.TestContexts.Create(preset)));
        var action = Assert.IsType<PowerShellAction>(Assert.Single(step.Actions));
        action = action with { Script = action.Script.Replace(@"C:\NTLike\Mount\Install", directory.Combine("image"), StringComparison.Ordinal) };

        var run = Export(TestPlans.Plan(TestPlans.Step("retrait", action)), directory, new ScriptExportOptions { RequireAdministrator = false, Tools = Tools() });

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Equal(
            ["Aide/e.txt", "Web/Screen/Thème/c.jpg", "Web/Screen/b.jpg", "Web/Wallpaper/img0.jpg"],
            Directory.GetFiles(directory.Combine("image"), "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(directory.Combine("image"), f)).Order(StringComparer.Ordinal));
        Assert.False(Directory.Exists(directory.Combine("image", "Web", "4K")));
    }
}
