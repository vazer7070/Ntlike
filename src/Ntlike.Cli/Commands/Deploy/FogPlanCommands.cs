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

/// <summary>Envoie les pilotes par modèle au serveur FOG, sans reconstruire l'image.</summary>
internal sealed class FogDriversCommand(IAnsiConsole console, ErrorConsole errors, PlanPreparer preparer, PlanRunner runner, FogSsh ssh, IHostEnvironment host)
    : PresetOperationCommand<FogDriversCommand.Settings>(console, errors, preparer, runner)
{
    internal sealed class Settings : PresetOperationSettings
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

    protected override bool NeedsDriverPacks => true;

    protected override string Question(IReadOnlyList<PlanStep> steps) => $"{Action(steps).Summary} ?";

    protected override void Configure(PreparedContext prepared, Settings settings)
    {
        prepared.Preset.Deployment.Fog.Enabled = true;
        prepared.Preset.Deployment.Fog.ModelDrivers.Enabled = true;
        prepared.Preset.Deployment.Fog.Ssh.Enabled = true;

        // Seuls les pilotes des modèles partent ici, pas ceux de l'image.
        prepared.Preset.Drivers.Packs.Clear();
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
    : PresetOperationCommand<FogCaptureCommand.Settings>(console, errors, preparer, runner)
{
    internal sealed class Settings : PresetOperationSettings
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
        fog.Enabled = true;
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
