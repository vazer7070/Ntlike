using System.Globalization;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Media;

/// <summary>
/// Image dont le système racine est en couches, lues dans le fichier de l'image : chaque système est ouvert à son tour, modifié, puis
/// paqueté. La classe dérivée dit comment (<see cref="Arrange"/>) et refait l'image (<see cref="Rebuild"/>).
/// </summary>
public abstract class LayeredMedia : LinuxMedia
{
    /// <summary>Programmes nécessaires sur le système qui construit, en plus de ceux des sorties.</summary>
    protected virtual IReadOnlyList<string> Tools => ["mksquashfs"];

    /// <summary>Place que prend la construction en plus de l'ISO ; null = environ trois fois la source.</summary>
    protected virtual long? Space(LinuxPlanContext context, Arrangement arrangement) => null;

    public override IEnumerable<PlanStep> Plan(LinuxPlanContext context, LinuxWork work)
    {
        var arrangement = Arrange(context, work);
        var space = Space(context, arrangement);
        if (LinuxRootOutputs.Space(context) is > 0 and var disks)
        {
            space = (space ?? (3 * context.Image.Layers.Sum(l => l.Size))) + disks;
        }

        yield return Open(context, [.. Tools.Concat(LinuxRootOutputs.Tools(context)).Distinct()], space);
        foreach (var step in arrangement.First)
        {
            yield return step;
        }

        var source = new Dictionary<string, string> { ["SOURCE"] = context.Common.Request.SourcePath };
        foreach (var job in arrangement.Jobs)
        {
            var target = job.Work.Target;
            var id = Folder(target);
            yield return Host(
                context, target, "mount", "Ouverture de l'image", PlanPhase.Mount,
                context.HostScript($"mount-{id}", $"ntl_open_layers {(job.IsReplaced ? "--into " : string.Empty)}{id} \"$SOURCE\" {string.Join(' ', job.Layers.Select(l => Part(l, job.Rebuilt)))}", source),
                [.. job.Layers.Select(l => $"{l.Name}, {FrenchFormat.Size(l.Size)}")]);
            foreach (var step in Edit(context, job.Work))
            {
                yield return step;
            }

            foreach (var step in job.Extra)
            {
                yield return step;
            }

            foreach (var step in LinuxRootOutputs.Plan(context, target))
            {
                yield return step;
            }

            yield return Host(
                context, target, "pack", "Système de fichiers", PlanPhase.Export,
                context.HostScript($"pack-{id}", $"ntl_close_layers {id}\n{job.Pack}\nntl_drop_layers {id}", source),
                job.Lines);
        }

        foreach (var step in arrangement.Last)
        {
            yield return step;
        }

        foreach (var step in Rebuild(context, work, arrangement))
        {
            yield return step;
        }

        yield return Close(context);
    }

    /// <summary>Un système à ouvrir et à paqueter.</summary>
    /// <param name="Work">Système et étapes.</param>
    /// <param name="Pack">Instructions qui paquettent le système fermé.</param>
    protected sealed record LayerJob(LinuxTargetWork Work, string Pack)
    {
        /// <summary>Couches ouvertes.</summary>
        public IReadOnlyList<LinuxLayer> Layers { get; init; } = Work.Target.Layers;

        /// <summary>La dernière couche est refaite, au lieu d'en recevoir une autre au-dessus d'elle.</summary>
        public bool IsReplaced { get; init; }

        /// <summary>Tout le système est paqueté, et non ses seules modifications.</summary>
        public bool IsWhole { get; init; }

        /// <summary>Couches déjà refaites par le plan, par chemin sur le support : ce système emploie les nouvelles.</summary>
        public IReadOnlyCollection<string> Rebuilt { get; init; } = [];

        /// <summary>Étapes du type d'image, après celles des modules.</summary>
        public List<PlanStep> Extra { get; } = [];

        /// <summary>Détails de l'aperçu du paquetage.</summary>
        public IReadOnlyList<string> Lines { get; init; } = [];
    }

    /// <summary>Façon dont les systèmes sont ouverts et paquetés, et ce qui change sur le support.</summary>
    protected sealed class Arrangement
    {
        /// <summary>Étapes placées avant l'ouverture du premier système.</summary>
        public List<PlanStep> First { get; } = [];

        public List<LayerJob> Jobs { get; } = [];

        /// <summary>Étapes placées après la fermeture du dernier système.</summary>
        public List<PlanStep> Last { get; } = [];

        /// <summary>Fichiers calculés, écrits avant ceux des modules.</summary>
        public List<LinuxFile> Files { get; } = [];

        /// <summary>Chemins et motifs qui n'ont plus d'objet.</summary>
        public List<string> Remove { get; } = [];

        /// <summary>Instructions exécutées quand le contenu du support est en place.</summary>
        public List<string> Script { get; } = [];
    }

    /// <summary>Par défaut, tous les systèmes, chacun avec sa couche <c>$NTL_SESSION/layers/ID.squashfs</c>.</summary>
    protected virtual Arrangement Arrange(LinuxPlanContext context, LinuxWork work)
    {
        var arrangement = new Arrangement();
        arrangement.Jobs.AddRange(work.Targets.Select(t => new LayerJob(t, $"ntl_pack_layer {Folder(t.Target)} {Compression(context.Options.Output.Compression)}") { Lines = ["Couche des modifications"] }));
        return arrangement;
    }

    /// <summary>Refait l'image avec les couches paquetées, le contenu demandé par les modules et les étapes de fin d'installation.</summary>
    protected virtual IEnumerable<PlanStep> Rebuild(LinuxPlanContext context, LinuxWork work, Arrangement arrangement) =>
    [
        Host(
            context, null, "collect", "Résultat", PlanPhase.Export,
            context.HostScript("collect", "ntl_deliver_layers \"$SOURCE\" \"$OUTPUT\"", new Dictionary<string, string> { ["SOURCE"] = context.Common.Request.SourcePath, ["OUTPUT"] = context.Common.Layout.OutputDirectory }),
            context.Common.Layout.OutputDirectory),
    ];

    public override IReadOnlyList<(string Label, string Path)> Outputs(LinuxPlanContext context) =>
    [
        .. context.Targets.Select(t => (t.Name, WinPath.Combine(context.Common.Layout.OutputDirectory, t.Id + ".squashfs"))),
        .. LinuxRootOutputs.Describe(context),
    ];

    /// <summary>Nom de la compression pour <c>ntl_pack_layer</c> ; <c>same</c> : celle de l'image.</summary>
    protected static string Compression(LinuxCompression compression) => compression switch
    {
        LinuxCompression.Xz => "xz",
        LinuxCompression.Gzip => "gzip",
        LinuxCompression.Zstd => "zstd",
        _ => "same",
    };

    /// <summary>Dossier de travail d'un système ; son identifiant est sans effet dans un script (<see cref="LinuxTargets.Of"/>).</summary>
    protected static string Folder(LinuxTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return "sys-" + target.Id;
    }

    /// <summary>Couche, telle que l'attend <c>ntl_mount_layer</c>.</summary>
    protected static string Part(LinuxLayer layer, IReadOnlyCollection<string> rebuilt) => layer.Path is { } path && rebuilt.Contains(path)
        ? LinuxShell.Quote("@" + path)
        : LinuxShell.Quote(string.Create(CultureInfo.InvariantCulture, $"{layer.Offset}:{layer.Size}:{layer.Format.ToString().ToLowerInvariant()}:{layer.Path}"));
}
