using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;

namespace Ntlike.App.ViewModels.Linux.Rows;

/// <summary>Ligne d'une <see cref="RowNames"/> : modifiable sur place.</summary>
public sealed partial class RowName(RowNames owner, string value) : ObservableObject
{
    [ObservableProperty]
    private string _value = value;

    /// <summary>Nom affiché d'une valeur connue (« Firefox » pour <c>firefox.desktop</c>).</summary>
    [ObservableProperty]
    private string? _caption;

    [ObservableProperty]
    private FieldIssue? _issue;

    partial void OnValueChanged(string value) => owner.OnEdited(this);
}

/// <summary>Liste de noms du preset : saisie libre, valeurs proposées par l'image, remarque de chaque ligne.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Rows.RowNamesBox</c>.</remarks>
public sealed partial class RowNames : ObservableObject
{
    /// <summary>Au-delà, la liste des valeurs proposées ne se parcourt plus : la saisie la réduit.</summary>
    private const int MaxMatches = 200;

    private readonly Func<List<string>?> _list;
    private readonly Action _changed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChoices), nameof(Matches))]
    private IReadOnlyList<Choice<string>> _choices = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Matches))]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    private string _text = string.Empty;

    /// <summary>Faux si le preset n'a pas de liste (elle vaut null).</summary>
    [ObservableProperty]
    private bool _isVisible;

    /// <param name="list">Liste du preset, relue à chaque opération ; null = pas de liste.</param>
    /// <param name="changed">Appelé après chaque modification du preset.</param>
    public RowNames(string label, Func<List<string>?> list, Action changed)
    {
        Label = label;
        _list = list ?? throw new ArgumentNullException(nameof(list));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        Rows.CollectionChanged += (_, _) =>
        {
            MoveUpCommand.NotifyCanExecuteChanged();
            MoveDownCommand.NotifyCanExecuteChanged();
        };
        Load();
    }

    public string Label { get; }

    /// <summary>Exemple affiché dans le champ vide.</summary>
    public string? Placeholder { get; init; }

    /// <summary>Boutons « Fichiers… », « Dossier… ».</summary>
    public IReadOnlyList<RowLink> Actions { get; init; } = [];

    /// <summary>L'ordre des lignes compte.</summary>
    public bool CanMove { get; init; }

    /// <summary>Découpe d'une saisie de plusieurs valeurs.</summary>
    public Func<string, IEnumerable<string>> Split { get; init; } = StringListEditorViewModel.SplitLines;

    /// <summary>Forme écrite dans le preset (<c>firefox</c> → <c>firefox.desktop</c>).</summary>
    public Func<string, string> Normalize { get; init; } = value => value;

    public ObservableCollection<RowName> Rows { get; } = [];

    public bool HasChoices => Choices.Count > 0;

    /// <summary>Valeurs proposées qui contiennent la saisie et qui manquent à la liste.</summary>
    public IReadOnlyList<Choice<string>> Matches
    {
        get
        {
            var known = Rows.Select(r => r.Value).ToHashSet(StringComparer.Ordinal);
            var text = Text.Trim();
            return Choices.Where(c => !known.Contains(c.Value) && (c.Value.Contains(text, StringComparison.OrdinalIgnoreCase) || c.Label.Contains(text, StringComparison.CurrentCultureIgnoreCase)))
                .Take(MaxMatches).ToList();
        }
    }

    /// <summary>Relit le preset.</summary>
    public void Load()
    {
        var values = _list();
        IsVisible = values is not null;
        if (!(values ?? []).SequenceEqual(Rows.Select(r => r.Value), StringComparer.Ordinal))
        {
            Rows.Clear();
            foreach (var value in values ?? [])
            {
                Rows.Add(Create(value));
            }

            OnPropertyChanged(nameof(Matches));
        }
    }

    /// <summary>Ajoute des valeurs ; celles que la liste contient déjà sont ignorées.</summary>
    public void Add(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var count = Rows.Count;
        foreach (var value in values.Select(v => v.Trim()).Where(v => v.Length > 0).Select(Normalize))
        {
            if (!Rows.Any(r => r.Value == value))
            {
                Rows.Add(Create(value));
            }
        }

        if (Rows.Count > count)
        {
            Store();
        }
    }

    /// <summary>Remarque de chaque ligne, d'après son rang.</summary>
    public void SetIssues(Func<int, FieldIssue?> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        for (var i = 0; i < Rows.Count; i++)
        {
            Rows[i].Issue = issues(i);
        }
    }

    internal void OnEdited(RowName row)
    {
        // La remarque portait sur la valeur précédente.
        row.Issue = null;
        row.Caption = CaptionOf(row.Value);
        Store();
    }

    partial void OnChoicesChanged(IReadOnlyList<Choice<string>> value)
    {
        foreach (var row in Rows)
        {
            row.Caption = CaptionOf(row.Value);
        }
    }

    private RowName Create(string value) => new(this, value) { Caption = CaptionOf(value) };

    private string? CaptionOf(string value) => Choices.FirstOrDefault(c => c.Value == value) is { } choice && choice.Label != value ? choice.Label : null;

    private bool CanAdd() => !string.IsNullOrWhiteSpace(Text);

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add()
    {
        var values = Split(Text);
        Text = string.Empty;
        Add(values);
    }

    [RelayCommand]
    private void Remove(RowName row)
    {
        Rows.Remove(row);
        Store();
    }

    private bool CanMoveUp(RowName? row) => row is not null && Rows.IndexOf(row) > 0;

    private bool CanMoveDown(RowName? row) => row is not null && Rows.IndexOf(row) is >= 0 and var index && index < Rows.Count - 1;

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp(RowName row) => Move(row, -1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown(RowName row) => Move(row, 1);

    private void Move(RowName row, int delta)
    {
        var index = Rows.IndexOf(row);
        if (index >= 0 && index + delta >= 0 && index + delta < Rows.Count)
        {
            Rows.Move(index, index + delta);
            Store();
        }
    }

    private void Store()
    {
        if (_list() is { } list)
        {
            list.Clear();
            list.AddRange(Rows.Select(r => r.Value));
        }

        OnPropertyChanged(nameof(Matches));
        _changed();
    }
}
