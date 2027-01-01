using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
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

    /// <summary>Paquets et logiciels ajoutés à une image Linux.</summary>
    Software,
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
public sealed record ScopeOpen(string ScopeId, IReadOnlyList<PlanAction> Rollback)
{
    /// <summary>
    /// Fichier sans lequel la portée n'a pas d'objet : s'il est absent à l'exécution, aucune de ses étapes n'est exécutée et un
    /// avertissement le dit (ex. Winre.wim d'une image dont il a été retiré).
    /// </summary>
    public string? RequiredFile { get; init; }

    /// <summary>Dossier où l'étape monte une image ; null pour une portée qui n'en monte pas (session Linux). Sert à la reprise.</summary>
    public string? MountDirectory { get; init; }

    /// <summary>Fichier image monté dans <see cref="MountDirectory"/>.</summary>
    public string? ImageFile { get; init; }
}

/// <summary>Fermeture normale d'une portée.</summary>
public sealed record ScopeClose(string ScopeId);

/// <summary>Enregistrement de l'image d'une portée ouverte.</summary>
/// <param name="ScopeId">Portée de l'image.</param>
/// <param name="CopyFile">Copie de l'image enregistrée, reprise si l'image est abîmée ; null sans copie.</param>
public sealed record ScopeCommit(string ScopeId, string? CopyFile = null);

/// <summary>Une étape est terminée si <paramref name="Gone"/> n'existe plus et si <paramref name="Present"/> existe.</summary>
public sealed record StepProof(string Gone, string Present);

/// <summary>Ce que construit un plan : source, éditions et fichiers attendus. Sert au journal, à la reprise et au rapport.</summary>
public sealed record BuildContents
{
    public required string SourcePath { get; init; }

    /// <summary>Éditions traitées, ou systèmes d'une image Linux.</summary>
    public IReadOnlyList<string> Editions { get; init; } = [];

    /// <summary>Noms de ces éditions dans l'image (<c>NAME</c>) ; vide si ce sont ceux de <see cref="Editions"/>.</summary>
    public IReadOnlyList<string> ImageNames { get; init; } = [];

    /// <summary>Index demandés ; vide = tous.</summary>
    public IReadOnlyList<int> Indexes { get; init; } = [];

    /// <summary>La source elle-même est modifiée : une construction reprise à son début n'en retrouve pas l'état d'origine.</summary>
    public bool ModifiesSource { get; init; }

    /// <summary>L'édition est déjà montée (<see cref="BuildRequest.ExistingMountDirectory"/>) : le plan travaille dans son dossier et ne lit plus le fichier de la source.</summary>
    public bool AlreadyMounted { get; init; }

    /// <summary>Le plan modifie un Windows installé, pas une image.</summary>
    public bool Installed { get; init; }

    /// <summary>WinRE est traité dans chaque édition (<see cref="BuildRequest.ServiceWinREPerEdition"/>).</summary>
    public bool WinREPerEdition { get; init; }

    /// <summary>Nom montré et chemin de chaque fichier produit.</summary>
    public IReadOnlyList<(string Label, string Path)> Outputs { get; init; } = [];

    /// <summary>Écrire le rapport à côté du premier fichier produit.</summary>
    public bool WritesReport { get; init; } = true;

    /// <summary>Nom du rapport à côté du fichier produit ; null = celui du preset.</summary>
    public string? ReportName { get; init; }

    /// <summary>Composition qui a fait ce plan (<c>ntlike compose</c>) ; null pour une construction ordinaire.</summary>
    public string? Composition { get; init; }
}

/// <summary>Place occupée sur le volume d'un chemin.</summary>
public sealed record DiskSpaceNeed(string Path, long Bytes)
{
    private const long Gigabyte = 1L << 30;

    /// <summary>Support Windows complet : dossier extrait ou ISO.</summary>
    internal const long Media = 5 * Gigabyte;

    /// <summary>Image montée : fichiers modifiés, mises à jour et dossiers temporaires de DISM.</summary>
    internal const long Mount = 5 * Gigabyte;

    /// <summary>install.wim reconstruit à côté de l'original.</summary>
    internal const long Export = 4 * Gigabyte;

    /// <summary>Windows installé sur un disque virtuel, quand la taille de l'édition est inconnue.</summary>
    internal const long Windows = 12 * Gigabyte;

    internal static long Gigabytes(int value) => value * Gigabyte;
}

/// <summary>Étape d'un plan : une suite d'actions avec un bloc « finally ».</summary>
public sealed class PlanStep
{
    /// <summary>Identifiant unique dans le plan (ex. <c>install#6:appx.remove</c>).</summary>
    public required string Id { get; init; }

    /// <summary>Titre lisible (français).</summary>
    public required string Title { get; init; }

    public PlanPhase Phase { get; init; }

    /// <summary>Libellé de la cible (ex. « install.wim #6 — Windows 11 Pro »), null pour une étape globale.</summary>
    public string? TargetLabel { get; set; }

    public List<PlanAction> Actions { get; init; } = new();

    /// <summary>Actions toujours exécutées après <see cref="Actions"/>, succès ou échec (ex. déchargement des ruches).</summary>
    public List<PlanAction> Finally { get; init; } = new();

    public ScopeOpen? OpensScope { get; init; }

    public ScopeClose? ClosesScope { get; init; }

    public FailurePolicy OnFailure { get; init; } = FailurePolicy.Abort;

    /// <summary>
    /// Un programme qui s'arrête brutalement ou manque de mémoire (<see cref="Dism.DismErrors.IsCrash"/>) fait refaire l'étape une fois, depuis sa première
    /// action, avec la moitié des processeurs. L'étape doit donc commencer par effacer ce qu'elle a laissé.
    /// </summary>
    public bool RestartOnCrash { get; init; }

    /// <summary>Opération longue (montage, export, intégration de mises à jour) : utile pour l'affichage.</summary>
    public bool IsLongRunning { get; init; }

    /// <summary>Place que l'étape occupera, estimée au plus bas : une exécution réelle avertit si elle manque.</summary>
    public IReadOnlyList<DiskSpaceNeed> DiskSpace { get; init; } = [];

    /// <summary>
    /// Lignes du rapport de construction qui valent si l'étape réussit ; après un échec, elles deviennent <see cref="ReportStatus.Failed"/>, et
    /// <see cref="ReportStatus.NotRun"/> si l'étape n'est pas exécutée.
    /// </summary>
    public IReadOnlyList<ReportEntry> Report { get; init; } = [];

    /// <summary>
    /// Preuve que l'étape est allée au bout, pour celles qui ne peuvent pas être refaites après avoir supprimé leur source ; sert à une
    /// construction coupée entre la fin de l'étape et son inscription au journal.
    /// </summary>
    public StepProof? Proof { get; init; }

    /// <summary>
    /// Point de reprise : l'étape enregistre l'image montée sans la démonter. Une construction coupée plus loin reprend après elle : l'étape qui ouvre
    /// la portée est refaite, elle ne doit donc que monter l'image, sans en remplacer le fichier.
    /// </summary>
    public ScopeCommit? Commits { get; init; }

    /// <summary>Étape à partir de laquelle un échec, même toléré, fait passer celle-ci : ce qu'elle garde serait incomplet. Null = toujours exécutée.</summary>
    public string? CleanSince { get; init; }

    public override string ToString() => $"{Id} — {Title}";
}

/// <summary>Plan de construction complet, prêt à être exécuté ou exporté en PowerShell.</summary>
public sealed class BuildPlan
{
    public string Title { get; init; } = "Plan NTLike";

    public string PresetName { get; init; } = string.Empty;

    /// <summary>Système des images du plan ; un plan Linux s'exporte en bash.</summary>
    public PresetSystem System { get; init; }

    /// <summary>Fichier du preset (<see cref="BuildRequest.PresetFile"/>), ou null s'il n'est pas enregistré.</summary>
    public string? PresetFile { get; init; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;

    /// <summary>Identité écrite dans l'image et dans le rapport ; null pour un plan qui ne construit pas d'image.</summary>
    public BuildIdentity? Identity { get; init; }

    /// <summary>Source et fichiers attendus ; null pour un plan qui ne construit pas d'image (clé USB, ISO d'un dossier).</summary>
    public BuildContents? Contents { get; set; }

    public required WorkspaceLayout Layout { get; init; }

    public List<PlanStep> Steps { get; init; } = new();

    /// <summary>Problèmes de validation et avertissements de planification.</summary>
    public List<ValidationIssue> Issues { get; init; } = new();

    /// <summary>
    /// Passages écrits par l'auteur du preset qui ont la forme d'un secret (<see cref="Execution.SecretMasker.GivenIn"/>) ; null si le plan ne vient
    /// pas d'un preset.
    /// </summary>
    internal IReadOnlyList<string>? GivenSecrets { get; init; }

    /// <summary>Rang de la première étape qui suit les images et l'ISO : kits, serveurs, publications.</summary>
    internal int PublicationIndex { get; set; }

    /// <summary>Rang de la première commande libre d'après la construction.</summary>
    internal int AfterBuildIndex { get; set; }

    /// <summary>Avis de la planification seule, avant le retrait de ceux que la validation a déjà donnés.</summary>
    internal IReadOnlyList<ValidationIssue> PlanningIssues { get; set; } = [];

    public bool HasErrors => Issues.Any(i => i.Severity == IssueSeverity.Error);

    public IEnumerable<PlanAction> AllActions => Steps.SelectMany(s => s.Actions.Concat(s.Finally));
}
