using CommunityToolkit.Mvvm.Input;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Exchange;

/// <summary>Fenêtre « Copie anonyme » : données remplacées, et textes libres à relire.</summary>
public sealed partial class AnonymousCopyViewModel : ExchangeWindowViewModel
{
    private readonly AnonymousPreset _copy;

    public AnonymousCopyViewModel(Preset preset)
    {
        _copy = PresetAnonymizer.Anonymize(preset);
        Differences = new DifferencesViewModel { BeforeTitle = "Preset", AfterTitle = "Copie" };
        Differences.Show(_copy.Changes.Select(c => new PresetDifference(c.Part, PresetDifferenceKind.Changed, c.Path, null, c.Before, c.After)));
    }

    public override string Title => "Copie anonyme";

    public DifferencesViewModel Differences { get; }

    public Preset Copy => _copy.Preset;

    /// <summary>Textes libres : NTLike y remplace les noms connus, le reste se relit.</summary>
    public IReadOnlyList<string> ToReview => _copy.ToReview;

    public string ToReviewTitle => $"À relire ({ToReview.Count})";

    [RelayCommand]
    private void Save() => Accept();
}
