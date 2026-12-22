using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Deploy;

/// <summary>Options des opérations FOG d'un preset relancées sans reconstruire l'image.</summary>
internal abstract class FogPlanSettings : PresetSourceSettings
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
internal abstract class FogPlanCommand<TSettings>(IAnsiConsole console, ErrorConsole errors, PlanPreparer preparer, PlanRunner runner) : AsyncCommand<TSettings>
    where TSettings : FogPlanSettings
{
    protected IAnsiConsole Prompts => errors.ForPrompts(console);

    public sealed override async Task<int> ExecuteAsync(CommandContext context, TSettings settings, CancellationToken cancellationToken)
    {
        if (!settings.WhatIf)
        {
            RequireHost();
            Confirmation.EnsurePossible(Prompts, settings.Yes, "Ajoutez --yes, ou --what-if pour simuler.");
        }

        var options = new PlanPreparationOptions(settings.WhatIf ? SecretMode.Placeholder : SecretMode.Resolve, InspectSource: true, RequireInspection: false);
        var prepared = await preparer.PrepareContextAsync(settings, options, Prompts, null, cancellationToken).ConfigureAwait(false);
        prepared.Preset.Deployment.Fog.Enabled = true;
        Configure(prepared, settings);
        var plan = prepared.CreatePlanContext();
        var steps = CreateSteps(plan, settings);
        IssueReport.Write(console, plan.Issues.Distinct(), prepared.Secrets.CreateMasker());
        if (IssueReport.ExitCode(plan.Issues) is not ExitCodes.Success and var invalid)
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

/// <summary>Envoie les pilotes par modèle au serveur FOG, sans reconstruire l'image.</summary>
internal sealed class FogDriversCommand(IAnsiConsole console, ErrorConsole errors, PlanPreparer preparer, PlanRunner runner, FogSsh ssh, IHostEnvironment host)
    : FogPlanCommand<FogDriversCommand.Settings>(console, errors, preparer, runner)
{
    internal sealed class Settings : FogPlanSettings
    {
        [CommandOption("--host-key <EMPREINTE>")]
        [Description("Empreinte acceptée de la clé SSH du serveur (SHA256:…) ; remplace celle du preset.")]
        public string? HostKey { get; set; }

        public override ValidationResult Validate() =>
            HostKey is not null && FogServerShell.NormalizeFingerprint(HostKey) is null
                ? ValidationResult.Error("--host-key attend une empreinte SHA256:… (43 caractères).")
                : base.Validate();
    }

    protected override string NothingToDo => "Ce preset n'a ni modèle de pilotes actif, ni accès SSH au serveur FOG (deployment.fog.modelDrivers, deployment.fog.ssh).";

    protected override string Question(IReadOnlyList<PlanStep> steps) => $"{Action(steps).Summary} ?";

    protected override void Configure(PreparedContext prepared, Settings settings)
    {
        prepared.Preset.Deployment.Fog.ModelDrivers.Enabled = true;
        prepared.Preset.Deployment.Fog.Ssh.Enabled = true;
    }

    protected override List<PlanStep> CreateSteps(PlanContext context, Settings settings) =>
        FogModelDriversPlanner.CreateAction(context) is { } action ? [Step("fog-drivers-publish", action)] : [];

    protected override async Task<List<PlanStep>> CompleteAsync(List<PlanStep> steps, Settings settings, CancellationToken cancellationToken)
    {
        var action = Action(steps);
        var trusted = await ssh.TrustAsync(action.Ssh, settings.HostKey, Prompts, cancellationToken).ConfigureAwait(false);
        return [Step("fog-drivers-publish", action with { Ssh = trusted, Kit = action.Kit with { Models = action.Kit.Models.Select(Local).ToList() } })];
    }

    /// <summary>Dossiers des pilotes sous le nom que leur donne ce système (un plan parle toujours celui de Windows).</summary>
    private FogDriverModel Local(FogDriverModel model) => model with
    {
        Source = host.ToLocalPath(model.Source) ?? model.Source,
        Excluded = model.Excluded.Select(e => host.ToLocalPath(e) ?? e).ToList(),
    };

    private static PublishFogDriversAction Action(IReadOnlyList<PlanStep> steps) => (PublishFogDriversAction)steps[0].Actions[0];
}

/// <summary>Capture par FOG l'image déjà produite, dans une machine Hyper-V jetable.</summary>
internal sealed class FogCaptureCommand(IAnsiConsole console, ErrorConsole errors, PlanPreparer preparer, PlanRunner runner, IHostEnvironment host)
    : FogPlanCommand<FogCaptureCommand.Settings>(console, errors, preparer, runner)
{
    internal sealed class Settings : FogPlanSettings
    {
        [CommandOption("--recreate")]
        [Description("Refait le disque et la machine virtuelle, même s'ils sont prêts.")]
        public bool Recreate { get; set; }
    }

    protected override string NothingToDo => "Ce preset n'indique pas de serveur FOG (deployment.fog.serverUrl).";

    protected override string Question(IReadOnlyList<PlanStep> steps) => $"{Action(steps[^1]).Summary} ?";

    protected override void RequireHost() => host.RequireElevatedWindows("La capture (Hyper-V)", "Ailleurs : --what-if.");

    protected override void Configure(PreparedContext prepared, Settings settings)
    {
        var fog = prepared.Preset.Deployment.Fog;
        fog.Capture.Enabled = true;
        if (prepared.Request.KnownImages.Count == 0 && host.ToLocalPath(new WorkspaceLayout(prepared.Request.WorkspaceRoot).OutputDirectory) is { } output)
        {
            // Sans source, la version de Windows est celle que la construction a inscrite dans son kit de capture.
            fog.OsId ??= FogPublishInputs.FromOutput(output).OsId;
        }
    }

    protected override List<PlanStep> CreateSteps(PlanContext context, Settings settings)
    {
        var steps = FogCapturePlanner.Capture(context).ToList();
        if (steps.Count == 0)
        {
            return steps;
        }

        var action = Action(steps[^1]);
        return !settings.Recreate && IsReady(context, action) ? [Step("fog-capture", action)] : steps;
    }

    /// <summary>
    /// La machine existe et son disque vient de l'image actuelle : la capture reprend là. C'est aussi l'état dans lequel un script
    /// exporté, qui crée la machine lui-même, lance cette commande.
    /// </summary>
    private bool IsReady(PlanContext context, FogCaptureAction action)
    {
        var disk = Written(WinPath.Combine(WinPath.GetDirectoryName(action.ScriptPath)!, action.HostName + ".vhdx"));
        return disk is not null && Written(action.ScriptPath) is not null
            && !(Written(ImagePlanner.DescribeFinalInstallImage(context).Path) > disk);
    }

    private DateTime? Written(string path) => host.ToLocalPath(path) is { } local && File.Exists(local) ? File.GetLastWriteTimeUtc(local) : null;

    private static FogCaptureAction Action(PlanStep step) => step.Actions.OfType<FogCaptureAction>().Single();
}
