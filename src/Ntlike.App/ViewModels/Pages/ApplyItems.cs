using Ntlike.App.Services.Finish;
using Ntlike.Core.Execution;
using Ntlike.Core.Trials;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Ce que l'en-tête de la page « Appliquer » annonce.</summary>
public enum ApplyReadiness
{
    /// <summary>Le plan est en cours de construction.</summary>
    Checking,

    /// <summary>Il manque une source ou un prérequis : l'exécution est impossible.</summary>
    Incomplete,

    /// <summary>Le plan contient des erreurs : il ne s'exécute qu'après confirmation.</summary>
    Blocked,

    /// <summary>L'exécution est possible ; des avertissements restent à lire.</summary>
    Attention,

    Ready,
}

/// <summary>Problème du preset ou du plan, avec la page où le corriger.</summary>
/// <param name="Detail">Précision technique, à la demande.</param>
public sealed record IssueRow(IssueSeverity Severity, string Code, string Message, string? Detail, IssuePage? Page)
{
    /// <summary>Libellé du lien (« Ouvrir Registre »), ou null si aucune page ne correspond.</summary>
    public string? PageAction => Page is null ? null : $"Ouvrir {Page.Title}";
}

/// <summary>Problèmes de même gravité.</summary>
public sealed record IssueGroup(IssueSeverity Severity, string Title, IReadOnlyList<IssueRow> Issues)
{
    /// <summary>Les informations sont repliées : elles n'attendent rien de l'utilisateur.</summary>
    public bool IsExpanded => Severity != IssueSeverity.Info;
}

/// <summary>Prérequis affiché, avec ce que propose son bouton.</summary>
public sealed record PreconditionRow(Precondition Item)
{
    public PreconditionStatus Status => Item.Status;

    public string Title => Item.Title;

    public string Text => Item.Text;

    /// <summary>Libellé du bouton, ou null si rien n'est à faire.</summary>
    public string? ActionText => Item switch
    {
        { Status: PreconditionStatus.Ok } => null,
        { Action: PreconditionAction.Unmount } => "Démonter",
        { Action: PreconditionAction.RestartElevated } => "Relancer en administrateur",
        { Action: PreconditionAction.OpenPage, Page: { } page } => $"Ouvrir {page.Title}",
        _ => null,
    };
}

/// <summary>Fichier produit par une exécution terminée.</summary>
/// <param name="Exists">Faux si le fichier n'est pas à l'endroit prévu.</param>
public sealed record ArtifactRow(string Label, string Path, bool Exists)
{
    public string StatusText => Exists ? Label : $"{Label} introuvable";
}

/// <summary>Construction de l'espace de travail, ou exécution de cette session qui n'en est pas une (simulation, clé USB).</summary>
/// <param name="Report">Rapport HTML, ou null.</param>
/// <param name="Journal">Construction à effacer, ou null.</param>
public sealed record BuildRow(DateTimeOffset Date, string Title, string StateText, PlanRunState State, string DurationText, string? LogFile, string? Report, BuildJournal? Journal)
{
    public string DateText => FrenchFormat.DateAndTime(Date);

    /// <summary>En échec ou annulée, et rien n'a été construit depuis.</summary>
    public bool CanResume { get; init; }

    /// <summary>Dernier essai de l'image produite, ou null.</summary>
    public StoredTrial? Trial { get; init; }

    /// <summary>Image à essayer ; null si la construction n'en a pas produit, ou si elle a déjà un essai.</summary>
    public string? ImageToTry { get; init; }

    /// <summary>« Essai : conforme ».</summary>
    public string? TrialText => Trial?.Report is not { } report ? null : "Essai : " + (report.Stopped is not null ? "arrêté" : report.State switch
    {
        TrialCheckState.Failed => report.Verdict.Split(',')[0],
        TrialCheckState.Review => "à regarder",
        TrialCheckState.Right => "conforme",
        _ => "non contrôlé",
    });
}

/// <summary>Où vont les contenus sensibles (mots de passe) d'un script exporté.</summary>
public enum SensitiveContentMode
{
    /// <summary>Nulle part : le script les demande à son lancement.</summary>
    AskAtLaunch,

    /// <summary>Dans un dossier à côté du script, en clair.</summary>
    SeparateFolder,

    /// <summary>Dans le script, encodés mais non chiffrés.</summary>
    InsideScript,
}

/// <summary>Script exporté pendant cette session.</summary>
/// <param name="Path">Fichier .ps1, ou .sh pour une image Linux.</param>
/// <param name="LaunchCommand">Commande à saisir dans une console.</param>
/// <param name="SensitiveFolder">Dossier des contenus sensibles, s'il a été demandé.</param>
/// <param name="NeedsAdministrator">La console doit être ouverte en administrateur (DISM).</param>
public sealed record ExportedScript(string Path, string LaunchCommand, string? SensitiveFolder, bool NeedsAdministrator)
{
    public string LaunchHint => NeedsAdministrator ? "À lancer dans une console administrateur" : "À lancer dans une console";
}
