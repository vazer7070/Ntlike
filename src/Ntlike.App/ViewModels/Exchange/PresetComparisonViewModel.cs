namespace Ntlike.App.ViewModels.Exchange;

/// <summary>Fenêtre « Comparer » : preset actuel et autre preset.</summary>
public sealed class PresetComparisonViewModel : ExchangeWindowViewModel
{
    public PresetComparisonViewModel(Core.Presets.Preset current, Core.Presets.Preset other, string otherPath)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(other);
        Source = otherPath;
        Differences = new DifferencesViewModel { BeforeTitle = "Preset actuel", AfterTitle = Path.GetFileName(otherPath) };
        Differences.Show(Core.Import.PresetComparison.Compare(current, other));
    }

    public override string Title => "Comparer";

    public override string? Source { get; }

    public DifferencesViewModel Differences { get; }
}
