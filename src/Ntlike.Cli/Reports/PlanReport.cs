using Ntlike.Cli.Planning;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;

namespace Ntlike.Cli.Reports;

/// <summary>Action d'un plan en JSON (secrets masqués).</summary>
internal sealed record PlanActionJson
{
    /// <summary>Nature de l'action (<c>runProcess</c>, <c>powerShell</c>, <c>copy</c>, <c>writeTextFile</c>…).</summary>
    public required string Kind { get; init; }

    public required string Title { get; init; }

    /// <summary>Fichier ou dossier créé, écrit ou supprimé.</summary>
    public string? Path { get; init; }

    /// <summary>Fichier ou dossier copié.</summary>
    public string? Source { get; init; }

    /// <summary>Destination de la copie.</summary>
    public string? Destination { get; init; }

    /// <summary>Le fichier écrit ou copié contient des mots de passe.</summary>
    public bool? Sensitive { get; init; }

    /// <summary>Lignes de commande, scripts, opérations de registre (option <c>--commands</c>).</summary>
    public IReadOnlyList<string>? Details { get; init; }

    public static PlanActionJson Of(PlanAction action, bool includeDetails, SecretMasker masker)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(masker);
        var details = includeDetails ? PlanTextRenderer.DescribeActionDetails(action, masker) : [];
        return new PlanActionJson
        {
            Kind = PlanReport.KindOf(action),
            Title = PlanTextRenderer.DescribeAction(action, masker),
            Path = action switch
            {
                WriteTextFileAction file => file.Path,
                CreateDirectoryAction directory => directory.Path,
                DeletePathAction delete => delete.Path,
                _ => null,
            },
            Source = (action as CopyAction)?.Source,
            Destination = (action as CopyAction)?.Destination,
            Sensitive = action is WriteTextFileAction { Sensitive: true } or CopyAction { Sensitive: true } ? true : null,
            Details = details.Count == 0 ? null : details,
        };
    }
}

/// <summary>Étape d'un plan en JSON (secrets masqués).</summary>
internal sealed record PlanStepJson
{
    public required int Number { get; init; }

    public required string Id { get; init; }

    public required string Title { get; init; }

    public required PlanPhase Phase { get; init; }

    public string? Target { get; init; }

    public required bool LongRunning { get; init; }

    /// <summary>Un échec n'arrête pas le plan.</summary>
    public required bool Optional { get; init; }

    public string? OpensScope { get; init; }

    public string? ClosesScope { get; init; }

    public required IReadOnlyList<PlanActionJson> Actions { get; init; }

    public IReadOnlyList<PlanActionJson>? Finally { get; init; }

    public IReadOnlyList<PlanActionJson>? Rollback { get; init; }
}

/// <summary>Édition connue de la source en JSON.</summary>
internal sealed record EditionJson(
    int Index,
    string Name,
    string? Description,
    ImageArchitecture? Architecture,
    string? Version,
    int? Build,
    int? ServicePackBuild,
    string? EditionId,
    string? InstallationType,
    IReadOnlyList<string>? Languages,
    string? DefaultLanguage,
    long? SizeBytes)
{
    public static EditionJson Of(WimImageInfo image) => new(
        image.Index,
        image.Name,
        string.IsNullOrWhiteSpace(image.Description) ? null : image.Description,
        image.Architecture == ImageArchitecture.Unknown ? null : image.Architecture,
        image.Version,
        image.Build,
        image.ServicePackBuild,
        image.EditionId,
        image.InstallationType,
        image.Languages.Count == 0 ? null : image.Languages,
        image.DefaultLanguage,
        image.SizeBytes > 0 ? image.SizeBytes : null);
}

/// <summary>Plan complet en JSON (sortie de <c>ntlike plan --json</c>).</summary>
internal sealed record PlanJson
{
    public required string Title { get; init; }

    public required string Preset { get; init; }

    public required string PresetFile { get; init; }

    public string? Source { get; init; }

    public required string Workspace { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required bool HasErrors { get; init; }

    public required IssueCounts IssueCounts { get; init; }

    public required IReadOnlyList<IssueJson> Issues { get; init; }

    public required IReadOnlyList<string> Notes { get; init; }

    public required IReadOnlyList<EditionJson> Editions { get; init; }

    public required int StepCount { get; init; }

    public required IReadOnlyList<PlanStepJson> Steps { get; init; }
}

/// <summary>Rendus d'un plan préparé.</summary>
internal static class PlanReport
{
    public static PlanJson ToJson(PreparedPlan prepared, bool includeCommands)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        var masker = prepared.Masker;
        var plan = prepared.Plan;
        return new PlanJson
        {
            Title = masker.Apply(plan.Title),
            Preset = plan.PresetName,
            PresetFile = prepared.PresetPath,
            Source = string.IsNullOrWhiteSpace(prepared.Request.SourcePath) ? null : prepared.Request.SourcePath,
            Workspace = plan.Layout.Root,
            CreatedAt = plan.CreatedAt,
            HasErrors = plan.HasErrors,
            IssueCounts = IssueCounts.Of(plan.Issues),
            Issues = IssueReport.ToJson(plan.Issues, masker),
            Notes = prepared.Notes,
            Editions = prepared.Request.KnownImages.Select(EditionJson.Of).ToList(),
            StepCount = plan.Steps.Count,
            Steps = plan.Steps.Select((step, i) => StepToJson(step, i + 1, includeCommands, masker)).ToList(),
        };
    }

    public static PlanStepJson StepToJson(PlanStep step, int number, bool includeCommands, SecretMasker masker)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(masker);
        return new PlanStepJson
        {
            Number = number,
            Id = step.Id,
            Title = masker.Apply(step.Title),
            Phase = step.Phase,
            Target = step.TargetLabel,
            LongRunning = step.IsLongRunning,
            Optional = step.OnFailure == FailurePolicy.Continue,
            OpensScope = step.OpensScope?.ScopeId,
            ClosesScope = step.ClosesScope?.ScopeId,
            Actions = Convert(step.Actions),
            Finally = step.Finally.Count == 0 ? null : Convert(step.Finally),
            Rollback = step.OpensScope is { Rollback.Count: > 0 } scope ? Convert(scope.Rollback) : null,
        };

        List<PlanActionJson> Convert(IEnumerable<PlanAction> actions) => actions.Select(a => PlanActionJson.Of(a, includeCommands, masker)).ToList();
    }

    /// <summary>Nature stable d'une action : nom du type sans le suffixe « Action », en camelCase (<c>runProcess</c>, <c>powerShell</c>…).</summary>
    public static string KindOf(PlanAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var name = action.GetType().Name;
        if (name.EndsWith("Action", StringComparison.Ordinal))
        {
            name = name[..^"Action".Length];
        }

        return char.ToLowerInvariant(name[0]) + name[1..];
    }
}
