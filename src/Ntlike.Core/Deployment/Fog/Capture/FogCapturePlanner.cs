using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Deployment.Fog.Capture;

/// <summary>
/// Capture automatique de l'image par FOG (<c>deployment.fog.capture</c>) : disque virtuel, machine Hyper-V jetable démarrée
/// par le réseau, tâche de capture suivie jusqu'à la fin, puis suppression. Windows ne démarre jamais : pas de sysprep.
/// </summary>
public static class FogCapturePlanner
{
    private const string Property = "deployment.fog.capture";
    private const string StepPrefix = "fog-capture";

    public static IEnumerable<PlanStep> Capture(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var fog = context.Preset.Deployment.Fog;
        var options = fog.Capture;
        if (!fog.Enabled || !options.Enabled || context.Target is not null)
        {
            return [];
        }

        if (FogDirectImagePlanner.Method(context.Preset) == FogCaptureMethod.Direct)
        {
            return FogDirectImagePlanner.Windows(context);
        }

        var final = ImagePlanner.DescribeFinalInstallImage(context);
        if (final.Skipped)
        {
            context.Warn("NTL-FOG-032", "Une édition reste montée : l'image n'est pas capturée.", Property);
            return [];
        }

        if (!FogServerAddress.TryParse(fog.ServerUrl, out _))
        {
            return [];
        }

        var index = options.EditionIndex ?? VirtualDiskPlanner.DefaultIndex(context, final);
        DeploymentSupport.CheckProducedIndex(context, final, index, "NTL-FOG-033", Property + ".editionIndex");
        return Machine(context, VirtualDiskPlanner.CreateDisk(context, new VirtualDiskRequest(DiskPath(context), options.DiskSizeGb, index)
        {
            StepName = StepPrefix + "-disk",
            Phase = PlanPhase.Publish,
            AnswerFileIssueCode = "NTL-FOG-034",
        }));
    }

    /// <summary>
    /// La construction d'un Windows remplit l'image dans FOG après la publication : par la machine de capture, ou par SSH.
    /// </summary>
    internal static bool FillsPublishedImage(Preset preset) =>
        preset is { System: PresetSystem.Windows, Deployment.Fog: { Enabled: true, Capture.Enabled: true } fog }
        && (FogDirectImagePlanner.Method(preset) == FogCaptureMethod.Machine || FogSshSettings.ForImages(fog) is not null);

    /// <summary>Capture d'un disque virtuel déjà fait (<see cref="DiskPath"/>) : celui d'une image Linux.</summary>
    public static IEnumerable<PlanStep> CaptureDisk(PlanContext context) =>
        FogServerAddress.TryParse(context.Preset.Deployment.Fog.ServerUrl, out _) ? Machine(context, null) : [];

    private static List<PlanStep> Machine(PlanContext context, PlanStep? disk)
    {
        var action = CreateAction(context);
        var folder = Folder(context);
        var check = new PlanStep
        {
            Id = context.StepId(StepPrefix + "-check"),
            Title = "Capture FOG : Hyper-V et réseau",
            Phase = PlanPhase.Publish,
            Actions =
            [
                new CreateDirectoryAction(folder) { Description = "Dossier de la machine de capture" },
                new WriteTextFileAction(action.ScriptPath, MachineScript(context)) { Encoding = TextFileEncoding.Utf8Bom, Description = "Script de la machine de capture" },
                Machine(context, action, "Check", "Hyper-V, commutateur et restes d'une capture interrompue"),
            ],
        };
        var capture = new PlanStep
        {
            Id = context.StepId(StepPrefix),
            Title = $"Capture par FOG : {action.ImageName}",
            Phase = PlanPhase.Publish,
            IsLongRunning = true,
            Actions = [Machine(context, action, "Create", "Machine virtuelle, démarrage par le réseau"), action],
            Finally = context.Preset.Deployment.Fog.Capture.RemoveWhenDone
                ? [Machine(context, action, "Remove", "Suppression de la machine virtuelle"), new DeletePathAction(folder) { Description = "Suppression du disque de capture", Effect = new ReplacedFolderEffect(folder) }]
                : [],
        };
        return disk is null ? [check, capture] : [check, disk, capture];
    }

    /// <summary>Suivi de la capture dans FOG, la machine virtuelle étant créée (<c>ntlike fog capture</c>).</summary>
    public static FogCaptureAction CreateAction(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var fog = context.Preset.Deployment.Fog;
        var definition = context.Preset.System == PresetSystem.Linux
            ? FogImageDefinition.FromOptions(fog, context.Preset.Name, knownOsId: FogOperatingSystems.Linux)
            : FogImageDefinition.FromOptions(fog, context.Preset.Name, DeploymentSupport.Build(context), DeploymentSupport.IsServer(context));
        return new FogCaptureAction(fog, definition, context.Secrets)
        {
            ScriptPath = WinPath.Combine(Folder(context), "machine.ps1"),
            Script = MachineScript(context),
        };
    }

    /// <summary>Partie d'un plan de construction qui refait seulement la capture, l'image étant déjà produite.</summary>
    public static BuildPlan CaptureOnly(BuildPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new BuildPlan
        {
            Title = $"NTLike — capture FOG de {plan.PresetName}",
            PresetName = plan.PresetName,
            PresetFile = plan.PresetFile,
            CreatedAt = plan.CreatedAt,
            Layout = plan.Layout,
            Steps = plan.Steps.Where(s => s.Phase == PlanPhase.Publish && (s.Id.Contains(':' + StepPrefix, StringComparison.Ordinal) || s.Id.Contains(':' + FogDirectImagePlanner.StepPrefix, StringComparison.Ordinal))).ToList(),
            Issues = plan.Issues,
        };
    }

    /// <summary>Nom de la machine virtuelle et de l'hôte FOG.</summary>
    internal static string HostName(string? configured)
    {
        var name = new string((configured ?? string.Empty).Trim().Where(c => char.IsAsciiLetterOrDigit(c) || c == '-').ToArray()).Trim('-');
        return name.Length == 0 ? "NTLIKE-CAPTURE" : name[..Math.Min(name.Length, 15)].TrimEnd('-');
    }

    internal static string MachineScript(PlanContext context)
    {
        var options = context.Preset.Deployment.Fog.Capture;
        return ScriptText.Crlf(ScriptText.Render("Fog-CaptureVm.ps1", new Dictionary<string, string>
        {
            ["HEADER"] = ScriptText.GeneratedHeader(),
            ["NAME"] = ScriptText.PsQuote(HostName(options.HostName)),
            ["DISK"] = ScriptText.PsQuote(DiskPath(context)),
            ["SWITCH"] = ScriptText.PsQuote(options.VirtualSwitch?.Trim() ?? string.Empty),
            ["WARNINGS"] = ScriptWarnings.Capture,
            ["MEMORY"] = ScriptText.Int((options.MemoryMb + 1) / 2 * 2), // Hyper-V : multiple de 2 Mo.
        }));
    }

    private static RunProcessAction Machine(PlanContext context, FogCaptureAction action, string verb, string description) =>
        new(context.Tools.PowerShellPath, action.Arguments(verb)) { Description = description, Effect = new DestinationEffect("Hyper-V de cet ordinateur") };

    private static string Folder(PlanContext context) => WinPath.Combine(context.Layout.Root, "Capture");

    internal static string DiskPath(PlanContext context) =>
        WinPath.Combine(Folder(context), HostName(context.Preset.Deployment.Fog.Capture.HostName) + ".vhdx");
}
