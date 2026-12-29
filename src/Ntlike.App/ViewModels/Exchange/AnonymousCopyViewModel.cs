using CommunityToolkit.Mvvm.Input;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Exchange;

/// <summary>Texte libre à relire.</summary>
/// <param name="Path">Chemin dans le preset.</param>
/// <param name="Name">Partie et nom du réglage.</param>
public sealed record ReviewRow(string Path, string Name)
{
    public string ToolTip { get; } = ExchangeWindowViewModel.ToolTipOf(Name, Path);
}

/// <summary>Fenêtre « Copie anonyme » : données remplacées, et textes libres à relire.</summary>
public sealed partial class AnonymousCopyViewModel : ExchangeWindowViewModel
{
    private readonly AnonymousPreset _copy;

    public AnonymousCopyViewModel(Preset preset)
    {
        _copy = PresetAnonymizer.Anonymize(preset);
        Differences = new DifferencesViewModel { BeforeTitle = "Preset", AfterTitle = "Copie" };
        ToReview = PresetNames.InPageOrder(_copy.ToReview.Zip(_copy.ToReviewNames, (path, name) => new ReviewRow(path, name)), r => r.Path);
        Differences.Show(_copy.Changes.Select(c => new PresetDifference(c.Part, PresetDifferenceKind.Changed, c.Path, null, c.Before, c.After) { Name = c.Name, BeforeText = c.BeforeText, AfterText = c.AfterText }));
    }

    public override string Title => "Copie anonyme";

    public DifferencesViewModel Differences { get; }

    public Preset Copy => _copy.Preset;

    /// <summary>Textes libres : NTLike y remplace les noms connus, le reste se relit.</summary>
    public IReadOnlyList<ReviewRow> ToReview { get; }

    public string ToReviewTitle => $"À relire ({ToReview.Count})";

    [RelayCommand]
    private void Save() => Accept();
}
