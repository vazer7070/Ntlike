using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Validation;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands;

/// <summary>Options des opérations d'un preset relancées sans reconstruire l'image.</summary>
internal abstract class PresetOperationSettings : PresetSourceSettings
{
    [CommandOption("--what-if")]
    [Description("Simule : aucune action n'est exécutée.")]
    public bool WhatIf { get; set; }

    [CommandOption("-y|--yes")]
    [Description("Sans confirmation.")]
    public bool Yes { get; set; }

    protected override bool SourceRequired => false;
}

/// <summary>Déroulement commun : étapes tirées du preset, problèmes, confirmation, exécution.</summary>
internal abstract class PresetOperationCommand<TSettings>(IAnsiConsole console, ErrorConsole errors, PlanPreparer preparer, PlanRunner runner) : AsyncCommand<TSettings>
    where TSettings : PresetOperationSettings
{
    protected IAnsiConsole Prompts => errors.ForPrompts(console);

    public sealed override async Task<int> ExecuteAsync(CommandContext context, TSettings settings, CancellationToken cancellationToken)
    {
        if (!settings.WhatIf)
        {
            RequireHost();
            Confirmation.EnsurePossible(Prompts, settings.Yes, "Ajoutez --yes, ou --what-if pour simuler.");
        }

        var options = new PlanPreparationOptions(settings.WhatIf || !NeedsSecrets ? SecretMode.Placeholder : SecretMode.Resolve, InspectSource: true, RequireInspection: false);
        var prepared = await preparer.PrepareContextAsync(settings, options, Prompts, null, cancellationToken).ConfigureAwait(false);
        Configure(prepared, settings);
        if (NeedsDriverPacks)
        {
            await preparer.ResolveDriverPacksAsync(prepared, settings.WhatIf ? OnlineUpdateMode.Search : OnlineUpdateMode.Download, errors.Console.WriteNote, cancellationToken).ConfigureAwait(false);
        }

        var plan = prepared.CreatePlanContext();
        var steps = CreateSteps(plan, settings);
        var issues = plan.Issues.Concat(prepared.Packs?.Issues ?? []).Distinct().Where(i => Concerns(i, settings)).ToList();
        IssueReport.Write(console, issues, prepared.Secrets.CreateMasker());
        if (IssueReport.ExitCode(issues) is not ExitCodes.Success and var invalid)
        {
            return invalid;
        }

        if (steps.Count == 0)
        {
            throw new CliException(ExitCodes.ValidationFailed, NothingToDo);
        }

        if (!settings.WhatIf)
        {
            steps = await CompleteAsync(steps, settings, cancellationToken).ConfigureAwait(false);
            if (!settings.Yes && !await Confirmation.AskAsync(Prompts, Question(steps), cancellationToken).ConfigureAwait(false))
            {
                return ExitCodes.Cancelled;
            }
        }

        // Pas de verrou : un script exporté lance cette commande pendant sa propre construction.
        var build = new BuildPlan { Title = "NTLike", PresetName = prepared.Preset.Name, Layout = plan.Layout, Steps = steps };
        var result = await runner.RunAsync(
            build,
            new ExecutionOptions { WhatIf = settings.WhatIf, SensitiveValues = prepared.Secrets.Values },
            new ConsoleExecutionObserver(console, verbose: true, prepared.Secrets.CreateMasker(), settings.WhatIf),
            cancellationToken).ConfigureAwait(false);
        return ExecutionReport.ExitCode(result);
    }

    /// <summary>Faux : les secrets du preset ne sont ni lus ni demandés.</summary>
    protected virtual bool NeedsSecrets => true;

    /// <summary>Vrai : les packs de pilotes du preset sont cherchés et téléchargés avant les étapes.</summary>
    protected virtual bool NeedsDriverPacks => false;

    /// <summary>Vrai pour un problème du preset qui touche cette commande.</summary>
    protected virtual bool Concerns(ValidationIssue issue, TSettings settings) => true;

    /// <summary>Message quand le preset ne demande rien à cette commande.</summary>
    protected abstract string NothingToDo { get; }

    protected abstract string Question(IReadOnlyList<PlanStep> steps);

    protected abstract List<PlanStep> CreateSteps(PlanContext context, TSettings settings);

    /// <summary>Contrôles de l'ordinateur, avant toute lecture.</summary>
    protected virtual void RequireHost()
    {
    }

    /// <summary>Adapte le preset en mémoire (le fichier n'est jamais modifié).</summary>
    protected virtual void Configure(PreparedContext prepared, TSettings settings)
    {
    }

    /// <summary>Complète les étapes avant de les exécuter.</summary>
    protected virtual Task<List<PlanStep>> CompleteAsync(List<PlanStep> steps, TSettings settings, CancellationToken cancellationToken) => Task.FromResult(steps);

    protected static PlanStep Step(string id, HostedAction action) => new()
    {
        Id = id,
        Title = action.Summary,
        Phase = PlanPhase.Publish,
        IsLongRunning = true,
        Actions = [action],
    };
}
