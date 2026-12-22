using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.Services.Integrate;

/// <summary>
/// Contexte de planification utilisé pour un aperçu : les pages interrogent les planificateurs du moteur sur une copie réduite
/// du preset, sans produire de plan ni toucher à l'image. Leurs remarques sont ainsi celles de la construction.
/// </summary>
internal static class AnalysisContext
{
    /// <param name="preset">Copie du preset (lue hors du fil de l'interface).</param>
    /// <param name="sourcePath">Source choisie, ou null : un support complet est alors supposé.</param>
    public static PlanContext Create(Preset preset, IntegrationPaths paths, string? sourcePath, WimImageInfo? edition, IPlanInputs inputs)
    {
        var layout = new WorkspaceLayout(paths.WorkspaceRoot);
        var build = new BuildRequest
        {
            SourcePath = string.IsNullOrWhiteSpace(sourcePath) ? layout.MediaDirectory : sourcePath,
            WorkspaceRoot = layout.Root,
            PresetDirectory = paths.PresetDirectory,
            Indexes = [edition?.Index ?? 1],
            KnownImages = edition is null ? [] : [edition],
        };
        return new PlanContext(preset, build, layout, SecretResolver.Basic, inputs: inputs);
    }

    /// <summary>Image traitée ; x64 tant qu'aucune édition n'est choisie.</summary>
    public static ImageTarget CreateTarget(PlanContext context, WimImageInfo? edition, ImageTargetKind kind) => new()
    {
        Kind = kind,
        ImageFile = context.InstallImagePath,
        Index = kind switch
        {
            ImageTargetKind.Install => edition?.Index ?? 1,
            ImageTargetKind.BootSetup => 2,
            _ => 1,
        },
        Name = kind == ImageTargetKind.Install ? edition?.Name : null,
        Info = kind == ImageTargetKind.Install ? edition : null,
        Architecture = edition?.Architecture is { } known && known != ImageArchitecture.Unknown ? known : ImageArchitecture.Amd64,
        Build = kind is ImageTargetKind.Install or ImageTargetKind.WinRE ? edition?.Build : null,
        MountDirectory = context.Layout.MountDirectoryFor(kind),
    };
}
