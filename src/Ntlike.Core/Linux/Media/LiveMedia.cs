using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Kernel;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.Media;

/// <summary>Support live d'Ubuntu ou de Debian : dépôt du support, initramfs, commandes au démarrage, noyau, ISO.</summary>
public abstract class LiveMedia : LayeredMedia
{
    /// <summary>initramfs ajouté, depuis la racine du support.</summary>
    private const string AddedInitrd = "/ntlike/initrd.img";

    protected override IReadOnlyList<string> Tools => ["mksquashfs", "unsquashfs", "xorriso", "python3", "cpio", "gpg", "dpkg-deb"];

    protected override Arrangement Arrange(LinuxPlanContext context, LinuxWork work)
    {
        var arrangement = new Arrangement();
        if (!IsRebuilt(context))
        {
            AddOutputs(context, work, arrangement);
            return arrangement;
        }

        Start(context, work, arrangement);
        Systems(context, work, arrangement, HasRepositoryWork(context, work));
        Repository(context, work, arrangement);
        if (Initrd(context, work) is { } initrd)
        {
            arrangement.Last.Add(initrd);
        }

        AddOutputs(context, work, arrangement);
        return arrangement;
    }

    /// <summary>Le support est refait : pour l'ISO, ou pour son contenu livré à part.</summary>
    private static bool IsRebuilt(LinuxPlanContext context) => context.Options.Output is { Iso.Enabled: true } or { Content.Enabled: true };

    /// <summary>Ouvre aussi les systèmes que l'ISO garde tels quels et dont une autre sortie a besoin (disque, archive, image FOG).</summary>
    private static void AddOutputs(LinuxPlanContext context, LinuxWork work, Arrangement arrangement) =>
        arrangement.Jobs.AddRange(work.Targets.Where(t => arrangement.Jobs.All(j => j.Work != t) && LinuxRootOutputs.Plan(context, t.Target).Any()).Select(t => new LayerJob(t, ":")).ToList());

    /// <summary>Systèmes à ouvrir et changements du support qu'ils entraînent.</summary>
    /// <param name="isRepositoryChanged">Chaque système installé doit être ouvert, même sans modification : il reçoit la clé du nouveau dépôt.</param>
    private protected abstract void Systems(LinuxPlanContext context, LinuxWork work, Arrangement arrangement, bool isRepositoryChanged);

    /// <summary>Exécute ces commandes au démarrage de la session live.</summary>
    private protected abstract void Start(LinuxWork work, Arrangement arrangement, string commands);

    /// <remarks>Rien n'est extrait : la place va aux modifications, aux couches refaites et à celles qui sont allégées.</remarks>
    protected override long? Space(LinuxPlanContext context, Arrangement arrangement)
    {
        const long Gigabyte = 1L << 30;
        if (!IsRebuilt(context) || context.Options.Output.Content.Enabled || context.Options.Output.Disk.Enabled || context.Options.Output.Archive.Enabled)
        {
            return null;
        }

        // Une étape d'allègement refait une couche existante.
        var compacted = arrangement.Last.Any(s => s.Phase == PlanPhase.Export) ? context.Image.Layers.Sum(l => l.Size) : 0;
        return arrangement.Jobs.Count == 0 && arrangement.First.Count == 0 ? Gigabyte / 4 : Gigabyte + compacted + arrangement.Jobs.Sum(j => Gigabyte + (j.IsWhole ? j.Layers.Sum(l => l.Size) : 0));
    }

    protected override IEnumerable<PlanStep> Rebuild(LinuxPlanContext context, LinuxWork work, Arrangement arrangement) => IsRebuilt(context)
        ? RebuildIso(
            context,
            [
                .. arrangement.Files,
                .. LinuxBootMenus.Apply(context.Image, work.Content, context.Options.Media),
                .. LinuxInstallPayload.Files(context, work.Install),
                .. work.Content.Files,
            ],
            [.. arrangement.Remove, .. work.Content.Remove],
            arrangement.Script.Count > 0 ? string.Join('\n', arrangement.Script) : null)
        : [];

    public override IReadOnlyList<(string Label, string Path)> Outputs(LinuxPlanContext context) =>
    [
        .. IsoOutputs(context),
        .. LinuxRootOutputs.Describe(context),
    ];

    /// <summary>Le noyau et l'initrd du support suivent ceux du système qu'il démarre.</summary>
    private protected static void Kernel(LinuxPlanContext context, LayerJob job, bool isForced = false)
    {
        if ((!isForced && job.Work.Steps.All(s => s.Stage != LinuxStage.Kernel && s.Name != "kernel-initramfs")) || LinuxBootMenus.Main(context.Image) is not { Kernel: { } kernel, Initrds: [var initrd, ..] })
        {
            return;
        }

        var id = Folder(job.Work.Target);
        job.Extra.Add(Host(
            context, job.Work.Target, "live-kernel", "Noyau du support", PlanPhase.Media,
            context.HostScript($"live-kernel-{id}", $"ntl_casper_kernel {id} \"$SOURCE\" {LinuxShell.Quote(kernel)} {LinuxShell.Quote(initrd)}", Source(context)),
            kernel, initrd));
    }

    /// <summary>Étape propre au type d'image, dans un système ouvert.</summary>
    internal static PlanStep Inside(LinuxPlanContext context, LinuxTarget target, LinuxStep step) => Edit(context, new LinuxTargetWork(target, [step])).Single();

    internal static Dictionary<string, string> Source(LinuxPlanContext context) => new() { ["SOURCE"] = context.Common.Request.SourcePath };

    /// <summary>Fichiers à ajouter à l'initramfs du support, ou null.</summary>
    /// <remarks>Après les systèmes : leurs étapes ont pu refaire l'initrd du support, où l'archive ajoutée doit trouver sa place.</remarks>
    internal static PlanStep? Initrd(LinuxPlanContext context, LinuxWork work)
    {
        var files = context.Options.Media.InitrdFiles.Where(f => !string.IsNullOrWhiteSpace(f.Source)).ToList();
        if (files.Count == 0)
        {
            return null;
        }

        var inputs = files.Select((f, i) => new LinuxInput($"initrd-{i + 1}", context.HostPath(f.Source.Trim()))).ToList();
        var paths = files.Select(LinuxMediaModule.Target).ToList();
        var original = LinuxBootMenus.Main(context.Image)?.Initrds.FirstOrDefault() ?? string.Empty;
        work.Content.Initrds.Add(AddedInitrd);
        return Host(
            context, null, "initrd-files", "Initramfs du support", PlanPhase.Media,
            context.HostScript(
                "initrd-files",
                $"ntl_initrd_files \"$SOURCE\" {LinuxShell.Quote(original)} " + string.Join(' ', inputs.Select((n, i) => $"{n.Name} {LinuxShell.Quote(LinuxMediaModule.Name(files[i]))} {LinuxShell.Quote("/" + paths[i])}")),
                Source(context), inputs),
            [.. paths.Select(p => "/" + p)]);
    }

    /// <summary>Des commandes sont à lancer au démarrage de la session live.</summary>
    private protected static bool HasStart(LinuxPlanContext context) => context.Options.Media.StartCommands.Any(c => !string.IsNullOrWhiteSpace(c));

    /// <summary>Ces commandes, en un script, ou null.</summary>
    internal static string? StartScript(LinuxPlanContext context) => HasStart(context)
        ? "#!/bin/bash\n" + string.Join('\n', context.Options.Media.StartCommands.Where(c => !string.IsNullOrWhiteSpace(c))).ReplaceLineEndings("\n") + "\n"
        : null;

    private void Start(LinuxPlanContext context, LinuxWork work, Arrangement arrangement)
    {
        if (HasStart(context))
        {
            Start(work, arrangement, StartScript(context)!);
        }
    }

    /// <summary>Le dépôt du support change : paquets ajoutés, ou retraits et copies qui touchent ses dossiers.</summary>
    private static bool HasRepositoryWork(LinuxPlanContext context, LinuxWork work) => Packages(context).Count > 0
        || work.Content.Remove.Any(r => LinuxMediaModule.CanRemove(r, "pool") || LinuxMediaModule.CanRemove(r, "dists"))
        || work.Content.Files.Any(f => (f.Path.TrimEnd('/') + "/").StartsWith("pool/", StringComparison.Ordinal));

    private static List<string> Packages(LinuxPlanContext context) => context.Options.Media.Packages.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();

    private static void Repository(LinuxPlanContext context, LinuxWork work, Arrangement arrangement)
    {
        if (!HasRepositoryWork(context, work))
        {
            return;
        }

        arrangement.First.Add(Host(context, null, "pool-key", "Clé du dépôt du support", PlanPhase.Media, context.HostScript("pool-key", "ntl_pool_key"), "Signature à usage unique"));
        var packages = Packages(context);
        var systems = arrangement.Jobs.Where(j => j.Work.Target.Kind == LinuxTargetKind.Installed).ToList();
        if (packages.Count > 0)
        {
            var inputs = new List<LinuxInput>();
            var names = packages.Select(p =>
            {
                if (!LinuxMediaModule.IsFile(p))
                {
                    return LinuxShell.Quote(p);
                }

                inputs.Add(new LinuxInput($"media-package-{inputs.Count + 1}{(p.EndsWith(".deb", StringComparison.OrdinalIgnoreCase) ? ".deb" : string.Empty)}", context.HostPath(p)));
                return $"\"$NTL_DIR/inputs/{inputs[^1].Name}\"";
            }).ToList();
            foreach (var job in systems)
            {
                job.Extra.Add(Inside(context, job.Work.Target, new LinuxStep
                {
                    Name = "media-packages",
                    Title = "Paquets joints au support",
                    Phase = PlanPhase.Media,
                    Body = "ntl_media_packages " + string.Join(' ', names),
                    Lines = packages,
                    Inputs = inputs,
                    NeedsNetwork = true,
                    IsLongRunning = true,
                }));
            }
        }

        // Ce que les installeurs posent d'eux-mêmes, d'après le micrologiciel, les disques et les réponses.
        string[] needed =
        [
            "linux-generic", work.Content.InstalledKernel ?? "linux-generic", "shim-signed", "grub-efi-amd64-signed", "grub-efi-arm64-signed", "grub-efi-amd64", "grub-pc", "efibootmgr", "openssh-server",
            "lvm2", "mdadm", "cryptsetup-initramfs", .. packages.Where(p => !LinuxMediaModule.IsFile(p)).Select(p => "+" + p),
        ];
        arrangement.Script.Add("ntl_pool_build \"$SOURCE\"");
        arrangement.Script.Add($"ntl_pool_check {string.Join(' ', needed.Distinct().Select(LinuxShell.Quote))} -- {string.Join(' ', systems.Select(s => Folder(s.Work.Target)))}".TrimEnd());
    }

    /// <summary>Noyau ajouté au système, posé aussi dans la session live.</summary>
    private protected static LinuxStep? LiveKernel(LinuxPlanContext context) => context.Options.Media.InstalledKernel && context.Options.Kernel.Install.Count > 0
        ? LinuxKernelModule.Kernels(context, new LinuxKernelOptions { Install = context.Options.Kernel.Install })
        : null;
}
