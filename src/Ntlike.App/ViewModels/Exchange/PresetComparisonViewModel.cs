using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Exchange;

/// <summary>Fenêtre « Comparer » : preset actuel et autre preset.</summary>
public sealed class PresetComparisonViewModel : ExchangeWindowViewModel
{
    /// <param name="current">Preset ouvert.</param>
    /// <param name="other">Autre preset.</param>
    /// <param name="otherPath">Fichier de l'autre preset.</param>
    /// <param name="issues">Réglages de ce fichier que NTLike n'a pas lus : la comparaison ne les montre pas.</param>
    public PresetComparisonViewModel(Core.Presets.Preset current, Core.Presets.Preset other, string otherPath, IReadOnlyList<ValidationIssue>? issues = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(other);
        Source = otherPath;
        Issues = issues ?? [];
        Differences = new DifferencesViewModel { BeforeTitle = "Preset actuel", AfterTitle = Path.GetFileName(otherPath) };
        Differences.Show(Core.Import.PresetComparison.Compare(current, other));
    }

    public override string Title => "Comparer";

    public override string? Source { get; }

    public IReadOnlyList<ValidationIssue> Issues { get; }

    public DifferencesViewModel Differences { get; }
}
