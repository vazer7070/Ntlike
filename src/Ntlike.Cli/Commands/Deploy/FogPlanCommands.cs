using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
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

        public override ValidationResult Validate() => FogSsh.ValidateHostKey(HostKey) ?? base.Validate();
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

/// <summary>Installe sur le serveur FOG le script qui nomme les postes Linux, ou qui donne à Windows la fiche de l'hôte.</summary>
internal sealed class FogHostNameCommand(IAnsiConsole console, ErrorConsole errors, PlanPreparer preparer, PlanRunner runner, FogSsh ssh)
    : PresetOperationCommand<FogHostNameCommand.Settings>(console, errors, preparer, runner)
{
    internal sealed class Settings : PresetOperationSettings
    {
        [CommandOption("--host-key <EMPREINTE>")]
        [Description("Empreinte acceptée de la clé SSH du serveur (SHA256:…) ; remplace celle du preset.")]
        public string? HostKey { get; set; }

        public override ValidationResult Validate() => FogSsh.ValidateHostKey(HostKey) ?? base.Validate();
    }

    protected override string NothingToDo => "Ce preset n'a pas d'accès SSH au serveur FOG (deployment.fog.ssh).";

    protected override string Question(IReadOnlyList<PlanStep> steps) => $"{Action(steps).Summary} ?";

    protected override void Configure(PreparedContext prepared, Settings settings) => prepared.Preset.Deployment.Fog.Ssh.Enabled = true;

    protected override List<PlanStep> CreateSteps(PlanContext context, Settings settings) =>
        (context.Preset.System == PresetSystem.Linux ? FogHostName.CreateAction(context) : FogWindowsHost.CreateAction(context)) is { } action ? [Step("fog-hostname-publish", action)] : [];

    protected override async Task<List<PlanStep>> CompleteAsync(List<PlanStep> steps, Settings settings, CancellationToken cancellationToken)
    {
        var action = Action(steps);
        return [Step("fog-hostname-publish", action with { Ssh = await ssh.TrustAsync(action.Ssh, settings.HostKey, Prompts, cancellationToken).ConfigureAwait(false) })];
    }

    private static PublishFogHostNameAction Action(IReadOnlyList<PlanStep> steps) => (PublishFogHostNameAction)steps[0].Actions[0];
}

/// <summary>Image FOG de l'image déjà produite : capture dans une machine Hyper-V jetable, ou envoi des fichiers faits par la construction.</summary>
internal sealed class FogCaptureCommand(IAnsiConsole console, ErrorConsole errors, PlanPreparer preparer, PlanRunner runner, FogSsh ssh, IHostEnvironment host, LinuxHostTrust linux)
    : PresetOperationCommand<FogCaptureCommand.Settings>(console, errors, preparer, runner)
{
    internal sealed class Settings : PresetOperationSettings, ILinuxHostOptions
    {
        [CommandOption("--recreate")]
        [Description("Refait le disque et la machine virtuelle, ou l'image directe de Windows, même s'ils sont prêts.")]
        public bool Recreate { get; set; }

        [CommandOption("--host-key <EMPREINTE>")]
        [Description("Empreinte acceptée de la clé SSH du serveur (SHA256:…) ; remplace celle du preset.")]
        public string? HostKey { get; set; }

        [CommandOption("--no-send")]
        [Description("Méthode directe, Windows : fait l'image sans l'envoyer.")]
        public bool NoSend { get; set; }

        [CommandOption("--linux-host <HOTE>")]
        [Description(LinuxHostTexts.Host)]
        public string? LinuxHost { get; set; }

        [CommandOption("--linux-key <FICHIER>")]
        [Description(LinuxHostTexts.Key)]
        public string? LinuxKey { get; set; }

        [CommandOption("--linux-host-key <EMPREINTE>")]
        [Description(LinuxHostTexts.HostKey)]
        public string? LinuxHostKey { get; set; }

        public override ValidationResult Validate() => FogSsh.ValidateHostKey(HostKey) ?? base.Validate();
    }

    protected override string NothingToDo => "Ce preset n'indique pas de serveur FOG (deployment.fog.serverUrl), ou d'accès SSH pour une image faite sans machine (deployment.fog.ssh).";

    protected override string Question(IReadOnlyList<PlanStep> steps) => $"{steps[^1].Actions.OfType<HostedAction>().First().Summary} ?";

    protected override void Configure(PreparedContext prepared, Settings settings)
    {
        var fog = prepared.Preset.Deployment.Fog;
        fog.Enabled = true;
        fog.Capture.Enabled = true;
        if (FogDirectImagePlanner.Method(prepared.Preset) == FogCaptureMethod.Direct)
        {
            fog.Ssh.Enabled = !settings.NoSend;
            fog.Capture.Ssh.Enabled &= !settings.NoSend;
            UseBuiltVersion(prepared);
            return;
        }

        if (!settings.WhatIf)
        {
            host.RequireElevatedWindows("La capture (Hyper-V)", "Ailleurs : --what-if.");
        }

        UseBuiltVersion(prepared);
    }

    private void UseBuiltVersion(PreparedContext prepared)
    {
        var fog = prepared.Preset.Deployment.Fog;
        if (prepared.Preset.System == PresetSystem.Windows && prepared.Request.KnownImages.Count == 0 && host.ToLocalPath(new WorkspaceLayout(prepared.Request.WorkspaceRoot).OutputDirectory) is { } output)
        {
            // Sans source, la version de Windows est celle que la construction a inscrite dans son kit de capture.
            fog.OsId ??= FogPublishInputs.FromOutput(output).OsId;
        }
    }

    protected override List<PlanStep> CreateSteps(PlanContext context, Settings settings)
    {
        if (FogDirectImagePlanner.Method(context.Preset) == FogCaptureMethod.Direct)
        {
            var send = FogDirectImagePlanner.CreateAction(context) is { } direct ? Step("fog-image-publish", direct) : null;
            return context.Preset.System == PresetSystem.Linux || (send is not null && !settings.Recreate && HasImage(context)) ? send is null ? [] : [send]
                : send is null && !settings.NoSend ? []
                : [Step("fog-image-save", FogDirectImagePlanner.CreateSave(context)), .. send is null ? Array.Empty<PlanStep>() : [send]];
        }

        var steps = (context.Preset.System == PresetSystem.Linux ? FogCapturePlanner.CaptureDisk(context) : FogCapturePlanner.Capture(context)).ToList();
        if (steps.Count == 0)
        {
            return steps;
        }

        var action = Action(steps[^1]);
        return !settings.Recreate && IsReady(context, action) ? [Step("fog-capture", action)] : steps;
    }

    protected override async Task<List<PlanStep>> CompleteAsync(List<PlanStep> steps, Settings settings, CancellationToken cancellationToken)
    {
        if (steps.Exists(s => s.Actions.Exists(a => a is SaveFogWindowsImageAction)))
        {
            await linux.EnsureAsync(Prompts, cancellationToken).ConfigureAwait(false);
        }

        return steps is [.. var before, { Actions: [PublishFogImageAction direct] }]
            ? [.. before, Step("fog-image-publish", direct with
            {
                Ssh = await ssh.TrustAsync(direct.Ssh, settings.HostKey, Prompts, cancellationToken).ConfigureAwait(false),
                Folder = host.ToLocalPath(direct.Folder) ?? direct.Folder,
            })]
            : steps;
    }

    /// <summary>L'image FOG de Windows est faite, et son disque n'a pas changé depuis.</summary>
    private bool HasImage(PlanContext context)
    {
        var action = FogDirectImagePlanner.CreateSave(context);
        return Written(WinPath.Combine(action.Folder, "d1.mbr")) is { } image && !(Written(action.Disk) > image);
    }

    /// <summary>
    /// La machine existe et son disque vient de l'image actuelle : la capture reprend là. C'est aussi l'état dans lequel un script
    /// exporté, qui crée la machine lui-même, lance cette commande.
    /// </summary>
    private bool IsReady(PlanContext context, FogCaptureAction action)
    {
        var disk = Written(WinPath.Combine(WinPath.GetDirectoryName(action.ScriptPath)!, action.HostName + ".vhdx"));
        return disk is not null && Written(action.ScriptPath) is not null
            && (context.Preset.System == PresetSystem.Linux || !(Written(ImagePlanner.DescribeFinalInstallImage(context).Path) > disk));
    }

    private DateTime? Written(string path) => host.ToLocalPath(path) is { } local && File.Exists(local) ? File.GetLastWriteTimeUtc(local) : null;

    private static FogCaptureAction Action(PlanStep step) => step.Actions.OfType<FogCaptureAction>().Single();
}
