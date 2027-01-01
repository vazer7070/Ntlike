using Ntlike.Core.Planning;
using Ntlike.Core.Reports;

namespace Ntlike.Core.Execution;

/// <summary>Demande d'exécution d'un processus.</summary>
/// <param name="FileName">Programme à lancer (nom résolu par le PATH ou chemin complet).</param>
/// <param name="Arguments">Ligne d'arguments transmise telle quelle (déjà quotée selon les règles MSVCRT, voir <see cref="Utilities.CommandLine"/>).</param>
public sealed record ProcessRequest(string FileName, string Arguments)
{
    /// <summary>Dossier de travail du processus (null = dossier courant).</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>Délai maximal ; au-delà, l'arborescence de processus est terminée et <see cref="ProcessResult.TimedOut"/> vaut vrai.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>Variables d'environnement ajoutées ou remplacées pour le processus.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    /// <summary>
    /// Nature de la sortie. <see cref="ProcessOutputKind.Dism"/> : chaque barre de progression de dism.exe est transmise dès
    /// qu'elle est complète, comme une ligne à part, même si le programme n'a pas encore écrit de fin de ligne ou poursuit par
    /// un message sur la même ligne (<c>[====100.0%====] The operation completed successfully.</c>).
    /// </summary>
    public ProcessOutputKind OutputKind { get; init; }

    /// <summary>Processeurs laissés au programme et à ceux qu'il lance ; null : tous.</summary>
    public int? Processors { get; init; }
}

/// <summary>Résultat d'un processus terminé.</summary>
/// <param name="ExitCode">Code de sortie (-1 si le processus a été terminé pour dépassement du délai).</param>
/// <param name="StandardOutput">Sortie standard complète, décodée.</param>
/// <param name="StandardError">Sortie d'erreur complète, décodée.</param>
/// <param name="Duration">Durée d'exécution.</param>
public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError, TimeSpan Duration)
{
    /// <summary>Le délai de <see cref="ProcessRequest.Timeout"/> a été dépassé.</summary>
    public bool TimedOut { get; init; }
}

/// <summary>Exécution de processus externes (dism.exe, reg.exe, powershell.exe...). Remplaçable dans les tests.</summary>
public interface IProcessRunner
{
    /// <param name="request">Programme et arguments.</param>
    /// <param name="outputLine">Reçoit chaque ligne de sortie standard et d'erreur, au fil de l'eau (un retour chariot seul termine aussi une ligne).</param>
    /// <param name="cancellationToken">Annule et termine l'arborescence de processus.</param>
    Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default);
}

/// <summary>Volume d'un chemin.</summary>
/// <param name="Name">Racine du volume (<c>C:\</c>).</param>
/// <param name="FreeBytes">Place disponible.</param>
public sealed record VolumeSpace(string Name, long FreeBytes);

/// <summary>État d'un fichier, ou d'un dossier avec tout ce qu'il contient ; il change avec le contenu.</summary>
/// <param name="Bytes">Taille.</param>
/// <param name="Modified">Dernière modification, à la seconde.</param>
/// <param name="Files">Nombre de fichiers.</param>
public sealed record FileStamp(long Bytes, DateTimeOffset Modified, int Files = 1);

/// <summary>Accès au système de fichiers utilisé par l'exécuteur (remplaçable dans les tests).</summary>
public interface IFileSystem
{
    bool FileExists(string path);

    bool DirectoryExists(string path);

    void CreateDirectory(string path);

    void WriteAllText(string path, string content, TextFileEncoding encoding);

    string ReadAllText(string path);

    /// <summary>Copie un fichier ou un dossier vers le chemin cible complet.</summary>
    void Copy(string source, string destination, bool recurse, bool overwrite);

    void Delete(string path, bool recurse);

    IEnumerable<string> EnumerateFiles(string directory, string searchPattern, bool recurse);

    /// <summary>
    /// Vrai si le chemin est lui-même un lien (jonction, lien symbolique). Dans une image Windows, la cible d'une jonction est
    /// un chemin absolu (<c>C:\ProgramData</c>, <c>C:\Users\Public\Music</c>…) : une fois l'image montée, c'est un dossier de
    /// l'ordinateur de construction.
    /// </summary>
    bool IsLink(string path) => false;

    /// <summary>
    /// Supprime les liens (jonctions, liens symboliques) contenus dans un dossier, à tous les niveaux, sans les suivre ni
    /// toucher à leur cible.
    /// </summary>
    /// <returns>
    /// Null s'il ne reste aucun lien ; sinon le premier dossier dont le contenu n'a pas pu être lu, ou dont un lien n'a pas pu
    /// être supprimé (accès refusé…).
    /// </returns>
    string? DeleteLinks(string directory) => null;

    /// <summary>Ouvre un fichier en exclusivité, créé au besoin et supprimé à la libération ; null si un autre programme le tient.</summary>
    /// <exception cref="IOException">Fichier impossible à créer.</exception>
    /// <exception cref="UnauthorizedAccessException">Accès refusé.</exception>
    IDisposable? TryLock(string path) => Stream.Null;

    /// <summary>
    /// Crée un dossier au besoin et le réserve aux administrateurs (Windows ; sans effet ailleurs), avec tout ce qu'il contient ou,
    /// sans <paramref name="contents"/>, ses seuls sous-dossiers vides.
    /// </summary>
    /// <returns>Réserve à journaliser, sinon null.</returns>
    /// <exception cref="IOException">Dossier impossible à créer.</exception>
    /// <exception cref="UnauthorizedAccessException">Accès refusé.</exception>
    string? RestrictDirectory(string path, bool contents) => null;

    /// <summary>
    /// Écrit un fichier neuf et le tient, lisible mais non modifiable ni remplaçable, jusqu'à la libération : c'est celui que
    /// lira le programme lancé ensuite.
    /// </summary>
    /// <exception cref="IOException">Écriture impossible, ou contenu changé par un autre programme.</exception>
    /// <exception cref="UnauthorizedAccessException">Accès refusé.</exception>
    IDisposable WriteHeldText(string path, string content, TextFileEncoding encoding)
    {
        WriteAllText(path, content, encoding);
        return Stream.Null;
    }

    /// <summary>Volume d'un chemin, qui peut ne pas exister encore ; null s'il est inconnu (partage réseau, disque absent).</summary>
    VolumeSpace? GetVolumeSpace(string path) => null;

    /// <summary>
    /// Écrit un texte UTF-8 d'un seul coup et jusqu'au disque : une coupure laisse l'ancien contenu ou le nouveau, jamais une moitié. Le dossier est créé.
    /// </summary>
    void WriteDurable(string path, string content) => WriteAllText(path, content, TextFileEncoding.Utf8);

    /// <summary>Écrit un fichier binaire ; le dossier est créé.</summary>
    void WriteAllBytes(string path, byte[] content) => throw new NotSupportedException();

    /// <summary>Taille et date d'un fichier ou d'un dossier ; null s'il est absent ou illisible.</summary>
    FileStamp? GetStamp(string path) => null;

    /// <summary>Envoie au disque tout ce qui est écrit sur le volume d'un chemin ; sans effet quand le système le refuse.</summary>
    void FlushVolume(string path)
    {
    }

    /// <summary>Lit un fichier ; null s'il est absent.</summary>
    /// <exception cref="IOException">Lecture impossible.</exception>
    Stream? OpenRead(string path) => null;
}

/// <summary>Options d'exécution d'un plan.</summary>
public sealed class ExecutionOptions
{
    /// <summary>Simulation : aucune action n'est exécutée, chaque action est seulement journalisée.</summary>
    public bool WhatIf { get; init; }

    /// <summary>
    /// Poursuit après une étape en échec même si sa politique est Abort. Si l'étape en échec devait ouvrir ou fermer une portée
    /// (montage, démontage d'une image), la portée est annulée aussitôt et ses étapes restantes ne sont pas exécutées
    /// (<see cref="StepOutcome.NotRun"/>). Un problème trouvé par les vérifications préalables devient un avertissement.
    /// </summary>
    public bool ContinueOnError { get; init; }

    /// <summary>Fichier journal texte (null = pas de fichier).</summary>
    public string? LogFile { get; init; }

    /// <summary>Exécute les étapes à partir de cet identifiant (reprise).</summary>
    public string? StartAtStepId { get; init; }

    /// <summary>
    /// Exécute un plan qui contient des erreurs de validation (<see cref="BuildPlan.HasErrors"/>). Déconseillé : par défaut
    /// l'exécuteur refuse un tel plan (code <see cref="ExecutionErrorCodes.PlanHasErrors"/>). Un problème trouvé par les
    /// vérifications qui précèdent la première étape devient de même un avertissement.
    /// </summary>
    public bool AllowPlanWithErrors { get; init; }

    /// <summary>
    /// Reprise (<see cref="StartAtStepId"/>) à l'intérieur d'une portée dont l'étape d'ouverture est ignorée : l'appelant
    /// certifie que les images concernées sont toujours montées (ex. arrêt brutal sans retour arrière). Les portées
    /// englobantes sont alors considérées comme ouvertes (leur retour arrière s'exécute en cas d'échec). Sans cette option,
    /// une telle reprise est refusée (code <see cref="ExecutionErrorCodes.ResumeInsideScope"/>).
    /// </summary>
    public bool ResumeInOpenScopes { get; init; }

    /// <summary>
    /// Valeurs secrètes (mots de passe, jetons résolus lors de la planification) à masquer dans le journal et dans les
    /// messages transmis à l'observateur, en plus de la détection automatique des options de type <c>/password:…</c>.
    /// </summary>
    public IReadOnlyList<string> SensitiveValues { get; init; } = [];

    /// <summary>Conserve les scripts temporaires (.ps1 des actions PowerShell) même en cas de succès (diagnostic).</summary>
    public bool KeepTemporaryFiles { get; init; }

    /// <summary>Processeurs laissés aux programmes du plan ; null : tous.</summary>
    public int? Processors { get; init; }

    /// <summary>
    /// Fichier tenu pendant une exécution réelle : s'il l'est déjà, l'exécution est refusée
    /// (<see cref="ExecutionErrorCodes.AlreadyRunning"/>). Null : aucun verrou.
    /// </summary>
    public string? LockFile { get; init; }

    /// <summary>
    /// Journal de la construction, tenu dans l'espace de travail pendant l'exécution (<see cref="BuildJournal.For"/>) : il permet la reprise
    /// et donne le rapport. Null : ni l'un ni l'autre.
    /// </summary>
    public BuildJournal? Journal { get; init; }

    /// <summary>Construction à reprendre ; remplace <see cref="Journal"/> et <see cref="StartAtStepId"/>.</summary>
    public BuildResume? Resume { get; init; }

    /// <summary>
    /// Verrou commun à tous les programmes de cet ordinateur, scripts exportés compris : deux constructions simultanées
    /// chargeraient les mêmes ruches <c>HKLM\NTLIKE_*</c>. Null hors Windows.
    /// </summary>
    public static string? MachineLockFile { get; } = OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NTLike", "construction.lock")
        : null;
}

/// <summary>Issue d'une étape.</summary>
public enum StepOutcome
{
    /// <summary>Réussie.</summary>
    Succeeded,

    /// <summary>Réussie avec des avertissements (échec toléré, élément introuvable…).</summary>
    SucceededWithWarnings,

    /// <summary>En échec (voir <see cref="StepResult.Error"/>).</summary>
    Failed,

    /// <summary>Ignorée : étape antérieure au point de reprise (<see cref="ExecutionOptions.StartAtStepId"/>).</summary>
    Skipped,

    /// <summary>Interrompue par une annulation.</summary>
    Cancelled,

    /// <summary>
    /// Non exécutée : le plan s'est arrêté avant (échec, annulation ou exécution refusée), ou l'image de l'étape n'a pas pu
    /// être montée alors que le plan continue malgré l'échec (<see cref="ExecutionOptions.ContinueOnError"/>).
    /// </summary>
    NotRun,
}

/// <summary>Résultat d'une étape du plan.</summary>
public sealed class StepResult
{
    public required string StepId { get; init; }

    public required string Title { get; init; }

    public StepOutcome Outcome { get; set; }

    /// <summary>Message d'erreur (français), null si l'étape n'a pas échoué.</summary>
    public string? Error { get; set; }

    /// <summary>Avertissements de l'étape (échecs tolérés, éléments introuvables, vérifications…).</summary>
    public List<string> Warnings { get; } = new();

    /// <summary>Lignes données au rapport de construction, dans l'ordre.</summary>
    public List<ReportEntry> Report { get; } = new();

    public TimeSpan Duration { get; set; }
}

/// <summary>Résultat de l'exécution d'un plan (une <see cref="StepResult"/> par étape, dans l'ordre du plan).</summary>
public sealed class ExecutionResult
{
    /// <summary>Toutes les étapes exécutées ont réussi (éventuellement avec avertissements) et le plan est allé à son terme.</summary>
    public bool Success { get; set; }

    /// <summary>L'exécution a été annulée (après retour arrière des portées ouvertes).</summary>
    public bool Cancelled { get; set; }

    public List<StepResult> Steps { get; } = new();

    /// <summary>
    /// Vérifications faites avant la première étape (<see cref="HostedAction.CheckAsync"/>, espace libre) ; null si le plan n'en
    /// demande pas, si tout y était en ordre sans rien à vérifier, ou pour une simulation.
    /// </summary>
    public StepResult? Checks { get; set; }

    public TimeSpan Duration { get; set; }

    /// <summary>
    /// Au moins une commande a renvoyé le code 3010 (redémarrage requis) ou 1641 (redémarrage lancé). Pour une image hors ligne, les opérations en
    /// attente sont finalisées au premier démarrage de l'image ; l'ordinateur de construction n'a pas à redémarrer.
    /// </summary>
    public bool RebootRequired { get; set; }

    public IEnumerable<string> Warnings => (Checks?.Warnings ?? []).Concat(Steps.SelectMany(s => s.Warnings));

    /// <summary>Le plan est allé à son terme (aucun arrêt sur échec, aucune annulation, exécution non refusée).</summary>
    public bool Completed { get; set; }

    /// <summary>Simulation (<see cref="ExecutionOptions.WhatIf"/>) : aucune action n'a été exécutée.</summary>
    public bool WhatIf { get; set; }

    /// <summary>Raison de l'échec global (français) : exécution refusée, arrêt sur échec, annulation… ; null en cas de succès.</summary>
    public string? Error { get; set; }

    /// <summary>Code de <see cref="Error"/> (voir <see cref="ExecutionErrorCodes"/>).</summary>
    public string? ErrorCode { get; set; }

    /// <summary>Première étape en échec (ou étape annulée), null sinon.</summary>
    public string? FailedStepId { get; set; }

    /// <summary>
    /// Étape à partir de laquelle reprendre sans risque après un échec ou une annulation : l'étape d'ouverture de la portée
    /// englobante la plus externe (dont le retour arrière a annulé les modifications), sinon l'étape en échec.
    /// </summary>
    public string? ResumeStepId { get; set; }

    /// <summary>Rapport HTML de la construction, ou null.</summary>
    public string? ReportFile { get; set; }

    /// <summary>Erreurs survenues pendant les retours arrière (consignées, jamais levées).</summary>
    public List<string> RollbackErrors { get; } = new();
}

/// <summary>Codes des erreurs globales d'exécution (<see cref="ExecutionResult.ErrorCode"/>).</summary>
public static class ExecutionErrorCodes
{
    /// <summary>Le plan contient des erreurs de validation : exécution refusée.</summary>
    public const string PlanHasErrors = "NTL-EXEC-001";

    /// <summary>L'étape de reprise est introuvable.</summary>
    public const string ResumeStepNotFound = "NTL-EXEC-002";

    /// <summary>Reprise à l'intérieur d'une portée dont l'étape d'ouverture serait ignorée.</summary>
    public const string ResumeInsideScope = "NTL-EXEC-003";

    /// <summary>Une étape a échoué : plan arrêté après retour arrière des portées ouvertes.</summary>
    public const string StepFailed = "NTL-EXEC-004";

    /// <summary>Exécution annulée.</summary>
    public const string Cancelled = "NTL-EXEC-005";

    /// <summary>Plan terminé, mais des étapes facultatives (ou poursuivies) ont échoué.</summary>
    public const string CompletedWithErrors = "NTL-EXEC-006";

    /// <summary>Une autre exécution est en cours sur cet ordinateur (<see cref="ExecutionOptions.LockFile"/>).</summary>
    public const string AlreadyRunning = "NTL-EXEC-007";

    /// <summary>Une vérification a échoué, avant la première étape ou dans une étape qui n'avait encore rien fait : rien n'a été modifié.</summary>
    public const string ChecksFailed = "NTL-EXEC-008";

    /// <summary>L'espace de travail contient une construction interrompue : à reprendre ou à abandonner d'abord.</summary>
    public const string InterruptedBuild = "NTL-EXEC-009";
}

/// <summary>Observateur des événements d'exécution (interface graphique, console).</summary>
/// <remarks>
/// Les méthodes sont appelées séquentiellement (jamais en parallèle), mais depuis des threads du pool : une interface
/// graphique doit repasser par son répartiteur. Une exception levée par l'observateur est consignée et ignorée.
/// <see cref="StepCompleted"/> est aussi appelée, sans <see cref="StepStarted"/> préalable, pour les étapes ignorées
/// (<see cref="StepOutcome.Skipped"/>) et non exécutées (<see cref="StepOutcome.NotRun"/>) : chaque étape reçoit alors
/// exactement un appel, dans l'ordre du plan. Exception : quand l'exécution est refusée avant la première étape (codes
/// <see cref="ExecutionErrorCodes.PlanHasErrors"/>, <see cref="ExecutionErrorCodes.ResumeStepNotFound"/>,
/// <see cref="ExecutionErrorCodes.ResumeInsideScope"/> et <see cref="ExecutionErrorCodes.AlreadyRunning"/>), aucune méthode d'étape n'est appelée ; le refus est décrit par
/// <see cref="ExecutionResult.Error"/> et <see cref="ExecutionResult.Steps"/> contient une entrée
/// <see cref="StepOutcome.NotRun"/> par étape.
/// Les vérifications faites avant la première étape sont montrées comme une étape qui n'est pas dans le plan
/// (<see cref="PlanExecutor.ChecksStepId"/>, numéro 0).
/// </remarks>
public interface IExecutionObserver
{
    void StepStarted(PlanStep step, int stepNumber, int stepCount);

    void ActionStarted(PlanStep step, PlanAction action);

    /// <summary>Ligne de sortie d'un processus ou message de l'exécuteur.</summary>
    void Output(string line);

    /// <summary>Progression de l'action en cours (0–100), si connue.</summary>
    void Progress(double percent);

    void Warning(string message);

    void StepCompleted(PlanStep step, StepResult result);
}

/// <summary>Observateur sans effet.</summary>
public sealed class NullExecutionObserver : IExecutionObserver
{
    public static NullExecutionObserver Instance { get; } = new();

    public void StepStarted(PlanStep step, int stepNumber, int stepCount)
    {
    }

    public void ActionStarted(PlanStep step, PlanAction action)
    {
    }

    public void Output(string line)
    {
    }

    public void Progress(double percent)
    {
    }

    public void Warning(string message)
    {
    }

    public void StepCompleted(PlanStep step, StepResult result)
    {
    }
}
