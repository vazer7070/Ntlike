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
/// ses modifications sont paquetées dans une couche <c>$NTL_SESSION/layers/ID.squashfs</c>. La classe dérivée refait l'ISO.
/// </summary>
public abstract class LayeredMedia : LinuxMedia
{
    /// <summary>Programmes nécessaires sur le système qui construit, en plus de ceux des sorties.</summary>
    protected virtual IReadOnlyList<string> Tools => ["mksquashfs"];

    public override IEnumerable<PlanStep> Plan(LinuxPlanContext context, LinuxWork work)
    {
        yield return Open(context, [.. Tools.Concat(LinuxRootOutputs.Tools(context.Options.Output)).Distinct()]);
        foreach (var part in work.Targets)
        {
            var target = part.Target;
            var id = LinuxShell.Quote(target.Id);
            var ranges = string.Join(' ', target.Layers.Select(l => string.Create(CultureInfo.InvariantCulture, $"{l.Offset}:{l.Size}")));
            yield return Host(
                context, target, "mount", "Ouverture de l'image", PlanPhase.Mount,
                context.HostScript($"mount-{target.Id}", $"ntl_open_layers {id} \"$SOURCE\" {ranges}", new Dictionary<string, string> { ["SOURCE"] = context.Common.Request.SourcePath }),
                [.. target.Layers.Select(l => $"{l.Name}, {FrenchFormat.Size(l.Size)}")]);
            foreach (var step in Edit(context, part))
            {
                yield return step;
            }

            foreach (var step in LinuxRootOutputs.Plan(context, target))
            {
                yield return step;
            }

            yield return Host(
                context, target, "pack", "Système de fichiers", PlanPhase.Export,
                context.HostScript($"pack-{target.Id}", $"ntl_close_layers {id}\nntl_pack_layer {id} {Compression(context.Options.Output.Compression)}"),
                "Couche des modifications");
        }

        foreach (var step in Rebuild(context, work))
        {
            yield return step;
        }

        yield return Close(context);
    }

    /// <summary>Refait l'image avec les couches paquetées, le contenu demandé par les modules et les étapes de fin d'installation.</summary>
    protected virtual IEnumerable<PlanStep> Rebuild(LinuxPlanContext context, LinuxWork work) =>
    [
        Host(
            context, null, "collect", "Résultat", PlanPhase.Export,
            context.HostScript("collect", "mkdir -p -- \"$OUTPUT\"\ncp -- \"$NTL_SESSION\"/layers/*.squashfs \"$OUTPUT\"/", new Dictionary<string, string> { ["OUTPUT"] = context.Common.Layout.OutputDirectory }),
            context.Common.Layout.OutputDirectory),
    ];

    public override IReadOnlyList<(string Label, string Path)> Outputs(LinuxPlanContext context) =>
    [
        .. context.Targets.Select(t => (t.Name, WinPath.Combine(context.Common.Layout.OutputDirectory, t.Id + ".squashfs"))),
        .. LinuxRootOutputs.Describe(context),
    ];

    /// <summary>Nom de la compression pour <c>mksquashfs</c>.</summary>
    protected static string Compression(LinuxCompression compression) => compression switch
    {
        LinuxCompression.Xz => "xz",
        LinuxCompression.Gzip => "gzip",
        _ => "zstd",
    };
}
