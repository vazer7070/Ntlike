using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Linux.Media;

/// <summary>
/// Support dont tout le système est dans un fichier, squashfs ou erofs, parfois avec un disque ext4 à l'intérieur : il est ouvert, modifié et refait
/// dans la même forme. C'est la session live, et souvent le système que son installeur copie.
/// </summary>
public abstract class LiveRootMedia : LayeredMedia
{
    protected override IReadOnlyList<string> Tools => ["mksquashfs", "mkfs.erofs", "mkfs.ext4", "xorriso", "python3", "cpio", "mcopy", "implantisomd5"];

    /// <summary>Étapes à faire dans la session live.</summary>
    private protected virtual IReadOnlyList<LinuxStep> LiveSteps(LinuxPlanContext context, LinuxTargetWork part) => part.Steps;

    /// <summary>Étapes jointes au support, pour la fin de l'installation.</summary>
    private protected virtual IReadOnlyList<LinuxStep> InstallSteps(LinuxPlanContext context, LinuxWork work) => work.Install;

    /// <summary>Vrai si l'installeur de la session doit être réglé pour lancer ces étapes.</summary>
    private protected virtual bool NeedsHook(LinuxPlanContext context) => true;

    /// <summary>Instructions exécutées une fois le système refait et tous les fichiers en place, avant la copie des menus dans la partition EFI.</summary>
    private protected virtual string Finish(LinuxPlanContext context, bool isRebuilt) => string.Empty;

    protected override Arrangement Arrange(LinuxPlanContext context, LinuxWork work)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(work);
        var arrangement = new Arrangement();
        if (work.Targets.FirstOrDefault(t => t.Target.Kind == LinuxTargetKind.Installed) is not { Target.Layers.Count: > 0 } whole)
        {
            return arrangement;
        }

        var hasOutputs = LinuxRootOutputs.Plan(context, whole.Target).Any();
        if (!context.Options.Output.Iso.Enabled)
        {
            arrangement.Jobs.Add(new LayerJob(whole, ":"));
            return arrangement;
        }

        if (LiveMedia.Initrd(context, work) is { } initrd)
        {
            arrangement.First.Add(initrd);
        }

        var part = hasOutputs ? whole : whole with { Steps = LiveSteps(context, whole) };
        var extra = Extra(context, work).ToList();
        if (part.Steps.Count == 0 && extra.Count == 0)
        {
            if (hasOutputs)
            {
                arrangement.Jobs.Add(new LayerJob(whole, ":"));
            }

            return arrangement;
        }

        var layer = part.Target.Layers[^1];
        var id = Folder(part.Target);
        var job = new LayerJob(part, $"ntl_live_pack {id} \"$SOURCE\" {LinuxShell.Quote(layer.Path ?? string.Empty)} {Compression(context.Options.Output.Compression)}")
        {
            IsWhole = true,
            Lines = ["/" + layer.Path],
        };
        extra.Add(new LinuxStep { Name = "live-labels", Title = "Étiquettes de SELinux", Phase = PlanPhase.Cleanup, Body = "ntl_labels --live" });
        job.Extra.AddRange(extra.Select(s => LiveMedia.Inside(context, part.Target, s)));
        AddKernel(context, job);
        arrangement.Jobs.Add(job);
        return arrangement;
    }

    protected override IEnumerable<PlanStep> Rebuild(LinuxPlanContext context, LinuxWork work, Arrangement arrangement)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(arrangement);
        return context.Options.Output.Iso.Enabled
            ? AnacondaMedia.Rebuild(
                context,
                [.. arrangement.Files, .. LinuxBootMenus.Apply(context.Image, work.Content, context.Options.Media), .. work.Content.Files, .. LinuxInstallPayload.Files(context, InstallSteps(context, work))],
                [.. arrangement.Remove, .. work.Content.Remove],
                [], Finish(context, arrangement.Jobs.Any(j => j.IsWhole)), string.Empty)
            : [];
    }

    public override IReadOnlyList<(string Label, string Path)> Outputs(LinuxPlanContext context) =>
    [
        .. context.Options.Output.Iso.Enabled ? new[] { ("ISO", IsoPath(context)) } : [],
        .. LinuxRootOutputs.Describe(context),
    ];

    private IEnumerable<LinuxStep> Extra(LinuxPlanContext context, LinuxWork work)
    {
        if (LiveMedia.StartScript(context) is { } commands)
        {
            yield return new LinuxStep { Name = "live-start", Title = "Commandes au démarrage", Phase = PlanPhase.Media, Body = "ntl_live_start " + LinuxShell.Quote(commands) };
        }

        if (NeedsHook(context) && InstallSteps(context, work).Count > 0)
        {
            yield return new LinuxStep { Name = "live-install", Title = "Étapes de fin d'installation", Phase = PlanPhase.Media, Body = "ntl_live_install " + LinuxShell.Quote(LinuxShell.Template("install/media.sh")) };
        }
    }

    /// <summary>Le noyau et l'initrd du support suivent ceux du système qu'il démarre.</summary>
    private static void AddKernel(LinuxPlanContext context, LayerJob job)
    {
        if (job.Work.Steps.All(s => s.Stage != LinuxStage.Kernel && s.Name != "kernel-initramfs"))
        {
            return;
        }

        var entries = LinuxBootMenus.Read(context.Image).Where(e => e.StartsImage).ToList();
        var kernels = entries.Select(e => e.Kernel!).Distinct(StringComparer.Ordinal).ToList();
        // Le microcode est dans un initrd à part, chargé avant l'autre.
        var initrds = entries.SelectMany(e => e.Initrds).Where(i => !i.Contains("ucode", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).ToList();
        if (kernels.Count == 0 || initrds.Count == 0)
        {
            return;
        }

        var id = Folder(job.Work.Target);
        job.Extra.Add(Host(
            context, job.Work.Target, "live-kernel", "Noyau du support", PlanPhase.Media,
            context.HostScript($"live-kernel-{id}", $"ntl_live_kernel {id} \"$SOURCE\" {string.Join(' ', kernels.Select(LinuxShell.Quote))} -- {string.Join(' ', initrds.Select(LinuxShell.Quote))}", LiveMedia.Source(context)),
            [.. kernels, .. initrds]));
    }
}
