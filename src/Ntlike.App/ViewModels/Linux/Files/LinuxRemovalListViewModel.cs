using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Files;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Linux.Files;

/// <summary>Ligne de <c>linux.files.remove</c>.</summary>
public sealed partial class LinuxRemovalRow(LinuxRemovalListViewModel owner, string pattern) : ObservableObject
{
    [ObservableProperty]
    private string _pattern = pattern;

    [ObservableProperty]
    private FieldIssue? _issue;

    partial void OnPatternChanged(string value) => owner.OnEdited();
}

/// <summary>Chemins et motifs retirés, dans l'ordre : la dernière ligne qui désigne un élément l'emporte.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Files.LinuxRemovalListView</c>.</remarks>
public sealed partial class LinuxRemovalListViewModel : ObservableObject
{
    private readonly ProjectSession _session;
    private readonly Action _changed;

    public LinuxRemovalListViewModel(ProjectSession session, Action changed)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        Rows.CollectionChanged += (_, _) =>
        {
            MoveUpCommand.NotifyCanExecuteChanged();
            MoveDownCommand.NotifyCanExecuteChanged();
        };
    }

    public ObservableCollection<LinuxRemovalRow> Rows { get; } = [];

    /// <summary>Lignes sélectionnées, fournies par la vue.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand), nameof(MoveUpCommand), nameof(MoveDownCommand))]
    private IReadOnlyList<LinuxRemovalRow> _selection = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    private string _text = string.Empty;

    public string Header => Rows.Count == 0 ? "À retirer" : $"À retirer ({Rows.Count})";

    private List<string> Lines => _session.Preset.Linux.Files.Remove;

    /// <summary>Relit le preset et ses remarques.</summary>
    public void Refresh()
    {
        if (!Lines.SequenceEqual(Rows.Select(r => r.Pattern), StringComparer.Ordinal))
        {
            Rows.Clear();
            foreach (var line in Lines)
            {
                Rows.Add(new LinuxRemovalRow(this, line));
            }

            OnPropertyChanged(nameof(Header));
        }

        var preset = new Preset { System = PresetSystem.Linux };
        preset.Linux.Files.Remove.AddRange(Lines);
        var issues = PresetValidator.Validate(preset).ToLookup(i => i.Path ?? string.Empty, StringComparer.Ordinal);
        for (var i = 0; i < Rows.Count; i++)
        {
            Rows[i].Issue = issues[$"linux.files.remove[{i}]"].OrderByDescending(x => x.Severity).Select(FieldIssue.From).FirstOrDefault();
        }
    }

    internal void OnEdited() => Store();

    private bool CanAdd() => !string.IsNullOrWhiteSpace(Text);

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add()
    {
        foreach (var line in StringListEditorViewModel.SplitLines(Text).Where(l => l != "!"))
        {
            // Ajoutée de nouveau, une ligne passe à la fin : c'est là qu'elle l'emporte.
            if (Rows.FirstOrDefault(r => r.Pattern == line) is { } known)
            {
                Rows.Remove(known);
            }

            Rows.Add(new LinuxRemovalRow(this, line));
        }

        Text = string.Empty;
        Store();
    }

    private bool HasSelection() => Selection.Count > 0;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove()
    {
        foreach (var row in Selection.ToList())
        {
            Rows.Remove(row);
        }

        Selection = [];
        Store();
    }

    private bool CanMoveUp() => Selection is [var row] && Rows.IndexOf(row) > 0;

    private bool CanMoveDown() => Selection is [var row] && Rows.IndexOf(row) is >= 0 and var index && index < Rows.Count - 1;

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => Move(-1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => Move(1);

    private void Move(int delta)
    {
        var index = Rows.IndexOf(Selection[0]);
        Rows.Move(index, index + delta);
        Store();
    }

    private void Store()
    {
        Lines.Clear();
        Lines.AddRange(Rows.Select(r => r.Pattern));
        OnPropertyChanged(nameof(Header));
        _changed();
    }
}
