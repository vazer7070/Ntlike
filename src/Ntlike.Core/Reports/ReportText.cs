using Ntlike.Core.Execution;

namespace Ntlike.Core.Reports;

/// <summary>Mots français du rapport.</summary>
public static class ReportText
{
    public static string State(BuildState state) => state switch
    {
        BuildState.Succeeded => "Réussie",
        BuildState.CompletedWithErrors => "Terminée avec des échecs",
        BuildState.Failed => "En échec",
        BuildState.Cancelled => "Annulée",
        BuildState.Abandoned => "Abandonnée",
        _ => "En cours",
    };

    public static string Status(ReportStatus status) => status switch
    {
        ReportStatus.Done => "fait",
        ReportStatus.Removed => "retiré",
        ReportStatus.Added => "ajouté",
        ReportStatus.Changed => "modifié",
        ReportStatus.Kept => "gardé (protection)",
        ReportStatus.Returned => "revenu",
        ReportStatus.NotFound => "introuvable",
        ReportStatus.Refused => "refusé",
        ReportStatus.Failed => "échec",
        ReportStatus.NotRun => "non fait",
        _ => "info",
    };

    public static string Step(JournalStepState state) => state switch
    {
        JournalStepState.Succeeded => "réussie",
        JournalStepState.Warnings => "avertissements",
        JournalStepState.Failed => "échec",
        JournalStepState.Running => "interrompue",
        _ => "non faite",
    };
}
