using System.Globalization;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Dism;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Deployment.Fog.Capture;

/// <summary>
/// Image FOG faite sans machine virtuelle ni FOS (<c>deployment.fog.capture</c>), puis envoyée par SSH. Linux : le système ouvert est
/// copié sur un disque prêt à démarrer. Windows : le disque virtuel que NTLike sait faire. Le système Linux qui construit en tire l'image.
/// </summary>
public static class FogDirectImagePlanner
{
    internal const string StepPrefix = "fog-image";
    private const string Property = "deployment.fog.capture";
    private const string Disk = "fog";

    /// <summary>Niveau de compression sans choix du preset : celui de FOG.</summary>
    private const int DefaultCompression = 6;

    /// <summary>Programmes nécessaires sur le système qui construit.</summary>
    public static IReadOnlyList<string> Tools(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        if (!IsRequested(preset))
        {
            return [];
        }

        IReadOnlyList<string> tools = ["sfdisk", "sgdisk", "mkfs.vfat", "mcopy", "jq", FileSystem(preset) switch { "xfs" => "mkfs.xfs", "btrfs" => "mkfs.btrfs", _ => "mkfs.ext4" }];
        return Method(preset) == FogCaptureMethod.Direct ? [.. tools, "partclone.extfs", "zstd"] : [.. tools, "qemu-img"];
    }

    /// <summary>Façon de faire l'image, d'après le preset et le système.</summary>
    public static FogCaptureMethod Method(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return preset.Deployment.Fog.Capture.Method ?? (preset.System == PresetSystem.Linux ? FogCaptureMethod.Direct : FogCaptureMethod.Machine);
    }

    /// <summary>Dossier de l'image FOG sur l'ordinateur (<c>{output}\FOG\Images\NOM</c>).</summary>
    public static string Folder(PlanContext context) => WinPath.Combine(DeploymentLayout.FogImagesDirectory(context.Layout), Definition(context).Path!);

    /// <summary>Étapes faites pendant que le système <paramref name="target"/> est ouvert : disque, étapes de fin d'installation, image.</summary>
    public static IEnumerable<PlanStep> Plan(LinuxPlanContext context, LinuxTarget target)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!IsRequested(context.Preset) || !ReferenceEquals(Target(context), target))
        {
            yield break;
        }

        var capture = context.Preset.Deployment.Fog.Capture;
        var isDirect = Method(context.Preset) == FogCaptureMethod.Direct;
        var file = isDirect ? "''" : "\"$NTL_SESSION/fog.raw\"";
        var size = isDirect ? "''" : (capture.DiskSizeGb * 1024).ToString(CultureInfo.InvariantCulture);
        yield return Step(
            context, target, "disk", "Image FOG : disque", PlanPhase.Export,
            context.HostScript(StepPrefix + "-disk", $"ntl_disk_open {Disk} {file} {size} {FileSystem(context.Preset)} {capture.SwapMb.ToString(CultureInfo.InvariantCulture)}\nntl_disk_do {Disk} <<<ntl_disk_system"),
            target.Name);

        if (context.InstallSteps.Count > 0)
        {
            var files = LinuxFileScript.For(LinuxPayload.Files(context, context.InstallSteps), "/run/ntlike-install", StepPrefix);
            var body = $"NTL_TARGET=$NTL_SESSION/disks/{Disk}/root\n{files.Body}\nntl_disk_install {Disk}";
            yield return Step(
                context, target, "install", "Image FOG : fin de l'installation", PlanPhase.Export,
                context.HostScript(StepPrefix + "-install", body, inputs: files.Inputs, secrets: files.Secrets),
                [.. context.InstallSteps.Select(s => s.Title)]);
        }

        yield return Step(
            context, target, "boot", "Image FOG : démarrage", PlanPhase.Export, context.HostScript(StepPrefix + "-boot", $"ntl_disk_close {Disk}{LinuxRootOutputs.Keep(context)}"), "GRUB, BIOS et UEFI");

        if (isDirect)
        {
            yield return FromDisk(context, target, $"$NTL_SESSION/disks/{Disk}/disk.raw");
        }
        else
        {
            yield return Step(
                context, target, "convert", "Image FOG : disque de la machine", PlanPhase.Export,
                context.HostScript(
                    StepPrefix + "-convert",
                    "mkdir -p -- \"$(dirname -- \"$OUTPUT\")\"\nqemu-img convert -O vhdx -o subformat=dynamic -- \"$NTL_SESSION/fog.raw\" \"$OUTPUT\"\nrm -f -- \"$NTL_SESSION/fog.raw\"\nntl_give \"$OUTPUT\"",
                    new Dictionary<string, string> { ["OUTPUT"] = FogCapturePlanner.DiskPath(context.Common) }),
                FogCapturePlanner.DiskPath(context.Common));
        }
    }

    /// <summary>
    /// Image FOG d'un disque brut à table GPT qui n'est qu'une copie : ses systèmes de fichiers sont réduits, puis il est effacé.
    /// </summary>
    /// <param name="context">Contexte du plan.</param>
    /// <param name="target">Système, ou null.</param>
    /// <param name="disk">Chemin dans le système qui construit, variables bash admises.</param>
    public static PlanStep FromDisk(LinuxPlanContext context, LinuxTarget? target, string disk)
    {
        ArgumentNullException.ThrowIfNull(context);
        var folder = Folder(context.Common);
        var level = (context.Preset.Deployment.Fog.ImageCompression ?? DefaultCompression).ToString(CultureInfo.InvariantCulture);
        return Step(
            context, target, "save", "Image FOG : " + Definition(context.Common).Name, PlanPhase.Export,
            context.HostScript(StepPrefix + "-save", $"ntl_fog_image \"{disk}\" \"$OUTPUT\" {level}\nrm -f -- \"{disk}\"", new Dictionary<string, string> { ["OUTPUT"] = folder }),
            folder);
    }

    /// <summary>Après la construction : envoi de l'image par SSH, ou capture par la machine Hyper-V.</summary>
    public static IEnumerable<PlanStep> Publish(LinuxPlanContext linux)
    {
        ArgumentNullException.ThrowIfNull(linux);
        var context = linux.Common;
        if (!IsRequested(context.Preset) || !HasSystem(linux))
        {
            return [];
        }

        if (Method(context.Preset) == FogCaptureMethod.Machine)
        {
            return FogCapturePlanner.CaptureDisk(context);
        }

        return Send(context);
    }

    /// <summary>Image FOG d'un Windows : disque virtuel (celui de <c>output.virtualDisk</c> s'il a la même édition), image, envoi.</summary>
    public static IReadOnlyList<PlanStep> Windows(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var final = ImagePlanner.DescribeFinalInstallImage(context);
        if (final.Skipped)
        {
            context.Warn("NTL-FOG-032", "Une édition reste montée : l'image n'est pas capturée.", Property);
            return [];
        }

        var capture = context.Preset.Deployment.Fog.Capture;
        var index = capture.EditionIndex ?? VirtualDiskPlanner.DefaultIndex(context, final);
        DeploymentSupport.CheckProducedIndex(context, final, index, "NTL-FOG-033", Property + ".editionIndex");
        var disk = WindowsDisk(context);
        var isOurs = disk == FogCapturePlanner.DiskPath(context);
        var steps = new List<PlanStep>();
        if (isOurs)
        {
            steps.Add(VirtualDiskPlanner.CreateDisk(context, new VirtualDiskRequest(disk, capture.DiskSizeGb, index)
            {
                StepName = StepPrefix + "-disk",
                Phase = PlanPhase.Publish,
                AnswerFileIssueCode = "NTL-FOG-034",
            }));
        }

        steps.Add(new PlanStep
        {
            Id = context.StepId(StepPrefix + "-save"),
            Title = "Image FOG : " + Definition(context).Name,
            Phase = PlanPhase.Publish,
            IsLongRunning = true,
            Actions = [CreateSave(context)],
            Finally = isOurs && capture.RemoveWhenDone ? [new DeletePathAction(WinPath.GetDirectoryName(disk)!) { Description = "Suppression du disque provisoire", Effect = new ReplacedFolderEffect(WinPath.GetDirectoryName(disk)!) }] : [],
        });
        return [.. steps, .. Send(context)];
    }

    /// <summary>Image FOG du disque virtuel Windows, sans son envoi.</summary>
    public static SaveFogWindowsImageAction CreateSave(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new SaveFogWindowsImageAction(WindowsDisk(context), Folder(context), context.Preset.Deployment.Fog.ImageCompression ?? DefaultCompression);
    }

    /// <summary>Disque mis dans l'image FOG : celui que le preset produit déjà, ou un disque provisoire.</summary>
    private static string WindowsDisk(PlanContext context)
    {
        var produced = context.Preset.Output.VirtualDisk;
        return VirtualDiskPlanner.ResolveDiskPath(context) is { } path && produced.EditionIndex == context.Preset.Deployment.Fog.Capture.EditionIndex ? path : FogCapturePlanner.DiskPath(context);
    }

    private static IReadOnlyList<PlanStep> Send(PlanContext context)
    {
        if (CreateAction(context) is not { } action)
        {
            context.AddIssue(IssueSeverity.Info, "NTL-FOG-037", "Sans accès SSH au serveur FOG, l'image reste sur cet ordinateur.", "deployment.fog.ssh", $"À copier dans /images : {Folder(context)}");
            return [];
        }

        return
        [
            new PlanStep
            {
                Id = context.StepId(StepPrefix + "-publish"),
                Title = $"FOG : envoi de l'image vers {action.Ssh.Host}",
                Phase = PlanPhase.Publish,
                IsLongRunning = true,
                OnFailure = FailurePolicy.Continue,
                Actions = [action with { IsRebuilt = true }],
            },
        ];
    }

    /// <summary>Envoi seul, l'image étant faite (<c>ntlike fog capture</c>) ; null sans accès SSH.</summary>
    public static PublishFogImageAction? CreateAction(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var fog = context.Preset.Deployment.Fog;
        return FogSshSettings.ForImages(fog) is { } ssh
            ? new PublishFogImageAction(fog, Definition(context), ssh, context.Secrets) { Folder = Folder(context) }
            : null;
    }

    /// <summary>Définition de l'image, dont le type et le format sont ceux des fichiers écrits.</summary>
    internal static FogImageDefinition Definition(PlanContext context)
    {
        var isLinux = context.Preset.System == PresetSystem.Linux;
        var asked = FogImageDefinition.FromOptions(
            context.Preset.Deployment.Fog, context.Preset.Name, isLinux ? null : DeploymentSupport.Build(context), !isLinux && DeploymentSupport.IsServer(context), isLinux ? FogOperatingSystems.Linux : null);
        return new FogImageDefinition
        {
            Name = asked.Name,
            Description = asked.Description,
            Path = asked.Path,
            OsId = asked.OsId,
            ImageTypeId = FogImageTypes.SingleDiskResizable,
            ImagePartitionTypeId = FogImagePartitionTypes.Everything,
            Format = FogImageFormats.PartcloneZstd,
            Compress = asked.Compress ?? DefaultCompression,
            IsEnabled = true,
            ToReplicate = asked.ToReplicate,
            StorageGroups = asked.StorageGroups,
        };
    }

    /// <summary>Système mis dans l'image FOG ; null si l'image n'en contient aucun, ou pas celui que nomme le preset.</summary>
    internal static LinuxTarget? Target(LinuxPlanContext context)
    {
        var name = context.Preset.Deployment.Fog.Capture.Variant?.Trim();
        var systems = context.Targets.Where(t => t.Kind == LinuxTargetKind.Installed && (t.Layers.Count > 0 || context.Image.Kind == LinuxImageKind.Disk));
        return string.IsNullOrEmpty(name)
            ? systems.FirstOrDefault()
            : systems.FirstOrDefault(t => string.Equals(t.Id, name, StringComparison.OrdinalIgnoreCase) || (t.Variant is { } variant && LinuxTargets.IsNamed(variant, name)));
    }

    /// <summary>Vrai si l'image contient le système demandé ; sinon, le dit.</summary>
    private static bool HasSystem(LinuxPlanContext context)
    {
        if (Target(context) is not null)
        {
            return true;
        }

        var name = context.Preset.Deployment.Fog.Capture.Variant?.Trim();
        context.Common.Warn(
            "NTL-FOG-038",
            string.IsNullOrEmpty(name) ? "Cette image installe son système : aucune image FOG n'en est faite." : $"Variante « {name} » absente de l'image : aucune image FOG n'est faite.",
            Property + (string.IsNullOrEmpty(name) ? string.Empty : ".variant"));
        return false;
    }

    /// <summary>La construction d'un Windows en fait l'image FOG sans machine : elle a besoin d'un système Linux.</summary>
    public static bool IsWindowsRequested(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return preset is { System: PresetSystem.Windows, Deployment.Fog: { Enabled: true, Capture.Enabled: true } } && Method(preset) == FogCaptureMethod.Direct;
    }

    internal static bool IsRequested(Preset preset) => preset is { System: PresetSystem.Linux, Deployment.Fog: { Enabled: true, Capture.Enabled: true } };

    private static string FileSystem(Preset preset) => LinuxShell.Slug(preset.Deployment.Fog.Capture.FileSystem ?? "ext4");

    private static PlanStep Step(LinuxPlanContext context, LinuxTarget? target, string name, string title, PlanPhase phase, LinuxScript script, params IReadOnlyList<string> lines) => new()
    {
        Id = context.Common.StepId($"{StepPrefix}-{name}"),
        Title = title,
        Phase = phase,
        TargetLabel = target?.Name,
        IsLongRunning = true,
        Actions = [new LinuxScriptAction(script) { Description = title, Lines = lines }],
    };
}
