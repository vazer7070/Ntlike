using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services;
using Ntlike.App.Services.Registry;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Fichier .reg de la liste du preset, avec le résultat de sa vérification.</summary>
public sealed partial class RegFileRowViewModel : ObservableObject
{
    private IReadOnlyList<RegFileMessage> _presetMessages = [];

    public RegFileRowViewModel(string path)
    {
        Path = path ?? throw new ArgumentNullException(nameof(path));
    }

    /// <summary>Chemin tel qu'écrit dans le preset (jetons compris).</summary>
    public string Path { get; }

    public string FileName => string.IsNullOrWhiteSpace(Path) ? "(chemin vide)"
        : WinPath.GetFileName(Path) is { Length: > 0 } name ? name
        : Path;

    /// <summary>Dossier du fichier, ou null s'il n'est pas précisé.</summary>
    public string? Folder => WinPath.GetDirectoryName(Path) is { Length: > 0 } folder ? folder : null;

    /// <summary>Résultat de la vérification, ou null tant qu'elle n'a pas eu lieu.</summary>
    public RegFileInspection? Inspection { get; private set; }

    /// <summary>Le fichier doit être (re)lu : il vient d'être ajouté, ou la page vient d'être affichée.</summary>
    internal bool NeedsCheck { get; set; } = true;

    /// <summary>Remarques sur le chemin et sur le contenu, de la plus grave à la moins grave.</summary>
    public IReadOnlyList<RegFileMessage> Messages =>
        [.. _presetMessages.Concat(Inspection?.Messages ?? []).OrderByDescending(m => m.Severity)];

    /// <summary>Opérations lues, avec leur destination dans l'image.</summary>
    public IReadOnlyList<RegistryOperationPreview> Operations => Inspection?.Operations ?? [];

    public bool HasOperations => Operations.Count > 0;

    public bool HasMessages => Messages.Count > 0;

    /// <summary>État affiché par une icône : vérifié, à surveiller, en erreur ou en attente.</summary>
    public LogLevel Status =>
        Inspection is null ? LogLevel.Debug
        : Messages.Any(m => m.Severity == IssueSeverity.Error) ? LogLevel.Error
        : Messages.Any(m => m.Severity == IssueSeverity.Warning) ? LogLevel.Warning
        : LogLevel.Success;

    /// <summary>Résumé sur une ligne (ex. « 12 opérations dans l'image, 1 refusée »).</summary>
    public string Summary
    {
        get
        {
            if (Inspection is not { } inspection)
            {
                return "Vérification…";
            }

            if (!inspection.WasRead)
            {
                return inspection.Severity == IssueSeverity.Error ? "Introuvable ou illisible" : "Non vérifiable maintenant";
            }

            if (inspection.HasSyntaxErrors)
            {
                var errors = inspection.Messages.Count(m => m.Severity == IssueSeverity.Error);
                return errors == 1 ? "1 erreur à corriger" : $"{errors} erreurs à corriger";
            }

            var parts = new List<string>();
            if (inspection.OfflineCount > 0)
            {
                parts.Add(inspection.OfflineCount == 1 ? "1 opération dans l'image" : $"{inspection.OfflineCount} opérations dans l'image");
            }

            if (inspection.DeferredCount > 0)
            {
                parts.Add($"{inspection.DeferredCount} à la 1re ouverture de session");
            }

            if (inspection.RefusedCount > 0)
            {
                parts.Add(inspection.RefusedCount == 1 ? "1 refusée" : $"{inspection.RefusedCount} refusées");
            }

            return parts.Count == 0 ? "Aucune opération" : string.Join(", ", parts);
        }
    }

    /// <summary>Enregistre le résultat d'une vérification et les problèmes signalés par la validation du preset.</summary>
    internal void Apply(RegFileInspection inspection, IEnumerable<ValidationIssue> presetIssues)
    {
        Inspection = inspection;
        _presetMessages = presetIssues.Select(i => new RegFileMessage(i.Severity, i.Message, i.Detail)).ToList();
        NeedsCheck = false;
        OnPropertyChanged(string.Empty);
    }
}
