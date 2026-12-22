using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;

namespace Ntlike.App.Services.Integrate;

/// <summary>Données d'une analyse, copiées de la session pour être lues hors du fil de l'interface.</summary>
/// <param name="Preset">Copie des sections du preset utiles à l'analyse.</param>
/// <param name="SourcePath">Source choisie, ou null : un support complet est alors supposé.</param>
/// <param name="Edition">Édition choisie, ou null.</param>
public sealed record AnalysisRequest(Preset Preset, IntegrationPaths Paths, string? SourcePath, WimImageInfo? Edition)
{
    /// <param name="sections">Preset réduit aux sections utiles ; il est copié.</param>
    public static AnalysisRequest FromSession(ProjectSession session, Preset sections)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new AnalysisRequest(NtlikeJson.Clone(sections), IntegrationPaths.FromSession(session), session.SourcePath, session.SelectedEdition);
    }
}

/// <summary>
/// Contexte de planification utilisé pour un aperçu : les pages interrogent les planificateurs du moteur sur une copie réduite
/// du preset, sans produire de plan ni toucher à l'image. Leurs remarques sont ainsi celles de la construction.
/// </summary>
internal static class AnalysisContext
{
    public static PlanContext Create(AnalysisRequest request, IPlanInputs inputs)
    {
        var layout = new WorkspaceLayout(request.Paths.WorkspaceRoot);
        var build = new BuildRequest
        {
            SourcePath = string.IsNullOrWhiteSpace(request.SourcePath) ? layout.MediaDirectory : request.SourcePath,
            WorkspaceRoot = layout.Root,
            PresetDirectory = request.Paths.PresetDirectory,
            Indexes = [request.Edition?.Index ?? 1],
            KnownImages = request.Edition is { } edition ? [edition] : [],
        };
        return new PlanContext(request.Preset, build, layout, SecretResolver.Basic, inputs: inputs);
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
