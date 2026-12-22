using System.ComponentModel;
using System.Globalization;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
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
    IProcessRunner runner,
    IFileSystem files,
    IDismServiceFactory dism,
    IToolLocator tools,
    IRegistryEditor registry) : AsyncCommand<BuildCommand.Settings>
{
    internal sealed class Settings : BuildSettings
    {
        [CommandOption("--what-if")]
        [Description("Simule l'exécution : chaque action est décrite, aucune n'est exécutée. Possible sur tout système, sans droits d'administrateur.")]
        public bool WhatIf { get; set; }

        [CommandOption("-y|--yes")]
        [Description("N'affiche pas la demande de confirmation. Obligatoire quand la console n'est pas interactive.")]
        public bool Yes { get; set; }

        [CommandOption("--verbose")]
        [Description("Affiche les actions, la sortie des programmes et la progression.")]
        public bool Verbose { get; set; }

        [CommandOption("--log <FICHIER>")]
        [Description("Journal de l'exécution (ajout en fin de fichier). Par défaut : Logs\\ntlike-<date>.log dans l'espace de travail ; aucun pour une simulation.")]
        public string? LogFile { get; set; }

        [CommandOption("--continue-on-error")]
        [Description("Poursuit après une étape en échec (code de sortie 7 si le plan va jusqu'au bout).")]
        public bool ContinueOnError { get; set; }

        [CommandOption("--start-at <ETAPE>")]
        [Description("Reprend à cette étape (identifiant affiché par « ntlike plan » et après un échec) ; les étapes précédentes sont ignorées.")]
        public string? StartAt { get; set; }

        [CommandOption("--resume-in-open-scopes")]
        [Description("Avec --start-at : certifie que l'image est toujours montée (arrêt brutal sans retour arrière) et autorise la reprise à l'intérieur du montage.")]
        public bool ResumeInOpenScopes { get; set; }

        [CommandOption("--keep-temp")]
        [Description("Conserve les scripts temporaires, même en cas de succès (diagnostic).")]
        public bool KeepTemporaryFiles { get; set; }

        [CommandOption("--strict")]
        [Description("Refuse de construire si la planification signale des avertissements.")]
        public bool Strict { get; set; }

        public override ValidationResult Validate() =>
            ResumeInOpenScopes && string.IsNullOrWhiteSpace(StartAt)
                ? ValidationResult.Error("--resume-in-open-scopes s'utilise avec --start-at.")
                : base.Validate();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (!settings.WhatIf)
        {
            host.RequireElevatedWindows("La construction d'une image", "Sur un autre système : simulez avec --what-if, ou exportez un script avec « ntlike export-script » et exécutez-le sous Windows.");
            if (!settings.Yes && !console.Profile.Capabilities.Interactive)
            {
                throw new CliException(
                    ExitCodes.InvalidArguments,
                    "Confirmation impossible : la console n'est pas interactive.",
                    "Ajoutez --yes pour construire sans confirmation, ou --what-if pour simuler.");
            }
        }

        // Une simulation ne lit aucun secret ; une construction exige les éditions de la source et les vrais secrets.
        var options = new PlanPreparationOptions(settings.WhatIf ? SecretMode.Placeholder : SecretMode.Resolve, InspectSource: true, RequireInspection: !settings.WhatIf);
        var prepared = await preparer.PrepareAsync(settings, options, errors.ForPrompts(console), console.WriteNote, cancellationToken).ConfigureAwait(false);
        foreach (var note in prepared.Notes)
        {
            console.WriteNote(note);
        }

        var masker = prepared.Masker;
        IssueReport.Write(console, prepared.Issues, masker);
        WriteSummary(prepared, settings);
        if (prepared.HasErrors)
        {
            errors.Console.WriteError($"le plan contient des erreurs ({IssueCounts.Of(prepared.Issues).Describe()}) : rien n'a été exécuté.");
            return ExitCodes.ValidationFailed;
        }

        if (settings.Strict && prepared.Issues.Any(i => i.Severity == IssueSeverity.Warning))
        {
            errors.Console.WriteError($"mode strict : la planification signale des avertissements ({IssueCounts.Of(prepared.Issues).Describe()}). Rien n'a été exécuté.");
            return ExitCodes.ValidationFailed;
        }

        if (!settings.WhatIf && !settings.Yes && !await ConfirmAsync(prepared.Plan, cancellationToken).ConfigureAwait(false))
        {
            errors.Console.WriteWarning("construction abandonnée : rien n'a été exécuté.");
            return ExitCodes.Cancelled;
        }

        var logFile = ResolveLogFile(settings, prepared.Plan);
        var executor = new PlanExecutor(
            runner,
            files,
            dism.Create(new DismServiceOptions { LogPath = prepared.Plan.Layout.DismLogFile, ScratchDirectory = prepared.Plan.Layout.ScratchDirectory }),
            tools,
            registry);
        var result = await executor.ExecuteAsync(
            prepared.Plan,
            new ExecutionOptions
            {
                WhatIf = settings.WhatIf,
                ContinueOnError = settings.ContinueOnError,
                LogFile = logFile,
                StartAtStepId = settings.StartAt,
                ResumeInOpenScopes = settings.ResumeInOpenScopes,
                KeepTemporaryFiles = settings.KeepTemporaryFiles,
                SensitiveValues = prepared.Secrets.Values,
            },
            new ConsoleExecutionObserver(console, settings.Verbose, masker, settings.WhatIf),
            cancellationToken).ConfigureAwait(false);

        console.WriteRawLine();
        ExecutionReport.Write(console, result, masker);
        if (logFile is not null)
        {
            console.WriteMarkupLine($"Journal : {logFile}");
        }

        if (!settings.WhatIf)
        {
            console.WriteMarkupLine($"Journal DISM : {prepared.Plan.Layout.DismLogFile}");
            if (result.Completed)
            {
                console.WriteMarkupLine($"Fichiers produits : {prepared.Plan.Layout.OutputDirectory}");
            }
        }

        if (!result.Success && !settings.WhatIf && !string.IsNullOrWhiteSpace(result.ResumeStepId))
        {
            console.WriteMarkupLine($"Reprise possible, une fois le problème corrigé : {ResumeCommand(context.Arguments, result.ResumeStepId)}");
        }

        return ExecutionReport.ExitCode(result);
    }

    /// <summary>Commande de reprise : mêmes arguments, avec l'étape de reprise.</summary>
    internal static string ResumeCommand(IEnumerable<string> arguments, string stepId)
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

            if (argument.StartsWith("--start-at=", StringComparison.Ordinal) || argument.StartsWith("--start-at:", StringComparison.Ordinal) || argument is "--resume-in-open-scopes")
            {
                continue;
            }

            kept.Add(argument);
        }

        return CommandLine.Join(["ntlike", .. kept, "--start-at", stepId]);
    }

    private void WriteSummary(PreparedPlan prepared, Settings settings)
    {
        var plan = prepared.Plan;
        var table = ConsoleOutput.CreatePropertyTable();
        table.AddTextRow("Preset", plan.PresetName);
        table.AddTextRow("Source", prepared.Request.SourcePath);
        table.AddTextRow("Éditions", string.Join(", ", PlanBuilder.ResolveEditions(prepared.Request)
            .Select(e => string.IsNullOrWhiteSpace(e.Info?.Name) ? e.Index.ToString(CultureInfo.InvariantCulture) : $"{e.Index} — {e.Info.Name}")));
        table.AddTextRow("Espace de travail", plan.Layout.Root);
        var longSteps = plan.Steps.Count(s => s.IsLongRunning);
        table.AddTextRow("Étapes", plan.Steps.Count.ToString(CultureInfo.InvariantCulture) + (longSteps > 0 ? $" (dont {longSteps} longues)" : string.Empty));
        table.AddTextRow("Mode", settings.WhatIf ? "simulation (rien n'est exécuté)" : "exécution");
        console.WriteFull(table);
    }

    private async Task<bool> ConfirmAsync(BuildPlan plan, CancellationToken cancellationToken)
    {
        var prompt = new ConfirmationPrompt(Markup.Escape($"Exécuter ces {plan.Steps.Count} étapes ?"))
        {
            Yes = 'o',
            No = 'n',
            DefaultValue = false,
            InvalidChoiceMessage = "[red]Répondez par o (oui) ou n (non).[/]",
        };
        return await prompt.ShowAsync(console, cancellationToken).ConfigureAwait(false);
    }

    private string? ResolveLogFile(Settings settings, BuildPlan plan)
    {
        if (!string.IsNullOrWhiteSpace(settings.LogFile))
        {
            return HostPaths.ToAbsolute(settings.LogFile);
        }

        return settings.WhatIf
            ? null
            : HostPaths.ToLocal(WinPath.Combine(plan.Layout.LogDirectory, "ntlike-" + host.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".log"));
    }
}
