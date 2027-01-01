using System.ComponentModel;
using System.Globalization;
using Ntlike.Cli.Commands.Compose;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Compose;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Build;

/// <summary>Construit l'image : planification, confirmation, exécution, compte rendu.</summary>
internal sealed class BuildCommand(
    IAnsiConsole console,
    ErrorConsole errors,
    IHostEnvironment host,
    PlanPreparer preparer,
    PlanRunner runner,
    IFileSystem files,
    LinuxHostTrust linux,
    PresetWriter presets,
    Composers composers,
    IEnumerable<ISecretProtector> protectors) : AsyncCommand<BuildCommand.Settings>
{
    internal sealed class Settings : BuildSettings
    {
        [CommandOption("--what-if")]
        [Description("Simule : aucune action n'est exécutée.")]
        public bool WhatIf { get; set; }

        [CommandOption("-y|--yes")]
        [Description("Sans confirmation.")]
        public bool Yes { get; set; }

        [CommandOption("--verbose")]
        [Description("Affiche les actions et la sortie des programmes.")]
        public bool Verbose { get; set; }

        [CommandOption("--log <FICHIER>")]
        [Description("Journal. Par défaut : Logs\\ntlike-<date>.log dans l'espace de travail.")]
        public string? LogFile { get; set; }

        [CommandOption("--continue-on-error")]
        [Description("Poursuit après une étape en échec (code de sortie 7).")]
        public bool ContinueOnError { get; set; }

        [CommandOption("--start-at <ETAPE>")]
        [Description("Reprend à cette étape (identifiant affiché par « ntlike plan »).")]
        public string? StartAt { get; set; }

        [CommandOption("--resume-in-open-scopes")]
        [Description("Avec --start-at : l'image est toujours montée.")]
        public bool ResumeInOpenScopes { get; set; }

        [CommandOption("--resume")]
        [Description("Continue la construction arrêtée de l'espace de travail.")]
        public bool Resume { get; set; }

        [CommandOption("--restart")]
        [Description("Abandonne la construction interrompue de l'espace de travail et recommence.")]
        public bool Restart { get; set; }

        [CommandOption("--keep-temp")]
        [Description("Conserve les scripts temporaires.")]
        public bool KeepTemporaryFiles { get; set; }

        [CommandOption("--processors <NOMBRE>")]
        [Description("Processeurs laissés aux programmes lancés. Par défaut : tous.")]
        public int? Processors { get; set; }

        [CommandOption("--strict")]
        [Description("Refuse de construire avec des avertissements.")]
        public bool Strict { get; set; }

        [CommandOption("--allow-errors")]
        [Description("Construit malgré les erreurs de planification.")]
        public bool AllowErrors { get; set; }

        public override ValidationResult Validate() =>
            Processors < 1
                ? ValidationResult.Error("--processors : 1 au moins.")
                : ResumeInOpenScopes && string.IsNullOrWhiteSpace(StartAt)
                ? ValidationResult.Error("--resume-in-open-scopes s'utilise avec --start-at.")
                : new[] { Resume, Restart, WhatIf, !string.IsNullOrWhiteSpace(StartAt) }.Count(o => o) > 1 && (Resume || Restart)
                    ? ValidationResult.Error("--resume, --restart, --start-at et --what-if ne se combinent pas.")
                    : base.Validate();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        BuildJournal? stopped = null, earlier = null;
        if (!settings.WhatIf)
        {
            var preset = PresetFiles.Load(settings.PresetPath).Preset;
            if (preset.System == PresetSystem.Windows)
            {
                host.RequireElevatedWindows("La construction d'une image", "Ailleurs : --what-if, ou « ntlike export-script ».");
            }

            Confirmation.EnsurePossible(console, settings.Yes, "Ajoutez --yes pour construire sans confirmation, ou --what-if pour simuler.");
            var workspace = HostPaths.Workspace(settings.Workspace, preset, host.IsWindows);
            stopped = await FindStoppedAsync(settings, workspace, preset.Name, cancellationToken).ConfigureAwait(false);
            if (stopped is not null && CompositionStore.OwnerOf(stopped, composers.Store(workspace).List()) is { } composition)
            {
                // Refait depuis le preset seul, son plan n'aurait ni ses mises à jour, ni son contrôle, ni son essai : une autre image serait publiée.
                return await ResumeCompositionAsync(context, settings, workspace, composition, cancellationToken).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(settings.StartAt))
            {
                earlier = runner.Journals.LastOf(HostPaths.Workspace(settings.Workspace, preset, host.IsWindows), preset.Name, HostPaths.ToAbsolute(settings.PresetPath), settings.ToRequest().SourcePath);
            }
        }

        // Une reprise garde les fichiers de la construction interrompue : le plan doit rester le même.
        var online = settings.StartAt is not null || stopped is not null
            ? settings.WhatIf ? OnlineUpdateMode.Offline : OnlineUpdateMode.Resume
            : settings.WhatIf ? OnlineUpdateMode.Search : OnlineUpdateMode.Download;

        // Une simulation ne lit aucun secret ; une construction exige les éditions de la source et les vrais secrets.
        var options = new PlanPreparationOptions(settings.WhatIf ? SecretMode.Placeholder : SecretMode.Resolve, InspectSource: true, RequireInspection: !settings.WhatIf)
        {
            OnlineUpdates = settings.OnlineUpdates(online),
            DriverPacks = online,

            // Une interrompue dont les images restent montées attend toujours d'être abandonnée.
            Continued = stopped ?? (earlier is { State: BuildState.Running, OpenScopes.Count: > 0 } && !settings.ResumeInOpenScopes ? null : earlier),
        };
        var prepared = await preparer.PrepareAsync(settings, options, errors.ForPrompts(console), console.WriteNote, cancellationToken).ConfigureAwait(false);
        foreach (var note in prepared.Notes)
        {
            console.WriteNote(note);
        }

        var masker = prepared.Masker;
        IssueReport.Write(console, prepared.Issues, masker);
        WriteSummary(prepared, settings);
        if (prepared.HasErrors && !settings.AllowErrors)
        {
            errors.Console.WriteError($"{IssueCounts.Of(prepared.Issues).Describe()} ; rien n'a été exécuté.");
            return ExitCodes.ValidationFailed;
        }

        if (settings.Strict && prepared.Issues.Any(i => i.Severity == IssueSeverity.Warning))
        {
            errors.Console.WriteError($"--strict : {IssueCounts.Of(prepared.Issues).Describe()} ; rien n'a été exécuté.");
            return ExitCodes.ValidationFailed;
        }

        RefuseReplacedFiles(prepared.Plan, settings.StartAt, earlier, masker);
        var resume = stopped is null ? null : await runner.AnalyzeAsync(stopped, prepared.Plan, masker, cancellationToken).ConfigureAwait(false);
        if (resume is not null)
        {
            WriteResume(resume, prepared.Plan, masker);
        }

        if (!settings.WhatIf && !settings.Yes && !await Confirmation.AskAsync(console, $"Exécuter ces {prepared.Plan.Steps.Count - (resume?.KeptSteps ?? 0)} étapes ?", cancellationToken).ConfigureAwait(false))
        {
            errors.Console.WriteWarning("construction abandonnée : rien n'a été exécuté.");
            return ExitCodes.Cancelled;
        }

        if (!settings.WhatIf && (prepared.Plan.System == PresetSystem.Linux || prepared.Plan.Steps.Any(s => s.Actions.Any(a => a is SaveFogWindowsImageAction))))
        {
            await linux.EnsureAsync(errors.ForPrompts(console), cancellationToken).ConfigureAwait(false);
        }

        if (!settings.WhatIf)
        {
            presets.Record(settings.PresetPath, prepared.Plan.Identity);
        }

        var logFile = runner.ResolveLogFile(settings.LogFile, prepared.Plan, settings.WhatIf);
        var result = await runner.RunAsync(
            prepared.Plan,
            new ExecutionOptions
            {
                WhatIf = settings.WhatIf,
                ContinueOnError = settings.ContinueOnError,
                AllowPlanWithErrors = settings.AllowErrors,
                LogFile = logFile,
                StartAtStepId = settings.StartAt,
                ResumeInOpenScopes = settings.ResumeInOpenScopes,
                KeepTemporaryFiles = settings.KeepTemporaryFiles,
                Processors = settings.Processors,
                LockFile = runner.LockFile,
                SensitiveValues = prepared.Secrets.Values,
                Journal = !settings.WhatIf && resume is null && prepared.Plan.Contents is not null ? BuildJournal.StartingAt(prepared.Plan, settings.StartAt ?? string.Empty, earlier, masker) : null,
                Resume = resume,
            },
            new ConsoleExecutionObserver(console, settings.Verbose, masker, settings.WhatIf),
            cancellationToken).ConfigureAwait(false);

        if (result.ErrorCode == ExecutionErrorCodes.AlreadyRunning)
        {
            errors.Console.WriteError(result.Error!);
            return ExitCodes.Busy;
        }

        console.WriteRawLine();
        ExecutionReport.Write(console, result, masker);
        if (logFile is not null)
        {
            console.WriteMarkupLine($"Journal : {logFile}");
        }

        if (!settings.WhatIf)
        {
            if (prepared.Plan.System == PresetSystem.Windows)
            {
                console.WriteMarkupLine($"Journal DISM : {masker.Apply(prepared.Plan.Layout.DismLogFile)}");
            }

            if (result.Completed)
            {
                WriteOutputs(prepared);
            }

            if (result.ReportFile is { } report)
            {
                console.WriteMarkupLine($"Rapport : {masker.Apply(report)}");
            }
        }

        if (!result.Success && !settings.WhatIf && !string.IsNullOrWhiteSpace(result.ResumeStepId))
        {
            var canResume = !result.Completed && settings.StartAt is null && runner.Journals.Resumable(prepared.Plan.Layout.Root) is not null;
            console.WriteMarkupLine($"Reprise : {(canResume ? ResumeCommand(context.Arguments) : ResumeCommand(context.Arguments, result.ResumeStepId))}");
        }

        return ExecutionReport.ExitCode(result);
    }

    private Task<int> ResumeCompositionAsync(CommandContext context, Settings settings, string workspace, string name, CancellationToken cancellationToken) =>
        composers.Store(workspace).Find(name) is null
            ? throw new CliException(ExitCodes.InvalidArguments, $"Cette construction est celle de la composition « {name} », qui n'existe plus.", "ntlike compose build la refait ; --restart abandonne cette construction.")
            : new ComposeBuildCommand(console, errors, host, composers, protectors).ExecuteAsync(
                context,
                new ComposeBuildCommand.Settings { Name = name, Workspace = workspace, Yes = settings.Yes, Verbose = settings.Verbose, LogFile = settings.LogFile },
                cancellationToken);

    /// <summary>Construction que <c>--resume</c> continue ; sans choix, refuse d'en commencer une autre par-dessus les images d'une construction interrompue.</summary>
    private async Task<BuildJournal?> FindStoppedAsync(Settings settings, string workspace, string preset, CancellationToken cancellationToken)
    {
        if (settings.Resume)
        {
            var stopped = runner.Journals.Resumable(workspace) ?? throw new CliException(ExitCodes.InvalidArguments, $"Aucune construction à reprendre dans {workspace}.");

            // Un preset renommé ou déplacé est le même ; avec un autre nom et un autre fichier, c'est une autre image qui sortirait.
            return string.Equals(stopped.Preset, preset, StringComparison.Ordinal) || WinPath.EqualsPath(stopped.PresetFile, HostPaths.ToAbsolute(settings.PresetPath))
                ? stopped
                : throw new CliException(ExitCodes.InvalidArguments, $"La construction à reprendre est celle du preset « {stopped.Preset} ».", stopped.PresetFile);
        }

        if (runner.Journals.Interrupted(workspace) is not { } interrupted || settings.StartAt is not null)
        {
            return null;
        }

        if (!settings.Restart)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"{ExecutionErrorCodes.InterruptedBuild} : {interrupted.StopText}.", "--resume la continue, --restart l'abandonne et recommence.");
        }

        var result = await runner.AbandonAsync(interrupted, new ConsoleExecutionObserver(console, settings.Verbose), cancellationToken).ConfigureAwait(false);
        return result.Success ? null : throw new CliException(ExecutionReport.ExitCode(result), result.Error ?? "La construction interrompue n'a pas pu être abandonnée.");
    }

    /// <summary>Les étapes d'avant <c>--start-at</c> ont lu un fichier remplacé depuis : l'image ne serait celle d'aucun des deux.</summary>
    private void RefuseReplacedFiles(BuildPlan plan, string? startAt, BuildJournal? earlier, SecretMasker masker)
    {
        if (startAt is null || BuildJournal.ReplacedBefore(plan, startAt, earlier, files) is not { Count: > 0 } replaced)
        {
            return;
        }

        throw new CliException(
            ExitCodes.InvalidArguments,
            string.Join('\n', replaced.Select(f => $"{(f.IsSource ? "La source a changé" : "Fichier modifié")} : {masker.Apply(f.Path)}")),
            runner.Journals.Resumable(plan.Layout.Root)?.Id == earlier!.Id ? "--resume refait ce qui doit l'être, --restart recommence tout." : "--restart recommence tout.");
    }

    /// <summary>Où la construction s'est arrêtée, ce qui a changé et ce qui est gardé.</summary>
    private void WriteResume(BuildResume resume, BuildPlan plan, SecretMasker masker)
    {
        if (resume.Stopped is { } stopped)
        {
            console.WriteMarkupLine($"Arrêt : étape {stopped.Number}, {stopped.Title}");
        }

        foreach (var change in resume.Changes)
        {
            console.WriteMarkupLine($"  {ChangeLabel(change.Kind)} : {masker.Apply(change.Name)}");
        }

        if (resume.Reason is { } reason)
        {
            console.WriteWarning($"{masker.Apply(reason)} {resume.RedoneSteps} étape(s) finie(s) à refaire.");
        }

        if (resume.KeepsModifiedSource)
        {
            console.WriteWarning("la source a déjà été modifiée par la construction : elle repart de cet état.");
        }

        if (resume.IsComplete)
        {
            console.WriteMarkupLine($"[bold]Toutes les étapes étaient finies.[/]");
            return;
        }

        console.WriteMarkupLine($"[bold]Reprise à l'étape {resume.NextStep + 1} sur {plan.Steps.Count}[/] : {masker.Apply(plan.Steps[resume.NextStep].Title)}");

        static string ChangeLabel(ResumeChangeKind kind) => kind switch
        {
            ResumeChangeKind.Added => "Étape ajoutée",
            ResumeChangeKind.Removed => "Étape retirée",
            ResumeChangeKind.File => "Fichier modifié",
            _ => "Étape modifiée",
        };
    }

    /// <summary>Fichiers produits, là où le preset les a demandés.</summary>
    private void WriteOutputs(PreparedPlan prepared)
    {
        var folder = prepared.Plan.Layout.OutputDirectory;
        var context = new PlanContext(prepared.Loaded.Preset!, prepared.Request, prepared.Plan.Layout, prepared.Secrets.Resolver);
        foreach (var (label, path) in BuildOutputs.Of(context).Where(o => files.FileExists(o.Path) || files.DirectoryExists(o.Path)))
        {
            console.WriteMarkupLine($"{label} : {prepared.Masker.Apply(path)}");
        }

        if (files.DirectoryExists(folder))
        {
            console.WriteMarkupLine($"Fichiers produits : {prepared.Masker.Apply(folder)}");
        }
    }

    /// <summary>Commande de reprise : mêmes arguments, avec l'étape de reprise ; sans étape, <c>--resume</c>.</summary>
    internal static string ResumeCommand(IEnumerable<string> arguments, string? stepId = null)
    {
        var kept = new List<string>();
        var skipNext = false;
        foreach (var argument in arguments)
        {
            if (skipNext)
            {
                skipNext = false;
                continue;
            }

            if (argument is "--start-at")
            {
                skipNext = true;
                continue;
            }

            if (argument.StartsWith("--start-at=", StringComparison.Ordinal) || argument.StartsWith("--start-at:", StringComparison.Ordinal) || argument is "--resume-in-open-scopes" or "--resume" or "--restart")
            {
                continue;
            }

            kept.Add(argument);
        }

        return CommandLine.Join(stepId is null ? ["ntlike", .. kept, "--resume"] : ["ntlike", .. kept, "--start-at", stepId]);
    }

    private void WriteSummary(PreparedPlan prepared, Settings settings)
    {
        var plan = prepared.Plan;
        var table = ConsoleOutput.CreatePropertyTable();
        table.AddTextRow("Preset", plan.PresetName);
        table.AddTextRow("Source", prepared.Request.SourcePath);
        if (prepared.Request.LinuxImage is { } image)
        {
            table.AddTextRow("Image", image.Name ?? image.Label ?? image.Kind.ToString());
            if (image.Variants.Count > 0)
            {
                table.AddTextRow("Systèmes", string.Join(", ", LinuxTargets.Of(image, prepared.Loaded.Preset.Linux.Image).Select(t => t.Name)));
            }
        }
        else
        {
            table.AddTextRow("Éditions", string.Join(", ", PlanBuilder.ResolveEditions(prepared.Request)
                .Select(e => string.IsNullOrWhiteSpace(e.Info?.Name) ? e.Index.ToString(CultureInfo.InvariantCulture) : $"{e.Index} — {e.Info.Name}")));
        }

        table.AddTextRow("Espace de travail", prepared.Masker.Apply(plan.Layout.Root));
        var longSteps = plan.Steps.Count(s => s.IsLongRunning);
        table.AddTextRow("Étapes", plan.Steps.Count.ToString(CultureInfo.InvariantCulture) + (longSteps > 0 ? $" (dont {longSteps} longues)" : string.Empty));
        table.AddTextRow("Mode", settings.WhatIf ? "simulation (rien n'est exécuté)" : "exécution");
        console.WriteFull(table);
    }
}
