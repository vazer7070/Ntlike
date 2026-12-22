using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Registry;
using Ntlike.Core.Domain;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Unattend;

/// <summary>
/// Contrôle de <c>unattend</c> et de <c>domain</c> : la validation du preset, puis la génération des fichiers de réponses et la
/// lecture des fichiers indiqués, comme le fera la construction. Aucun secret n'est lu ni demandé.
/// </summary>
public sealed class UnattendChecker
{
    private readonly IPlanInputs _inputs;

    public UnattendChecker(IPlanInputs inputs)
    {
        _inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
    }

    /// <summary>Contrôle une copie du preset, hors du fil de l'interface (les fichiers sont parfois sur le réseau).</summary>
    /// <returns>Problèmes des deux sections, ceux de la validation d'abord.</returns>
    public async Task<IReadOnlyList<ValidationIssue>> CheckAsync(ProjectSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var request = AnalysisRequest.FromSession(session, session.Preset) with { Edition = TargetEdition.Of(session) };
        return await Task.Run(() => Collect(request), cancellationToken).WaitAsync(cancellationToken);
    }

    private List<ValidationIssue> Collect(AnalysisRequest request)
    {
        var issues = PresetValidator.Validate(request.Preset, PresetValidationContexts.FromCatalogs(request.Edition)).ToList();
        try
        {
            var context = CreateContext(request);
            _ = DomainPlanner.ApplyOffline(context).ToList();
            _ = UnattendPlanner.EmbedInImage(context).ToList();
            _ = UnattendPlanner.WriteMediaAnswerFile(context).ToList();
            issues.AddRange(context.Issues);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or FormatException or NotSupportedException)
        {
            // Fichier illisible pour l'instant : la construction le signalera.
        }

        return issues.Where(i => IsOurs(i.Path)).ToList();
    }

    private PlanContext CreateContext(AnalysisRequest request)
    {
        var plain = AnalysisContext.Create(request, _inputs);
        var context = new PlanContext(request.Preset, plain.Request, plain.Layout, MaskedSecrets.Instance, inputs: _inputs);
        context.Target = AnalysisContext.CreateTarget(context, request.Edition, ImageTargetKind.Install);
        return context;
    }

    private static bool IsOurs(string? path) =>
        path is not null && (Starts(path, "unattend") || Starts(path, "domain"));

    private static bool Starts(string path, string section) =>
        path.StartsWith(section, StringComparison.OrdinalIgnoreCase) && (path.Length == section.Length || path[section.Length] is '.');
}

/// <summary>Remplace tous les secrets par des étoiles, sans rien lire ni demander.</summary>
internal sealed class MaskedSecrets : ISecretResolver
{
    public static MaskedSecrets Instance { get; } = new();

    public string? Resolve(SecretValue? secret, string purpose) => secret is null || secret.IsEmpty ? null : BuildService.PreviewSecret;

    public bool IsPlaceholder(string value) => value == BuildService.PreviewSecret;
}
