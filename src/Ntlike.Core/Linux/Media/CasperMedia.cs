using System.Globalization;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Media;

/// <summary>
/// Image casper : couches squashfs lues dans l'ISO, modifications gardées dans une couche de plus. Prototype : la couche est écrite dans
/// l'espace de travail ; l'équipe « casper » la place dans l'ISO.
/// </summary>
public sealed class CasperMedia : LinuxMedia
{
    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.Casper, LinuxImageKind.RootFileSystem];

    public override IEnumerable<PlanStep> Plan(LinuxPlanContext context, IReadOnlyList<LinuxStep> steps)
    {
        var layers = context.Image.Layers;
        var ranges = string.Join(' ', layers.Select(l => string.Create(CultureInfo.InvariantCulture, $"{l.Offset}:{l.Size}")));
        yield return Open(context, ["mksquashfs"], new LinuxScriptAction(
            context.HostScript("open", $"ntl_open_layers \"$SOURCE\" {ranges}", new Dictionary<string, string> { ["SOURCE"] = context.Common.Request.SourcePath }))
        {
            Description = "Couches du système racine",
            Lines = layers.Select(l => $"{l.Name}, {FrenchFormat.Size(l.Size)}").ToList(),
        });

        foreach (var step in Edit(context, steps))
        {
            yield return step;
        }

        var output = OutputPath(context);
        yield return new PlanStep
        {
            Id = context.Common.StepId("linux-pack"),
            Title = "Système de fichiers",
            Phase = PlanPhase.Export,
            IsLongRunning = true,
            Actions =
            [
                new LinuxScriptAction(context.HostScript(
                    "pack",
                    $"ntl_leave_root\nntl_pack \"$NTL_SESSION/upper\" \"$OUTPUT\" {Compression(context.Options.Output.Compression)}",
                    new Dictionary<string, string> { ["OUTPUT"] = output }))
                {
                    Description = "Couche des modifications",
                    Lines = [output],
                },
            ],
        };
        yield return Close(context);
    }

    public override IReadOnlyList<(string Label, string Path)> Outputs(LinuxPlanContext context) => [("Système de fichiers", OutputPath(context))];

    private static string OutputPath(LinuxPlanContext context) =>
        context.Options.Output.Path is { Length: > 0 } path
            ? context.Common.ExpandTokens(path)
            : WinPath.Combine(context.Common.Layout.OutputDirectory, "ntlike.squashfs");

    private static string Compression(LinuxCompression compression) => compression switch
    {
        LinuxCompression.Xz => "xz",
        LinuxCompression.Gzip => "gzip",
        _ => "zstd",
    };
}
