using Ntlike.App.Services.Integrate;
using Ntlike.Core.Additions;
using Ntlike.Core.Imaging;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Desktop;

/// <summary>Problème d'un élément du preset.</summary>
/// <param name="Property">Propriété concernée (nom JSON), ou vide pour l'élément entier.</param>
public sealed record AdditionIssue(string Property, ValidationIssue Issue);

/// <summary>Résultat de l'examen d'un élément.</summary>
/// <param name="Facts">Ce qui a été lu dans ses fichiers, ou null.</param>
public sealed record AdditionReport(IReadOnlyList<AdditionIssue> Issues, object? Facts);

/// <summary>Élément à examiner seul.</summary>
/// <param name="Sections">Preset réduit à l'élément ; il est copié avant l'examen.</param>
/// <param name="ItemPath">Chemin de l'élément dans <paramref name="Sections"/> (ex. <c>additions.fonts[0]</c>).</param>
internal sealed record AdditionQuery(Preset Sections, string ItemPath)
{
    /// <summary>Lit ce que l'élément contient ; reçoit les étapes prévues par le moteur.</summary>
    public Func<PlanContext, IReadOnlyList<PlanStep>, object?>? ReadFacts { get; init; }
}

/// <summary>
/// Examine un ajout (<c>additions</c>, <c>settings.appearance</c>, <c>media</c>) avec les règles et les planificateurs du moteur,
/// sans produire de plan : les remarques et le contenu lu sont ceux de la construction.
/// </summary>
public sealed class AdditionInspector
{
    /// <summary>Remplace un secret demandé ou lu à la construction : 8 caractères, longueur acceptée pour une clé Wi-Fi.</summary>
    private const string UnknownSecret = "00000000";

    private readonly ProjectSession _session;
    private readonly IPlanInputs _inputs;
    private readonly IReadOnlyList<ISecretProtector> _protectors;

    public AdditionInspector(ProjectSession session, IPlanInputs inputs, IEnumerable<ISecretProtector> protectors)
    {
        ArgumentNullException.ThrowIfNull(protectors);
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
        _protectors = protectors.ToList();
    }

    /// <summary>À appeler sur le fil de l'interface ; les fichiers sont lus hors de ce fil.</summary>
    internal async Task<AdditionReport> InspectAsync(AdditionQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var edition = _session.Mounted?.Info ?? _session.SelectedEdition;
        var request = AnalysisRequest.FromSession(_session, query.Sections) with { Edition = edition };
        var linux = _session.LinuxImage;
        return await Task.Run(() => request.Preset.System == PresetSystem.Linux ? InspectLinux(query, request.Preset, linux) : Inspect(query, request, cancellationToken), cancellationToken)
            .WaitAsync(cancellationToken);
    }

    /// <summary>Lit un fichier de l'ordinateur ; null s'il est absent, illisible ou plus gros que la limite.</summary>
    internal async Task<byte[]?> ReadAsync(string path, long maxSize, CancellationToken cancellationToken)
    {
        return await Task.Run(() =>
        {
            try
            {
                return _inputs.GetFileSize(path) is { } size && size <= maxSize ? _inputs.TryReadBytes(path) : null;
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                return null;
            }
        }, cancellationToken).WaitAsync(cancellationToken);
    }

    /// <summary>Les modules Linux contrôlent tout sans rien lire.</summary>
    private static AdditionReport InspectLinux(AdditionQuery query, Preset preset, LinuxImageInfo? image) => new(
        PresetValidator.Validate(preset, new PresetValidationContext { LinuxImage = image }).Select(i => Locate(i, query.ItemPath)).OfType<AdditionIssue>().ToList(), null);

    private AdditionReport Inspect(AdditionQuery query, AnalysisRequest request, CancellationToken cancellationToken)
    {
        var issues = PresetValidator.Validate(request.Preset, PresetValidationContexts.FromCatalogs(request.Edition)).ToList();
        object? facts = null;
        try
        {
            var context = CreateContext(request, new AnalysisInputs(_inputs, cancellationToken));
            var steps = AdditionsPlanner.Apply(context).Concat(MediaContentPlanner.Apply(context)).ToList();
            issues.AddRange(context.Issues);
            facts = query.ReadFacts?.Invoke(context, steps);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            issues.Add(new ValidationIssue(IssueSeverity.Warning, AdditionIssues.FileNotRead, "Lecture impossible.") { Path = query.ItemPath, Detail = ex.Message });
        }

        cancellationToken.ThrowIfCancellationRequested();
        var located = issues
            .Where(i => i.Severity != IssueSeverity.Info && i.Code != MediaIssues.ContentWithoutMedia && !IsAboutUnknownSecret(i, request.Preset))
            .Select(i => Locate(i, query.ItemPath))
            .OfType<AdditionIssue>()
            .ToList();
        return new AdditionReport(located, facts);
    }

    private PlanContext CreateContext(AnalysisRequest request, IPlanInputs inputs)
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
        var secrets = new SecretResolver(_protectors.Where(p => p.IsAvailable), _ => UnknownSecret, _ => UnknownSecret);
        var context = new PlanContext(request.Preset, build, layout, secrets, inputs: inputs);
        context.Target = AnalysisContext.CreateTarget(context, request.Edition, ImageTargetKind.Install);
        return context;
    }

    /// <summary>Un mot de passe connu seulement à la construction ne peut pas être essayé maintenant.</summary>
    private static bool IsAboutUnknownSecret(ValidationIssue issue, Preset preset) =>
        issue.Code == AdditionIssues.SecretInvalid
        && preset.Additions.Certificates.Select(c => c.Password).Concat(preset.Additions.WifiProfiles.Select(w => w.Key))
            .Any(s => s?.Storage is SecretStorage.Prompt or SecretStorage.Environment);

    private static AdditionIssue? Locate(ValidationIssue issue, string itemPath)
    {
        if (issue.Path is not { } path || !path.StartsWith(itemPath, StringComparison.Ordinal))
        {
            return null;
        }

        var rest = path[itemPath.Length..];
        return rest.Length == 0 || rest[0] == '.' ? new AdditionIssue(rest.TrimStart('.'), issue) : null;
    }
}
