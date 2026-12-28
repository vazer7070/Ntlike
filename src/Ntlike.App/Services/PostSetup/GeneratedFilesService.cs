using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.PostSetup;

/// <summary>Fichier que la construction écrira dans l'image.</summary>
/// <param name="Path">Chemin dans l'image.</param>
public sealed record GeneratedFile(string Path, string Content, string Encoding, bool IsSensitive)
{
    public string Name => WinPath.GetFileName(Path);

    /// <summary>Le contenu est affiché ici (l'encodage ne concerne pas un contenu masqué).</summary>
    public string Details => IsSensitive ? Path : $"{Path} ({Encoding})";
}

/// <summary>Résultat de l'aperçu.</summary>
/// <param name="Launch">Déclencheurs de la phase système ; null si rien ne s'y exécute.</param>
public sealed record GeneratedFiles(IReadOnlyList<GeneratedFile> Files, string? Launch);

/// <summary>
/// Fichiers de post-installation que produira la construction : ceux du plan d'aperçu, avec les ajouts des autres pages
/// (domaine, FOG…). Aucun secret n'est demandé ni montré.
/// </summary>
public sealed class GeneratedFilesService
{
    private readonly ProjectSession _session;
    private readonly BuildService _build;

    public GeneratedFilesService(ProjectSession session, BuildService build)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _build = build ?? throw new ArgumentNullException(nameof(build));
    }

    public async Task<GeneratedFiles> GetAsync(CancellationToken cancellationToken = default)
    {
        var plan = await _build.CreatePlanAsync(CreateRequest(), preview: true, cancellationToken);
        var mount = plan.Layout.MountDirectoryFor(ImageTargetKind.Install);
        var files = plan.Steps
            .Where(s => s.Phase == PlanPhase.PostSetup)
            .SelectMany(s => s.Actions)
            .OfType<WriteTextFileAction>()
            .Select(a => new GeneratedFile(
                WinPath.IsUnder(a.Path, mount) ? a.Path[mount.Length..].TrimStart('\\') : a.Path,
                a.Sensitive ? PostSetupGeneratedFile.MaskedContent : a.Content,
                TextFileEncodings.DisplayName(a.Encoding),
                a.Sensitive))
            .ToList();
        var launch = plan.Steps.FirstOrDefault(s => s.Id.Contains(PostSetupTriggers.StepId, StringComparison.Ordinal))?.Title;
        return new GeneratedFiles(files, launch is null ? null : "Lancement" + launch[launch.IndexOf(" — ", StringComparison.Ordinal)..]);
    }

    /// <summary>Une seule édition suffit ; sans source, un support complet est supposé.</summary>
    private BuildRequest CreateRequest()
    {
        var edition = _session.Mounted?.Info ?? _session.SelectedEdition;
        var layout = _build.Layout;
        return new BuildRequest
        {
            SourcePath = string.IsNullOrWhiteSpace(_session.SourcePath) ? layout.MediaDirectory : _session.SourcePath,
            WorkspaceRoot = layout.Root,
            Indexes = [edition?.Index ?? 1],
            KnownImages = edition is null ? [] : [edition],
            PresetDirectory = _session.PresetPath is { Length: > 0 } path ? WinPath.GetDirectoryName(path) : null,
        };
    }
}
