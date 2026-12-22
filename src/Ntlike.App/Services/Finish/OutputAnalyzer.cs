using Ntlike.Core.Dism;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Finish;

/// <summary>Ce que donneront les options de sortie du preset pour la source choisie.</summary>
public sealed record OutputAnalysis
{
    /// <summary>Problèmes des options <c>output.*</c> (validateur du preset, puis planificateurs), sans doublon.</summary>
    public required IReadOnlyList<ValidationIssue> Issues { get; init; }

    /// <summary>Image d'installation finale ; null si aucune source n'est choisie.</summary>
    public FinalInstallImage? FinalImage { get; init; }

    /// <summary>Chemin de l'ISO après remplacement des jetons, ou raison pour laquelle il n'est pas utilisable.</summary>
    public required IsoOutputResolution Iso { get; init; }

    /// <summary>Numéros des éditions qui seront traitées.</summary>
    public IReadOnlyList<int> ProcessedEditions { get; init; } = [];

    /// <summary>La source est un fichier image seul : aucune ISO ne peut être créée.</summary>
    public bool IsImageFileSource { get; init; }

    /// <summary>L'image d'installation est réexportée (reconstruction, éditions retirées ou format ESD) : la compression s'applique.</summary>
    public bool IsExported { get; init; }
}

/// <summary>
/// Analyse en direct des options de sortie : les planificateurs du moteur, qui sont purs, sont interrogés sans construire
/// le plan complet. Les fichiers ne sont pas lus : les contrôles qui en dépendent sont faits sur la page « Appliquer ».
/// </summary>
public sealed class OutputAnalyzer
{
    private readonly ProjectSession _session;
    private readonly BuildService _build;

    public OutputAnalyzer(ProjectSession session, BuildService build)
    {
        _session = session;
        _build = build;
    }

    public OutputAnalysis Analyze()
    {
        var preset = _session.Preset;
        var output = preset.Output;
        var context = _build.CreateContext();
        var validation = context is null ? PresetValidationContexts.FromCatalogs() : PresetValidationContexts.FromCatalogs(context.Request);
        var issues = PresetValidator.Validate(preset, validation).Where(IsOutputIssue).ToList();
        if (context is null)
        {
            return new OutputAnalysis { Issues = issues, Iso = _build.ResolveIsoOutput(), IsExported = IsExported(output) };
        }

        FinalInstallImage? final = null;
        try
        {
            final = ImagePlanner.DescribeFinalInstallImage(context);

            // Même ordre que PlanBuilder ; les étapes sont ignorées, seuls les problèmes signalés comptent.
            Discard(ImagePlanner.PrepareInstallImage(context));
            Discard(ImagePlanner.FinalizeInstallImage(context));
            Discard(MediaPlanner.CreateIso(context));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            // Une saisie inattendue ne doit pas fermer la page : la construction du plan (page « Appliquer ») donnera l'erreur.
        }

        foreach (var issue in context.Issues.Where(IsOutputIssue))
        {
            if (!issues.Any(known => Covers(known, issue)))
            {
                issues.Add(issue);
            }
        }

        return new OutputAnalysis
        {
            Issues = issues,
            FinalImage = final,
            Iso = _build.ResolveIsoOutput(),
            ProcessedEditions = PlanBuilder.ResolveEditions(context.Request).Select(e => e.Index).ToList(),
            IsImageFileSource = context.MediaRoot is null,
            IsExported = IsExported(output),
        };
    }

    private static bool IsExported(OutputOptions output) =>
        output.RebuildImage || output.RemoveOtherEditions || output.Compression == CompressionKind.Recovery;

    private static bool IsOutputIssue(ValidationIssue issue) => IssuePages.Find(issue) == IssuePages.Output;

    /// <summary>
    /// Le problème <paramref name="issue"/> d'un planificateur répète un problème déjà signalé par le validateur : même
    /// propriété (ou une de ses parties) et gravité au moins égale.
    /// </summary>
    private static bool Covers(ValidationIssue known, ValidationIssue issue) =>
        known.Path is { } knownPath && issue.Path is { } path
        && known.Severity >= issue.Severity
        && (IssuePages.IsUnder(knownPath, path) || IssuePages.IsUnder(path, knownPath));

    private static void Discard(IEnumerable<PlanStep> steps)
    {
        foreach (var _ in steps)
        {
            // Énumération complète : certains planificateurs signalent leurs problèmes au fil des étapes.
        }
    }
}
