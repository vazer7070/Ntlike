using Ntlike.Core.Validation;

namespace Ntlike.Core.Planning;

/// <summary>Phase d'un plan (regroupement et ordre d'affichage).</summary>
public enum PlanPhase
{
    Prepare,
    Mount,
    RemoveComponents,
    Updates,
    EnableFeatures,
    Drivers,
    Registry,
    Settings,
    Files,
    Domain,
    PostSetup,
    Unattend,
    Deployment,
    Cleanup,
    Unmount,
    Export,
    BootImage,
    Media,
    Iso,
    Artifacts,

    /// <summary>Commandes libres du preset.</summary>
    Commands,

    /// <summary>Publication et capture sur un serveur de déploiement.</summary>
    Publish,
}

/// <summary>Comportement en cas d'échec d'une étape.</summary>
public enum FailurePolicy
{
    /// <summary>Arrête le plan et exécute les retours arrière des portées ouvertes (ex. démontage sans enregistrer).</summary>
    Abort,

    /// <summary>Consigne l'erreur et poursuit.</summary>
    Continue,
}

/// <summary>
/// Ouverture d'une portée (ex. image montée). Les actions de retour arrière sont exécutées, une seule fois, si le plan est
/// interrompu avant la fermeture de la portée, y compris au milieu de l'étape d'ouverture : elles doivent supporter un état
/// partiel (image non montée, montage incomplet).
/// </summary>
public sealed record ScopeOpen(string ScopeId, IReadOnlyList<PlanAction> Rollback);

/// <summary>Fermeture normale d'une portée.</summary>
public sealed record ScopeClose(string ScopeId);

/// <summary>Étape d'un plan : une suite d'actions avec un bloc « finally ».</summary>
public sealed class PlanStep
{
    /// <summary>Identifiant unique dans le plan (ex. <c>install#6:appx.remove</c>).</summary>
    public required string Id { get; init; }

    /// <summary>Titre lisible (français).</summary>
    public required string Title { get; init; }

    public PlanPhase Phase { get; init; }

    /// <summary>Libellé de la cible (ex. « install.wim #6 — Windows 11 Pro »), null pour une étape globale.</summary>
    public string? TargetLabel { get; init; }

    public List<PlanAction> Actions { get; init; } = new();

    /// <summary>Actions toujours exécutées après <see cref="Actions"/>, succès ou échec (ex. déchargement des ruches).</summary>
    public List<PlanAction> Finally { get; init; } = new();

    public ScopeOpen? OpensScope { get; init; }

    public ScopeClose? ClosesScope { get; init; }

    public FailurePolicy OnFailure { get; init; } = FailurePolicy.Abort;

    /// <summary>Opération longue (montage, export, intégration de mises à jour) : utile pour l'affichage.</summary>
    public bool IsLongRunning { get; init; }

    public override string ToString() => $"{Id} — {Title}";
}

/// <summary>Plan de construction complet, prêt à être exécuté ou exporté en PowerShell.</summary>
public sealed class BuildPlan
{
    public string Title { get; init; } = "Plan NTLike";

    public string PresetName { get; init; } = string.Empty;

    /// <summary>Fichier du preset (<see cref="BuildRequest.PresetFile"/>), ou null s'il n'est pas enregistré.</summary>
    public string? PresetFile { get; init; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;

    public required WorkspaceLayout Layout { get; init; }

    public List<PlanStep> Steps { get; init; } = new();

    /// <summary>Problèmes de validation et avertissements de planification.</summary>
    public List<ValidationIssue> Issues { get; init; } = new();

    /// <summary>Avis de la planification seule, avant le retrait de ceux que la validation a déjà donnés.</summary>
    internal IReadOnlyList<ValidationIssue> PlanningIssues { get; set; } = [];

    public bool HasErrors => Issues.Any(i => i.Severity == IssueSeverity.Error);

    public IEnumerable<PlanAction> AllActions => Steps.SelectMany(s => s.Actions.Concat(s.Finally));
}
