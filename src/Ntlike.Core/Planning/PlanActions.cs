using Ntlike.Core.Components.Protections;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Planning;

/// <summary>
/// Action élémentaire d'un plan. L'ensemble des types est FERMÉ : l'exécuteur (C#) et l'exportateur PowerShell
/// savent traiter chacun d'eux. Composez les besoins avec ces types plutôt que d'en créer de nouveaux ; seule une opération
/// réalisée par NTLike lui-même (API, SSH…) dérive de <see cref="HostedAction"/>, que tous traitent de la même façon.
/// Tous les chemins sont des chemins Windows (voir <see cref="Utilities.WinPath"/>).
/// </summary>
public abstract record PlanAction
{
    /// <summary>Description lisible (français) affichée dans l'aperçu et les journaux.</summary>
    public string? Description { get; init; }

    /// <summary>
    /// Ce que NTLike contrôle juste avant l'action, d'après l'état de l'image à cet instant. Un script exporté n'en tient pas compte :
    /// l'action, seule, y fait le même travail.
    /// </summary>
    public ActionGuard? Guard { get; init; }

    /// <summary>Ce que l'action fait au-delà de l'image et de l'espace de travail ; null si elle n'y touche pas.</summary>
    public virtual OutsideEffect? Effect { get; init; }
}

/// <summary>Contrôle fait par NTLike autour d'une action (<see cref="PlanAction.Guard"/>).</summary>
public abstract record ActionGuard
{
    /// <summary>
    /// Action à exécuter, parfois allégée ; null s'il n'y a rien à faire. Si une action remplacée échoue, celle du plan est exécutée. Une
    /// exception n'empêche pas l'action : elle est notée au journal.
    /// </summary>
    public abstract Task<PlanAction?> PrepareAsync(PlanAction action, IHostedActionContext context, CancellationToken cancellationToken);

    /// <summary>
    /// Ce qui peut réparer la cause d'un échec, ou null. L'exécuteur ne fait une même réparation qu'une fois par plan ; si elle réussit, l'action est refaite
    /// une fois.
    /// </summary>
    /// <param name="code">Code de la commande en échec (celui que dism.exe écrit, sinon son code de sortie).</param>
    public virtual PlanAction? RepairFor(uint code) => null;

    /// <summary>L'action a réussi.</summary>
    /// <param name="action">Action exécutée.</param>
    /// <param name="context">Étape en cours.</param>
    public virtual void Succeeded(PlanAction action, IHostedActionContext context)
    {
    }

    /// <summary>L'action a échoué.</summary>
    /// <param name="action">Action exécutée.</param>
    /// <param name="reason">Raison, en une phrase.</param>
    /// <param name="context">Étape en cours.</param>
    public virtual void Failed(PlanAction action, string reason, IHostedActionContext context)
    {
    }
}

/// <summary>Type de sortie d'un processus, pour l'analyse de progression.</summary>
public enum ProcessOutputKind
{
    Plain,

    /// <summary>Sortie dism.exe : barres de progression « [===   45.0%   ] » et ligne « Error: 0x... ».</summary>
    Dism,
}

/// <summary>Exécute un programme avec une ligne d'arguments déjà quotée selon les conventions de l'outil.</summary>
/// <param name="FileName">Programme (ex. <c>dism.exe</c>, chemin complet d'oscdimg.exe).</param>
/// <param name="Arguments">Arguments bruts (voir <see cref="Utilities.CommandLine"/>).</param>
public sealed record RunProcessAction(string FileName, string Arguments) : PlanAction
{
    public IReadOnlyList<int> SuccessExitCodes { get; init; } = [0];

    public ProcessOutputKind OutputKind { get; init; } = ProcessOutputKind.Plain;

    public string? WorkingDirectory { get; init; }

    /// <summary>Délai maximal ; null = illimité.</summary>
    public int? TimeoutSeconds { get; init; }

    /// <summary>Nouvelles tentatives en cas d'échec (ex. <c>reg unload</c> quand une poignée reste ouverte).</summary>
    public int Retries { get; init; }

    public int RetryDelaySeconds { get; init; } = 2;

    /// <summary>Un échec n'interrompt pas l'étape (consigné en avertissement).</summary>
    public bool AllowFailure { get; init; }
}

/// <summary>Exécute un script Windows PowerShell 5.1 (powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass).</summary>
/// <param name="Script">Script compatible Windows PowerShell 5.1. Doit lever une erreur (throw / exit non nul) en cas d'échec.</param>
public sealed record PowerShellAction(string Script) : PlanAction
{
    /// <summary>Début d'une ligne de sortie que l'exécution transforme en avertissement de l'étape.</summary>
    public const string WarningPrefix = "AVERTISSEMENT : ";

    public int? TimeoutSeconds { get; init; }

    public bool AllowFailure { get; init; }

    /// <summary>
    /// Code de sortie par lequel le script dit qu'il refuse, avant d'avoir rien modifié : l'exécution finit alors comme après une vérification en échec.
    /// </summary>
    public int? RefusalExitCode { get; init; }

    /// <summary>Fichiers et dossiers de l'ordinateur que le script lit : s'ils changent, une reprise refait l'étape.</summary>
    public IReadOnlyList<string> Reads { get; init; } = [];

    /// <summary>Sortie du script à analyser pour la progression (ex. <see cref="ProcessOutputKind.Dism"/> si le script lance dism.exe).</summary>
    public ProcessOutputKind OutputKind { get; init; } = ProcessOutputKind.Plain;
}

/// <summary>Encodage d'un fichier texte écrit par le plan.</summary>
public enum TextFileEncoding
{
    /// <summary>UTF-8 sans BOM (XML, JSON, .cmd ASCII).</summary>
    Utf8,

    /// <summary>UTF-8 avec BOM (scripts .ps1 contenant des caractères non ASCII pour Windows PowerShell 5.1).</summary>
    Utf8Bom,

    /// <summary>UTF-16 LE avec BOM (fichiers .reg « Windows Registry Editor Version 5.00 »).</summary>
    Utf16LeBom,

    Ascii,
}

/// <summary>Écrit un fichier texte (créé avec ses dossiers parents). Les fins de ligne sont celles de <see cref="Content"/>.</summary>
public sealed record WriteTextFileAction(string Path, string Content) : PlanAction
{
    public TextFileEncoding Encoding { get; init; } = TextFileEncoding.Utf8;

    public bool Overwrite { get; init; } = true;

    /// <summary>Contenu sensible (mots de passe) : masqué dans l'aperçu et les journaux, et l'export PowerShell le signale.</summary>
    public bool Sensitive { get; init; }
}

/// <summary>
/// Copie un fichier (<paramref name="Destination"/> = chemin complet du fichier cible) ou le <b>contenu</b> d'un dossier
/// (<paramref name="Destination"/> = dossier qui le reçoit, sous-dossiers compris si <see cref="Recurse"/>). Les dossiers
/// parents sont créés.
/// </summary>
public sealed record CopyAction(string Source, string Destination) : PlanAction
{
    public bool Recurse { get; init; } = true;

    public bool Overwrite { get; init; } = true;

    /// <summary>
    /// Fichier : si <see cref="Destination"/> est un dossier existant, la source y est copiée sous son nom (destination saisie par
    /// l'utilisateur). Sinon, une telle destination est une erreur.
    /// </summary>
    public bool IntoExistingFolder { get; init; }

    /// <summary>Contenu sensible (mots de passe) : signalé dans l'aperçu et l'export PowerShell ; le contenu n'est jamais journalisé.</summary>
    public bool Sensitive { get; init; }
}

public sealed record CreateDirectoryAction(string Path) : PlanAction;

/// <summary>Supprime un fichier ou un dossier.</summary>
public sealed record DeletePathAction(string Path) : PlanAction
{
    public bool Recurse { get; init; } = true;

    public bool IgnoreMissing { get; init; } = true;

    /// <summary>Prend possession et accorde les droits (takeown/icacls) avant suppression (fichiers système de l'image).</summary>
    public bool TakeOwnership { get; init; }

    /// <summary>Un échec n'interrompt pas l'étape (consigné en avertissement).</summary>
    public bool AllowFailure { get; init; }
}

public enum MessageLevel
{
    Info,
    Warning,
}

/// <summary>Message informatif (aucun effet).</summary>
public sealed record MessageAction(string Message) : PlanAction
{
    public MessageLevel Level { get; init; } = MessageLevel.Info;
}

/// <summary>Base des actions DISM « dynamiques » : les éléments réels sont résolus à l'exécution dans l'image montée.</summary>
/// <param name="ImagePath">Dossier de montage de l'image hors ligne.</param>
/// <param name="Patterns">Motifs à jokers insensibles à la casse.</param>
public abstract record DismPatternAction(string ImagePath, IReadOnlyList<string> Patterns) : PlanAction
{
    /// <summary>Continue si un élément ne peut pas être supprimé (consigné en avertissement).</summary>
    public bool ContinueOnItemError { get; init; } = true;

    /// <summary>
    /// Motifs des fonctions protégées, aussi présents dans <see cref="Patterns"/> précédés de <c>!</c> : le journal dit ce qui est
    /// conservé, et pour quelle fonction.
    /// </summary>
    public IReadOnlyList<ProtectedPattern> Protected { get; init; } = [];

    /// <summary>
    /// Second passage, après l'ajout de paquets : seulement ce qui est revenu, et rien à signaler quand rien ne l'est.
    /// </summary>
    public bool Returned { get; init; }

    /// <summary>
    /// Ce Windows peut ne pas avoir ce genre d'éléments (applications de Server Core, capacités avant Windows 10) : si DISM refuse
    /// d'en donner la liste, c'est un avertissement.
    /// </summary>
    public bool MayBeUnsupported { get; init; }
}

/// <summary>Supprime les applications provisionnées dont le DisplayName ou le PackageName correspond.</summary>
public sealed record RemoveProvisionedAppxAction(string ImagePath, IReadOnlyList<string> Patterns)
    : DismPatternAction(ImagePath, Patterns);

/// <summary>Supprime les capacités installées dont l'identité correspond.</summary>
public sealed record RemoveCapabilitiesAction(string ImagePath, IReadOnlyList<string> Patterns)
    : DismPatternAction(ImagePath, Patterns);

/// <summary>Désactive les fonctionnalités activées dont le nom correspond.</summary>
public sealed record DisableFeaturesAction(string ImagePath, IReadOnlyList<string> Patterns)
    : DismPatternAction(ImagePath, Patterns)
{
    public bool RemovePayload { get; init; }
}

/// <summary>Supprime les paquets CBS installés dont l'identité correspond.</summary>
public sealed record RemovePackagesAction(string ImagePath, IReadOnlyList<string> Patterns)
    : DismPatternAction(ImagePath, Patterns);

/// <summary>Supprime les pilotes tiers dont le nom publié ou le nom de fichier d'origine correspond.</summary>
public sealed record RemoveDriversAction(string ImagePath, IReadOnlyList<string> Patterns)
    : DismPatternAction(ImagePath, Patterns);

/// <summary>
/// Applique des opérations de registre directement par l'API Windows, depuis le processus NTLike, avec les privilèges
/// SeBackupPrivilege et SeRestorePrivilege (ouverture <c>REG_OPTION_BACKUP_RESTORE</c>) : les clés protégées
/// (propriétaire TrustedInstaller) sont modifiables. UCPD peut refuser certaines valeurs à tout programme que Microsoft n'a
/// pas signé : <see cref="Verify"/> signale alors l'écart.
/// Les clés sont <b>déjà traduites</b> vers les ruches montées (<c>HKLM\NTLIKE_SOFTWARE\…</c>) ; le jeton
/// <see cref="OfflineHives.ControlSetToken"/> est résolu à l'exécution d'après <c>Select\Current</c>.
/// Les ruches doivent être chargées par une étape précédente (ou la même) et déchargées dans <c>Finally</c>.
/// L'export PowerShell utilise un fichier .reg et reg.exe, sans ces garanties.
/// </summary>
public sealed record ApplyRegistryAction(IReadOnlyList<RegistryOperation> Operations) : PlanAction
{
    /// <summary>Relit chaque valeur écrite et signale un écart.</summary>
    public bool Verify { get; init; } = true;
}

/// <summary>
/// Rend supprimables tous les paquets CBS de l'image (<c>Visibility</c> = 1, sous-clés <c>Owners</c> supprimées) dans la
/// ruche SOFTWARE montée. La liste des paquets n'est connue qu'à l'exécution : l'exécuteur les énumère par
/// <see cref="IRegistryEditor.UnhidePackages"/> (mêmes privilèges que <see cref="ApplyRegistryAction"/>) ; l'export
/// PowerShell utilise un script autonome de même effet. La ruche doit être chargée et déchargée par la même étape.
/// </summary>
/// <param name="SoftwareMountKey">Racine de la ruche SOFTWARE montée (<c>HKLM\NTLIKE_SOFTWARE</c>).</param>
public sealed record UnhidePackagesAction(string SoftwareMountKey) : PlanAction;
