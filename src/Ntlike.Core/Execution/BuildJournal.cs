using System.Text.Json.Serialization;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Execution;

/// <summary>État d'une construction dans son journal.</summary>
public enum BuildState
{
    /// <summary>En cours ; si son programme n'existe plus, elle a été interrompue.</summary>
    Running,
    Succeeded,

    /// <summary>Terminée, avec des étapes facultatives en échec.</summary>
    CompletedWithErrors,
    Failed,
    Cancelled,

    /// <summary>Interrompue, puis abandonnée : les images sont démontées, rien n'est à reprendre.</summary>
    Abandoned,
}

/// <summary>État d'une étape dans le journal.</summary>
public enum JournalStepState
{
    /// <summary>À faire.</summary>
    Pending,

    /// <summary>Commencée : elle est à refaire si la construction s'arrête là.</summary>
    Running,
    Succeeded,
    Warnings,
    Failed,

    /// <summary>Écartée par l'échec d'une autre, ou sans objet.</summary>
    NotRun,
}

/// <summary>Fichier ou dossier lu par une étape, tel qu'il était.</summary>
public sealed record JournalFile(string Path, long Bytes, DateTimeOffset Modified, int Files = 1)
{
    /// <summary>Empreinte SHA-256, quand elle est connue.</summary>
    public string? Sha256 { get; init; }

    internal FileStamp Stamp => new(Bytes, Modified, Files);
}

/// <summary>Portée ouverte : ce qu'un arrêt brutal laisse derrière lui.</summary>
public sealed record JournalScope(string Id, string StepId, string? MountDirectory = null, string? ImageFile = null)
{
    /// <summary>L'image de la construction, montée dans son dossier ; null si le dossier n'a rien, ou l'image d'un autre.</summary>
    internal MountedImageInfo? FindIn(IEnumerable<MountedImageInfo> mounted) => At(mounted) is { } image && (ImageFile is null || WinPath.EqualsPath(image.ImageFile, ImageFile)) ? image : null;

    /// <summary>Une autre image occupe le dossier : elle n'est ni démontée ni effacée.</summary>
    internal bool IsTaken(IEnumerable<MountedImageInfo> mounted) => At(mounted) is not null && FindIn(mounted) is null;

    private MountedImageInfo? At(IEnumerable<MountedImageInfo> mounted) => mounted.FirstOrDefault(m => MountDirectory is not null && WinPath.EqualsPath(m.MountDir, MountDirectory));
}

/// <summary>Fichier produit par la construction.</summary>
public sealed record JournalOutput(string Label, string Path, long Bytes, string? Sha256 = null);

/// <summary>Étape d'une construction.</summary>
public sealed class JournalStep
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public PlanPhase Phase { get; init; }

    public string? Target { get; init; }

    /// <summary>Empreinte de ce que fait l'étape, sans aucun secret (<see cref="StepFingerprint"/>).</summary>
    public required string Fingerprint { get; init; }

    public JournalStepState State { get; set; }

    public DateTimeOffset? Started { get; set; }

    /// <summary>Durée, en secondes.</summary>
    public double Seconds { get; set; }

    public string? Error { get; set; }

    public List<string> Warnings { get; set; } = [];

    /// <summary>Lignes données au rapport.</summary>
    public List<ReportEntry> Report { get; set; } = [];

    /// <summary>Fichiers de l'ordinateur que l'étape a lus.</summary>
    public List<JournalFile> Inputs { get; set; } = [];

    /// <summary>Terminée : une reprise ne la refait pas.</summary>
    [JsonIgnore]
    public bool IsFinished => State is not (JournalStepState.Pending or JournalStepState.Running);

    /// <summary>L'étape redevient à faire.</summary>
    internal void Reset()
    {
        (State, Started, Seconds, Error) = (JournalStepState.Pending, null, 0, null);
        Warnings.Clear();
        Report.Clear();
        Inputs.Clear();
    }
}

/// <summary>
/// Journal d'une construction : ce qu'elle fait, ce qu'elle a fini et ce qu'elle a laissé ouvert. Il est écrit avant et après chaque étape,
/// et sert à la reprise comme au rapport. Aucun secret n'y entre, pas même une empreinte qui permettrait d'en essayer.
/// </summary>
public sealed class BuildJournal
{
    /// <summary>Version du format ; un journal d'une version plus récente n'est pas repris.</summary>
    public const int CurrentFormat = 1;

    public int Format { get; init; } = CurrentFormat;

    public required string Id { get; init; }

    public string Preset { get; init; } = string.Empty;

    /// <summary>Fichier du preset, ou null s'il n'était pas enregistré.</summary>
    public string? PresetFile { get; init; }

    public PresetSystem System { get; init; }

    /// <summary>
    /// Composition qui construit ; null pour une construction ordinaire. Sa reprise passe par elle : refait depuis le preset seul, le plan
    /// n'aurait ni ses mises à jour, ni son contrôle, ni son essai.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Composition { get; init; }

    /// <summary>Travail sur un Windows installé (<see cref="BuildContents.Installed"/>) : il se relance, il ne se reprend pas.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Installed { get; init; }

    /// <summary>Version de NTLike.</summary>
    public string Version { get; init; } = NtlikeVersion.Current;

    /// <summary>Nom de l'ordinateur qui construit.</summary>
    public string? Machine { get; init; }

    public required string Workspace { get; init; }

    /// <summary>Date du plan : la reprise la réemploie, pour que le plan et l'identité de l'image soient les mêmes.</summary>
    public DateTimeOffset PlanDate { get; init; }

    public DateTimeOffset Started { get; init; }

    public DateTimeOffset Updated { get; set; }

    public BuildState State { get; set; }

    /// <summary>Processus qui construit.</summary>
    public int ProcessId { get; set; }

    public DateTimeOffset? ProcessStarted { get; set; }

    /// <summary>Temps passé à construire, reprises comprises, en secondes.</summary>
    public double Seconds { get; set; }

    /// <summary>Dates auxquelles la construction a été reprise.</summary>
    public List<DateTimeOffset> Resumed { get; init; } = [];

    /// <summary>Durée des étapes que les reprises n'ont pas refaites, en secondes.</summary>
    public double KeptSeconds { get; set; }

    /// <summary>Source modifiée par la construction elle-même.</summary>
    public bool ModifiesSource { get; init; }

    /// <summary>WinRE est traité dans chaque édition.</summary>
    public bool WinREPerEdition { get; init; }

    public List<int> Indexes { get; init; } = [];

    /// <summary>Éditions traitées, ou systèmes d'une image Linux.</summary>
    public List<string> Editions { get; init; } = [];

    /// <summary>Noms de ces éditions dans l'image (<c>NAME</c>) ; vide si ce sont ceux de <see cref="Editions"/>, et dans un journal plus ancien.</summary>
    public List<string> ImageNames { get; init; } = [];

    /// <summary>Image source, puis fichiers dont dépend toute la construction.</summary>
    public List<JournalFile> Sources { get; set; } = [];

    /// <summary>Portées ouvertes ; pour une construction en échec ou annulée, celles que son retour arrière n'a pas pu fermer.</summary>
    public List<JournalScope> OpenScopes { get; set; } = [];

    /// <summary>Dossiers de travail présents à la dernière étape finie : s'il en manque un, tout est à refaire.</summary>
    public List<string> Folders { get; set; } = [];

    /// <summary>Journaux texte, un par exécution.</summary>
    public List<string> Logs { get; init; } = [];

    public string? Error { get; set; }

    public string? ErrorCode { get; set; }

    public List<JournalOutput> Outputs { get; set; } = [];

    /// <summary>Rapport HTML, une fois écrit.</summary>
    public string? Report { get; set; }

    public List<JournalStep> Steps { get; init; } = [];

    /// <summary>Dossier de la construction.</summary>
    [JsonIgnore]
    public string Folder => BuildJournals.FolderOf(Workspace, Id);

    /// <summary>Première étape qui reste à faire ; -1 si toutes sont finies.</summary>
    [JsonIgnore]
    public int NextStep => Steps.FindIndex(s => !s.IsFinished);

    /// <summary>
    /// Étape à refaire (index) : elle était commencée, ou son échec est la dernière chose inscrite, donc rien ne dit que le plan ait continué
    /// après elle ; -1 si la construction s'est arrêtée entre deux étapes.
    /// </summary>
    internal int CutStep
    {
        get
        {
            var last = Steps.FindLastIndex(s => s.State is not (JournalStepState.Pending or JournalStepState.NotRun));
            return last >= 0 && Steps[last].State is JournalStepState.Running or JournalStepState.Failed && !Steps.Exists(IsStop) ? last : -1;
        }
    }

    /// <summary>L'arrêt de la construction : l'étape est à refaire et garde son erreur.</summary>
    private static bool IsStop(JournalStep step) => step is { State: JournalStepState.Pending, Error: not null };

    /// <summary>Étape où la construction s'est arrêtée (index) : celle qui a échoué ou était commencée, sinon la première à faire.</summary>
    [JsonIgnore]
    public int StoppedStep => Steps.FindIndex(IsStop) is >= 0 and var stop ? stop
        : CutStep is >= 0 and var cut ? cut
        : NextStep is >= 0 and var next ? next : Math.Max(0, Steps.Count - 1);

    /// <summary>« Construction interrompue le 28/12/2026 14:05 à l'étape 23 sur 61 : Ajout des mises à jour ».</summary>
    [JsonIgnore]
    public string StopText
    {
        get
        {
            var how = State switch { BuildState.Failed => "en échec", BuildState.Cancelled => "annulée", _ => "interrompue" };
            var where = Steps.Count == 0 ? string.Empty : $" à l'étape {StoppedStep + 1} sur {Steps.Count} : {Steps[StoppedStep].Title}";
            return $"Construction {how} le {FrenchFormat.DateAndTime(Updated)}{where}";
        }
    }

    /// <summary>La construction n'est pas allée au bout et n'a pas été abandonnée.</summary>
    [JsonIgnore]
    public bool CanResume => !Installed && State is BuildState.Running or BuildState.Failed or BuildState.Cancelled && Format <= CurrentFormat;

    /// <summary>
    /// Donne à une demande la date, l'identifiant, l'espace de travail et les images gardées de cette construction, pour en refaire le même
    /// plan même si le dossier est écrit autrement.
    /// </summary>
    public void Continue(BuildRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        (request.Timestamp, request.BuildId, request.ServicedIndexes) = (PlanDate, Id, [.. ServicedImages.KeptBy(this)]);
        if (WinPath.HasDriveOrShare(Workspace) && WinPath.EqualsPath(new WorkspaceLayout(request.WorkspaceRoot).Root, Workspace))
        {
            request.WorkspaceRoot = Workspace;
        }
    }

    /// <summary>Images que l'exécution précédente n'a pas pu démonter.</summary>
    [JsonIgnore]
    internal IReadOnlyList<JournalScope> Left { get; private set; } = [];

    /// <summary>
    /// Journal d'un plan commencé à une étape choisie (<see cref="ExecutionOptions.StartAtStepId"/>) : celles d'avant gardent ce que la
    /// construction précédente en a fait, échecs compris, et leur empreinte d'alors.
    /// </summary>
    /// <param name="plan">Plan d'une construction.</param>
    /// <param name="stepId">Première étape à faire.</param>
    /// <param name="earlier">Construction dont les fichiers servent ; null si elle n'est pas connue.</param>
    /// <param name="masker">Masque les secrets connus avant toute empreinte.</param>
    public static BuildJournal StartingAt(BuildPlan plan, string stepId, BuildJournal? earlier, SecretMasker? masker = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(stepId);
        var journal = For(plan, masker);
        var start = PlanScopes.IndexOf(plan.Steps, stepId.Trim());
        if (earlier is null or { State: BuildState.Abandoned } || earlier.Format > CurrentFormat || start < 0)
        {
            return journal;
        }

        start = PlanScopes.MountCheckOf(plan.Steps, start) is >= 0 and var check ? check : start;
        var known = Named(earlier.Steps).ToDictionary(p => p.Key, p => p.Step, StringComparer.Ordinal);
        foreach (var ((key, step), i) in Named(journal.Steps).ToList().Select(p => (p, journal.Steps.IndexOf(p.Step))).Where(p => p.Item2 < start))
        {
            if (known.TryGetValue(key, out var before) && (before.IsFinished || IsStop(before)))
            {
                journal.Steps[i] = new JournalStep
                {
                    Id = step.Id,
                    Title = before.Title,
                    Phase = step.Phase,
                    Target = step.Target,
                    Fingerprint = before.Fingerprint,
                    State = before.IsFinished ? before.State : JournalStepState.Failed,
                    Started = before.Started,
                    Seconds = before.Seconds,
                    Error = before.Error,
                    Warnings = [.. before.Warnings],
                    Report = [.. before.Report],
                    Inputs = [.. before.Inputs],
                };
            }
        }

        if (earlier.OpenScopes is [var open, ..])
        {
            if (earlier.State != BuildState.Running)
            {
                journal.Left = earlier.OpenScopes;
            }
            else if (PlanScopes.IndexOf(plan.Steps, open.StepId) is >= 0 and var opening && opening < start && !PlanScopes.OpenScopesBefore(plan.Steps, start).Contains(plan.Steps[opening]))
            {
                // Image jamais enregistrée : ce qui y a été fait n'est nulle part.
                BuildResume.Undo(journal, plan, opening);
            }
        }

        journal.Logs.AddRange(earlier.Logs);
        journal.Resumed.AddRange(earlier.Resumed);
        (journal.Seconds, journal.KeptSeconds) = (earlier.Seconds, earlier.KeptSeconds);
        journal.Sources = [.. journal.Sources.Select(s => earlier.Sources.FirstOrDefault(o => WinPath.EqualsPath(o.Path, s.Path)) ?? s)];
        return journal;
    }

    /// <summary>
    /// Fichiers remplacés depuis que les étapes d'avant <paramref name="stepId"/> les ont lus : commencer là donnerait une image qui n'est pas
    /// celle du plan. Un fichier effacé depuis n'est pas un autre fichier.
    /// </summary>
    /// <param name="plan">Plan d'une construction.</param>
    /// <param name="stepId">Première étape à faire.</param>
    /// <param name="earlier">Construction dont les fichiers servent ; null si elle n'est pas connue.</param>
    /// <param name="files">Fichiers de l'ordinateur.</param>
    public static IReadOnlyList<ReplacedFile> ReplacedBefore(BuildPlan plan, string stepId, BuildJournal? earlier, IFileSystem files)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(files);
        if (earlier is null || plan.Contents is not { Installed: false } contents)
        {
            return [];
        }

        var journal = StartingAt(plan, stepId, earlier);
        var found = new List<ReplacedFile>();
        if (SourceUse.FirstKept(journal, plan) is >= 0 and var first && files.GetStamp(contents.SourcePath) is not null && SourceUse.IsReplaced(earlier, plan, files))
        {
            found.Add(new ReplacedFile(contents.SourcePath, IsSource: true, first));
        }

        for (var i = 0; i < journal.Steps.Count; i++)
        {
            if (SourceUse.IsDone(journal.Steps[i]))
            {
                found.AddRange(journal.Steps[i].Inputs.Where(f => !WinPath.IsUnder(f.Path, contents.SourcePath) && files.GetStamp(f.Path) is { } now && now != f.Stamp).Select(f => new ReplacedFile(f.Path, IsSource: false, i)));
            }
        }

        return [.. found.DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Étapes avec un nom qui reste le même quand une autre s'ajoute au plan.</summary>
    internal static IEnumerable<(string Key, JournalStep Step)> Named(IEnumerable<JournalStep> steps) => steps
        .GroupBy(s => StepFingerprint.Name(s.Id), StringComparer.Ordinal)
        .SelectMany(g => g.Select((s, i) => ($"{g.Key}#{i}", s)));

    /// <summary>Journal d'un plan qui n'a pas commencé.</summary>
    /// <param name="plan">Plan d'une construction (<see cref="BuildPlan.Contents"/> et <see cref="BuildPlan.Identity"/>).</param>
    /// <param name="masker">Masque les secrets connus avant toute empreinte.</param>
    public static BuildJournal For(BuildPlan plan, SecretMasker? masker = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Identity is not { } identity || plan.Contents is not { } contents)
        {
            throw new ArgumentException("Ce plan ne construit pas d'image.", nameof(plan));
        }

        masker ??= SecretMasker.Default;
        return new BuildJournal
        {
            Id = identity.Id,
            Preset = plan.PresetName,
            PresetFile = plan.PresetFile,
            System = plan.System,
            Composition = contents.Composition,
            Installed = contents.Installed,
            Machine = Environment.MachineName,
            Workspace = plan.Layout.Root,
            PlanDate = plan.CreatedAt,
            Started = plan.CreatedAt,
            ModifiesSource = contents.ModifiesSource,
            WinREPerEdition = contents.WinREPerEdition,
            Indexes = [.. contents.Indexes],
            Editions = [.. contents.Editions],
            ImageNames = [.. contents.ImageNames],
            Sources = [new JournalFile(contents.SourcePath, 0, default, 0)],
            Steps = [.. plan.Steps.Select(s => new JournalStep
            {
                Id = s.Id,
                Title = masker.Apply(s.Title),
                Phase = s.Phase,
                Target = s.TargetLabel,
                Fingerprint = StepFingerprint.Of(s, masker),
            })],
        };
    }
}
