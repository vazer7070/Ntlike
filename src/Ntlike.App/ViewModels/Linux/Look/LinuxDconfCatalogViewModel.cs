using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.ViewModels.Remove;
using Ntlike.Core.Linux.Desktop;

namespace Ntlike.App.ViewModels.Linux.Look;

/// <summary>Clé dconf de l'image.</summary>
public sealed partial class LinuxDconfRow(LinuxDconfKey key) : ObservableObject
{
    /// <summary>Vrai si le preset la fixe.</summary>
    [ObservableProperty]
    private bool _isInPreset;

    public string Key { get; } = key.Key;

    public string Default { get; } = key.Default;

    public string? Summary { get; } = key.Summary;
}

/// <summary>Clés dconf que l'image connaît : recherche et ajout au preset.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Look.LinuxDconfCatalogView</c>.</remarks>
public sealed partial class LinuxDconfCatalogViewModel(Action<IReadOnlyList<LinuxDconfRow>> add) : ObservableObject
{
    private List<LinuxDconfRow> _all = [];

    /// <summary>Mots cherchés dans la clé et la description.</summary>
    [ObservableProperty]
    private string _query = string.Empty;

    /// <summary>Lignes sélectionnées, fournies par la vue.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    private IReadOnlyList<LinuxDconfRow> _selection = [];

    public BulkCollection<LinuxDconfRow> Rows { get; } = [];

    /// <summary>L'image n'a pas de bureau qui utilise dconf, ou n'est pas ouverte.</summary>
    public bool IsEmpty => _all.Count == 0;

    internal void Show(IReadOnlyList<LinuxDconfKey> keys, IEnumerable<string> known)
    {
        _all = keys.Select(k => new LinuxDconfRow(k)).ToList();
        Mark(known);
        OnPropertyChanged(nameof(IsEmpty));
        Filter();
    }

    /// <summary>Marque les clés que le preset fixe.</summary>
    internal void Mark(IEnumerable<string> known)
    {
        var keys = known.ToHashSet(StringComparer.Ordinal);
        foreach (var row in _all)
        {
            row.IsInPreset = keys.Contains(row.Key);
        }
    }

    partial void OnQueryChanged(string value) => Filter();

    private void Filter()
    {
        var words = Query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Rows.ReplaceAll(_all.Where(r => words.All(w =>
            r.Key.Contains(w, StringComparison.OrdinalIgnoreCase) || r.Summary?.Contains(w, StringComparison.OrdinalIgnoreCase) == true || r.Default.Contains(w, StringComparison.OrdinalIgnoreCase))));
    }

    private bool HasSelection() => Selection.Count > 0;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Add() => add(Selection);
}
