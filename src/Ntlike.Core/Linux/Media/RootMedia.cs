using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Linux.Media;

/// <summary>Système racine seul : squashfs, archive, distribution WSL, dossier.</summary>
/// <remarks>Ses résultats sont ceux de <see cref="LinuxRootOutputs"/> : sans rien demander, le format de la source.</remarks>
public sealed class RootMedia : LayeredMedia
{
    /// <summary>Squashfs provisoire d'une archive, sous <c>$NTL_SESSION/media</c>.</summary>
    private const string Converted = "source.squashfs";

    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.RootFileSystem];

    protected override IReadOnlyList<string> Tools => ["mksquashfs", "pv"];

    protected override Arrangement Arrange(LinuxPlanContext context, LinuxWork work)
    {
        var arrangement = new Arrangement();
        var isArchive = context.Image.Layers.Any(l => l.Format == LinuxLayerFormat.Archive);
        if (isArchive)
        {
            arrangement.First.Add(Host(
                context, null, "convert", "Lecture de l'archive", PlanPhase.Mount,
                context.HostScript("convert", $"ntl_archive_read \"$SOURCE\" \"$NTL_SESSION/media/{Converted}\"", new Dictionary<string, string> { ["SOURCE"] = context.Common.Request.SourcePath }),
                context.Common.Request.SourcePath));
        }

        arrangement.Jobs.AddRange(work.Targets.Select(t => isArchive
            ? new LayerJob(t, ":") { Layers = [.. t.Target.Layers.Select(l => l with { Path = Converted, Format = LinuxLayerFormat.SquashFs })], Rebuilt = [Converted] }
            : new LayerJob(t, ":")));
        return arrangement;
    }

    protected override IEnumerable<PlanStep> Rebuild(LinuxPlanContext context, LinuxWork work, Arrangement arrangement) => [];

    public override IReadOnlyList<(string Label, string Path)> Outputs(LinuxPlanContext context) => LinuxRootOutputs.Describe(context);
}
