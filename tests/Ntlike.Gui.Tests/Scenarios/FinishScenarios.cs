using Ntlike.App.Services;
using Ntlike.App.Services.Finish;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Trials;
using Ntlike.Core.Validation;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>États des pages « Images de démarrage », « Sortie » et « Appliquer » que les scénarios communs ne montrent pas.</summary>
internal sealed class FinishScenarios : IGuiScenarioSource
{
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 14, 5, 0, TimeSpan.FromHours(1));

    public IReadOnlyList<Type> Pages => [typeof(BootImageViewModel), typeof(OutputViewModel), typeof(WorkspaceViewModel), typeof(ApplyViewModel)];

    public IEnumerable<GuiScenario> Scenarios =>
    [
        // Options de sortie et de démarrage remplies, avec des combinaisons à corriger ; simulation terminée.
        new("finition", static (host, dism) =>
        {
            var preset = PresetTemplates.Create("windows11-pro-allege");
            preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes\Stockage", Targets = ImageTargets.All });
            preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes\Reseau", Targets = ImageTargets.Boot });
            preset.Drivers.RemoveDrivers.Add("ancien*.inf");
            preset.Drivers.RemoveDriverTargets = ImageTargets.Install | ImageTargets.WinRE;
            preset.Updates.Packages.Add(new UpdatePackage { Path = @"D:\MisesAJour\kb5050009-safeos.cab", Targets = ImageTargets.WinRE });
            preset.BootImage.Enabled = true;
            preset.BootImage.ProcessWinPE = false;
            preset.BootImage.BypassHardwareRequirements = true;
            preset.Output.Renames.Add(new EditionRename { Index = 6, Name = "Windows 11 Poste standard", Description = "Configuration du service informatique" });
            preset.Output.Renames.Add(new EditionRename { Index = 9, Name = "Windows 11 Poste nomade" });
            preset.Output.RemoveOtherEditions = true;
            preset.Output.Compression = CompressionKind.Recovery;
            preset.Output.SplitImage = true;
            preset.Output.CreateIso = true;
            preset.Output.IsoPath = @"{output}\Poste-standard-2026.iso";
            preset.Output.IsoLabel = "Poste standard 2026";
            preset.Output.IsoBootMode = IsoBootMode.UefiOnly;
            preset.Output.IsoBootCertificate = IsoBootCertificate.UefiCa2023;
            preset.Output.IsoNoPrompt = true;
            preset.Output.VirtualDisk.Enabled = true;
            preset.Output.VirtualDisk.Path = @"{output}\poste-standard.vhdx";
            preset.Output.VirtualDisk.SizeGb = 127;
            preset.Output.VirtualDisk.EditionIndex = 1;
            host.Session.LoadPreset(preset, @"C:\Presets\poste-standard.ntlike.json");
            SampleImage.Mount(host, dism);
            ShowRun(host, RunStage.Succeeded);
        }),

        // Exécution en cours : image montée, sortie de DISM, avancement.
        new("execution", static (host, _) =>
        {
            OpenIso(host);
            host.Get<ApplyViewModel>().ShowOutput = true;
            ShowRun(host, RunStage.Running);
        }),

        // Exécution arrêtée sur une erreur, avec reprise possible.
        new("echec", static (host, _) =>
        {
            OpenIso(host);
            ShowRun(host, RunStage.Failed);
        }),

        // Construction interrompue par une fermeture brutale.
        new("interrompue", static (host, _) =>
        {
            OpenIso(host);
            AddBuild(host, BuildState.Running, Start, "Mise à jour du poste standard des salles de formation");
        }),

        // La même, au-dessus des constructions faites avant elle.
        new("constructions", static (host, _) =>
        {
            OpenIso(host);
            AddBuild(host, BuildState.Running, Start, "Poste standard");
            AddBuild(host, BuildState.Succeeded, Start.AddDays(-1), "Poste standard");
            AddBuild(host, BuildState.Failed, Start.AddDays(-2), "Mise à jour du poste standard des salles de formation du bâtiment nord");
            AddBuild(host, BuildState.Abandoned, Start.AddDays(-2.5), "Poste standard");
            var tried = AddBuild(host, BuildState.CompletedWithErrors, Start.AddDays(-9), "Serveur de fichiers");
            host.Get<TrialStore>().Save(TrialSamples.Report("20261213-214000-EEEEEE", Start.AddDays(-9), tried), host.Get<BuildService>().Layout);
            host.Get<ApplyViewModel>().SelectedTab = ApplyViewModel.HistoryTab;
        }),

        // Construction en échec avant la fermeture de NTLike : elle se reprend depuis sa ligne.
        new("reprise", static (host, _) =>
        {
            OpenIso(host);
            AddBuild(host, BuildState.Failed, Start, "Mise à jour du poste standard des salles de formation du bâtiment nord");
            AddBuild(host, BuildState.Succeeded, Start.AddDays(-1), "Poste standard");
            AddBuild(host, BuildState.Cancelled, Start.AddDays(-2), "Poste standard");
            host.Get<ApplyViewModel>().SelectedTab = ApplyViewModel.HistoryTab;
        }),

        // Exécution arrêtée par les vérifications qui la précèdent.
        new("verifications", static (host, _) =>
        {
            OpenIso(host);
            ShowRun(host, RunStage.ChecksFailed);
        }),

        // Deux éditions et WinRE : tous les choix d'une exécution.
        new("editions", static (host, _) =>
        {
            OpenIso(host);
            host.Session.LoadPreset(new Preset { Name = "Deux éditions", BootImage = { ServiceWinRE = true } }, null);
            host.Session.SelectedIndexes.Add(host.Session.Editions.First(e => e.Index != 6).Index);
            host.Get<ApplyViewModel>().ServiceWinREPerEdition = true;
        }),
    ];

    /// <summary>Écrit le journal d'une construction dans l'espace de travail, comme le moteur.</summary>
    /// <returns>Identifiant de la construction.</returns>
    private static string AddBuild(TestHost host, BuildState state, DateTimeOffset date, string preset)
    {
        var build = host.Get<BuildService>();
        var name = host.Session.Preset.Name;
        host.Session.Preset.Name = preset;
        var journal = BuildJournal.For(build.CreatePreviewPlan(build.CreateRequest(date)));
        host.Session.Preset.Name = name;
        var stop = state is BuildState.Succeeded or BuildState.CompletedWithErrors ? journal.Steps.Count : journal.Steps.FindIndex(s => s.Phase == PlanPhase.Registry);
        foreach (var step in journal.Steps.Take(stop))
        {
            step.State = JournalStepState.Succeeded;
        }

        if (stop < journal.Steps.Count)
        {
            journal.Steps[stop].State = state == BuildState.Running ? JournalStepState.Running : JournalStepState.Pending;
        }

        (journal.State, journal.Updated, journal.Seconds) = (state, date.AddMinutes(48), 2880);
        journal.Logs.Add($@"C:\NTLike\Logs\ntlike-{date:yyyyMMdd-HHmmss}.log");
        journal.Report = state is BuildState.Running or BuildState.Abandoned ? null : journal.Folder + @"\rapport.html";
        if (state is BuildState.Succeeded or BuildState.CompletedWithErrors)
        {
            journal.Outputs.Add(new JournalOutput("ISO", @"C:\NTLike\Output\Poste-standard-2026.iso", 5_600_000_000));
        }

        new BuildJournals(host.Get<IFileSystem>()).Save(journal);
        return journal.Id;
    }

    private enum RunStage
    {
        Running,
        Failed,
        ChecksFailed,
        Succeeded,
    }

    /// <summary>Source ISO : contrairement à un dossier de support, elle n'a pas besoin d'exister pour construire le plan.</summary>
    private static void OpenIso(TestHost host)
    {
        host.Session.LoadPreset(PresetTemplates.Create("windows11-pro-allege"), @"C:\Presets\poste-standard.ntlike.json");
        host.Session.SourcePath = @"D:\ISO\Win11_24H2_French_x64.iso";
        foreach (var edition in SampleImage.Editions())
        {
            host.Session.Editions.Add(edition);
        }

        host.Session.SelectedIndexes.Add(6);
    }

    /// <summary>
    /// Affiche une exécution sans rien exécuter : le suivi reçoit les mêmes notifications que du moteur, sur un plan construit
    /// par les vrais planificateurs.
    /// </summary>
    private static void ShowRun(TestHost host, RunStage stage)
    {
        var plan = host.Get<BuildService>().CreatePreviewPlan();
        var runs = host.Get<PlanRunService>();
        var options = new PlanRunOptions
        {
            Artifacts =
            [
                new RunArtifact("Image d'installation", @"C:\NTLike\Media\sources\install.wim"),
                new RunArtifact("ISO", @"C:\NTLike\Output\Poste-standard-2026.iso"),
            ],
        };
        var run = new PlanRun(plan, options, Start, @"C:\NTLike\Logs\ntlike-20261222-140500.log");
        runs.Current = run;
        runs.IsRunning = stage == RunStage.Running;

        var results = new List<StepResult>();
        if (stage == RunStage.ChecksFailed)
        {
            var checks = new PlanStep { Id = PlanExecutor.ChecksStepId, Title = "Vérifications", Phase = PlanPhase.Prepare };
            string[] problems = ["Le jeton de l'API n'est pas accepté par FOG.", "La clé SSH de fog.exemple.fr a changé."];
            string[] warnings = [@"Espace libre sur C: : 41,2 Go, environ 58 Go nécessaires."];
            run.OnWarning(warnings[0]);
            run.OnStepStarted(checks);
            run.OnStepCompleted(checks, StepOutcome.Failed, TimeSpan.FromSeconds(6), string.Join(Environment.NewLine, problems), warnings);
            foreach (var step in plan.Steps)
            {
                run.OnStepCompleted(step, StepOutcome.NotRun, TimeSpan.Zero, null, []);
            }

            End(new ExecutionResult
            {
                Duration = TimeSpan.FromSeconds(6),
                Error = string.Join(" ", problems),
                ErrorCode = ExecutionErrorCodes.ChecksFailed,
                FailedStepId = checks.Id,
                ResumeStepId = plan.Steps[0].Id,
            });
            return;
        }

        var stopAt = stage == RunStage.Succeeded ? plan.Steps.Count : plan.Steps.FindIndex(s => s.Phase == PlanPhase.Registry);
        for (var i = 0; i < stopAt; i++)
        {
            var step = plan.Steps[i];
            run.OnStepStarted(step);
            foreach (var action in step.Actions)
            {
                run.OnActionStarted(step, action);
            }

            if (step.Phase == PlanPhase.Mount)
            {
                run.OnOutput("> dism.exe /English /Mount-Image /ImageFile:C:\\NTLike\\Media\\sources\\install.wim /Index:6 /MountDir:C:\\NTLike\\Mount\\Install");
                run.OnOutput("Deployment Image Servicing and Management tool");
                run.OnOutput("Version: 10.0.26100.1150");
                run.OnOutput("Mounting image");
                run.OnOutput("The operation completed successfully.");
            }

            var warnings = new List<string>();
            if (step.Phase == PlanPhase.RemoveComponents && results.All(r => r.Warnings.Count == 0))
            {
                warnings.Add("Aucune application ne correspond au motif « Clipchamp.Clipchamp* ».");
                run.OnWarning(warnings[0]);
            }

            var result = new StepResult
            {
                StepId = step.Id,
                Title = step.Title,
                Outcome = warnings.Count > 0 ? StepOutcome.SucceededWithWarnings : StepOutcome.Succeeded,
                Duration = TimeSpan.FromSeconds(step.IsLongRunning ? 154 : 3),
            };
            result.Warnings.AddRange(warnings);
            results.Add(result);
            run.OnStepCompleted(step, result.Outcome, result.Duration, null, warnings);
        }

        if (stage == RunStage.Succeeded)
        {
            const string report = @"C:\NTLike\Output\Poste standard.rapport";
            host.Get<IFileSystem>().WriteAllText(report + ".json", new BuildReport
            {
                Id = "20261222-140500-3F2A91",
                Images = [new ReportImage("Windows 11 Professionnel") { BytesBefore = 17_825_792_000, BytesAfter = 13_314_398_617 }],
                Sections =
                [
                    new ReportSection(ReportSections.Components, "Composants",
                    [
                        .. Enumerable.Range(0, 42).Select(i => new ReportEntry(ReportSections.Components, ReportStatus.Removed, $"Application {i}")),
                        new ReportEntry(ReportSections.Components, ReportStatus.Returned, "Microsoft.Windows.DevHome"),
                    ]),
                    new ReportSection(ReportSections.Drivers, "Pilotes", [.. Enumerable.Range(0, 18).Select(i => new ReportEntry(ReportSections.Drivers, ReportStatus.Added, $"pilote{i}.inf"))]),
                ],
            }.ToJson(), TextFileEncoding.Utf8);
            End(new ExecutionResult { Success = true, Completed = true, Duration = TimeSpan.FromMinutes(47.5), ReportFile = report + ".html" });
            return;
        }

        var current = plan.Steps[stopAt];
        run.OnStepStarted(current);
        run.OnActionStarted(current, current.Actions[^1]);
        run.OnOutput("[===========42.0%              ]");
        run.OnProgress(42);
        if (stage == RunStage.Running)
        {
            run.Duration = new TimeSpan(0, 18, 4);
            return;
        }

        const string error = "reg.exe a renvoyé le code 1 (0x1) : Erreur : accès refusé. Dernières lignes : « ERROR: Access is denied. »";
        run.OnStepCompleted(current, StepOutcome.Failed, TimeSpan.FromSeconds(12), error, []);
        for (var i = stopAt + 1; i < plan.Steps.Count; i++)
        {
            run.OnStepCompleted(plan.Steps[i], StepOutcome.NotRun, TimeSpan.Zero, null, []);
        }

        End(new ExecutionResult
        {
            Duration = TimeSpan.FromMinutes(18.2),
            Error = $"Étape {stopAt + 1} « {current.Title} » : {error}",
            ErrorCode = ExecutionErrorCodes.StepFailed,
            FailedStepId = current.Id,
            ResumeStepId = PlanScopes.SafeResumeStepId(plan, current.Id),
        });

        void End(ExecutionResult result)
        {
            result.Steps.AddRange(results);
            run.Complete(result);
            runs.History.Add(new PlanRunSummary(run.StartedAt, run.Title, run.StateText, run.State, FinishText.Duration(run.Duration), run.LogFile));
            runs.History.Add(new PlanRunSummary(Start.AddMinutes(-9), run.Title, "Simulation réussie", PlanRunState.Succeeded, "2 s", null));
        }
    }
}
