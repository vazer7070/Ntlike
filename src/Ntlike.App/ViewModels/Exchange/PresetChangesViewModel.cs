using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Finish;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Exchange;

/// <summary>À quoi « Modifications » compare le preset.</summary>
public enum PresetChangesBase
{
    /// <summary>Tout ce que le preset change.</summary>
    Empty,

    /// <summary>Ce qui n'est pas encore enregistré.</summary>
    File,
}

/// <summary>Fenêtre « Modifications » : ce que le preset change, page par page. Chaque ligne s'annule seule, aussitôt.</summary>
public sealed partial class PresetChangesViewModel : ExchangeWindowViewModel
{
    private readonly Func<Preset> _current;
    private readonly Preset? _file;
    private readonly Action<Preset, string> _replace;

    /// <param name="current">Preset ouvert.</param>
    /// <param name="file">Preset enregistré ; null s'il n'a pas de fichier.</param>
    /// <param name="replace">Remplace les réglages du preset ouvert ; le texte nomme la modification dans « Annuler ».</param>
    public PresetChangesViewModel(Func<Preset> current, Preset? file, Action<Preset, string> replace)
    {
        _current = current ?? throw new ArgumentNullException(nameof(current));
        _file = file;
        _replace = replace ?? throw new ArgumentNullException(nameof(replace));
        Differences = new DifferencesViewModel
        {
            AfterTitle = "Dans le preset",
            RevertCommand = RevertCommand,
            TitleOf = d => IssuePages.FromPath(d.Path)?.Title ?? d.Part.Title,
        };
        Differences.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(DifferencesViewModel.SelectedPart))
            {
                RevertPageCommand.NotifyCanExecuteChanged();
            }
            else if (e.PropertyName is nameof(DifferencesViewModel.SelectedRow))
            {
                ShowCommand.NotifyCanExecuteChanged();
            }
        };
        Refresh();
    }

    public override string Title => "Modifications";

    public DifferencesViewModel Differences { get; }

    public IReadOnlyList<Choice<PresetChangesBase>> Bases { get; } =
    [
        new(PresetChangesBase.Empty, "Tout le preset"),
        new(PresetChangesBase.File, "Non enregistrées"),
    ];

    /// <summary>Le preset a un fichier auquel le comparer.</summary>
    public bool HasFile => _file is not null;

    [ObservableProperty]
    private PresetChangesBase _base;

    /// <summary>Réglage à montrer sur sa page une fois la fenêtre fermée, ou null.</summary>
    public PresetDifference? Shown { get; private set; }

    private Preset Reference => Base == PresetChangesBase.File && _file is not null ? _file : new Preset();

    [RelayCommand]
    private void Revert(DifferenceRow? row)
    {
        if (row is not null)
        {
            var index = Differences.SelectedPart?.Rows.ToList().IndexOf(row) ?? -1;
            var title = Differences.SelectedPart?.Title;
            Revert([row], $"Retour : {row.Name}");

            // La liste reste où elle était.
            if (index >= 0 && Differences.SelectedPart is { } part && part.Title == title)
            {
                Differences.SelectedRow = part.Rows[Math.Min(index, part.Rows.Count - 1)];
            }
        }
    }

    private bool CanRevertPage() => Differences.SelectedPart is not null;

    /// <summary>Annule les lignes montrées de la page choisie.</summary>
    [RelayCommand(CanExecute = nameof(CanRevertPage))]
    private void RevertPage() => Revert(Differences.SelectedPart!.Rows, $"Retour : {Differences.SelectedPart.Title}");

    private bool CanShow() => Differences.SelectedRow is { } row && IssuePages.FromPath(row.Difference.Path) is not null;

    /// <summary>Ferme la fenêtre et montre le réglage sur sa page.</summary>
    [RelayCommand(CanExecute = nameof(CanShow))]
    private void Show()
    {
        Shown = Differences.SelectedRow!.Difference;
        Accept();
    }

    private void Revert(IReadOnlyList<DifferenceRow> rows, string name)
    {
        _replace(PresetComparison.Revert(Reference, _current(), rows.Select(r => r.Difference).ToList()), name);
        Refresh();
    }

    private void Refresh()
    {
        Differences.BeforeTitle = Base == PresetChangesBase.File ? "Enregistré" : "Au départ";
        Differences.Show(PresetComparison.Compare(Reference, _current(), includeHeader: Base == PresetChangesBase.File));
    }

    partial void OnBaseChanged(PresetChangesBase value) => Refresh();
}
