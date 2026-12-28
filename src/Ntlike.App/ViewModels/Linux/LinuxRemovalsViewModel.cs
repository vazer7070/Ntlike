using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.ViewModels.Registry;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Nom qu'un preset peut retirer de l'image.</summary>
public sealed partial class LinuxRemovalRow : ObservableObject
{
    private readonly Action<LinuxRemovalRow, bool> _changed;

    public LinuxRemovalRow(string name, string? detail, bool isRemoved, Action<LinuxRemovalRow, bool> changed)
    {
        (Name, Detail, _isRemoved, _changed) = (name, detail, isRemoved, changed);
    }

    public string Name { get; }

    public string? Detail { get; }

    [ObservableProperty]
    private bool _isRemoved;

    partial void OnIsRemovedChanged(bool value) => _changed(this, value);
}

/// <summary>Comptes ou groupes à retirer : ceux de l'image, à cocher, et tout autre nom.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.LinuxRemovalsView</c>.</remarks>
public sealed partial class LinuxRemovalsViewModel : ObservableObject
{
    private readonly Func<List<string>> _names;
    private readonly Action _edited;
    private IReadOnlyList<(string Name, string? Detail)> _known = [];

    /// <param name="names">Liste du preset.</param>
    /// <param name="edited">Appelé après chaque modification du preset.</param>
    public LinuxRemovalsViewModel(string title, Desktop.IssueSlot issue, Func<List<string>> names, Action edited)
    {
        Title = title;
        Issue = issue ?? throw new ArgumentNullException(nameof(issue));
        _names = names ?? throw new ArgumentNullException(nameof(names));
        _edited = edited ?? throw new ArgumentNullException(nameof(edited));
    }

    public string Title { get; }

    public Desktop.IssueSlot Issue { get; }

    public RowList<LinuxRemovalRow> Rows { get; } = [];

    /// <summary>Nom complet d'un nom saisi, celui que montre l'image.</summary>
    public Func<string, string> Normalize { get; init; } = n => n;

    private IEnumerable<string> Names => _names().Select(Normalize);

    private IEnumerable<string> Typed => LinuxText.Words(SearchText).Select(Normalize).Except(Names, StringComparer.Ordinal);

    /// <summary>Recherche, ou nom à ajouter.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    private string _searchText = string.Empty;

    /// <summary>Noms lus dans l'image ; vide sans image.</summary>
    public void Show(IReadOnlyList<(string Name, string? Detail)> known)
    {
        _known = known;
        Load();
    }

    public void Load()
    {
        var names = Names.ToList();
        var search = SearchText.Trim();
        Rows.ReplaceAll(
        [
            .. names.Except(_known.Select(k => k.Name), StringComparer.Ordinal).Select(n => (Name: n, Detail: (string?)null)).Concat(_known)
                .Where(k => search.Length == 0 || k.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || k.Detail?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true)
                .Select(k => new LinuxRemovalRow(k.Name, k.Detail, names.Contains(k.Name, StringComparer.Ordinal), OnChanged)),
        ]);
        AddCommand.NotifyCanExecuteChanged();
    }

    private bool CanAdd => Typed.Any();

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add()
    {
        _names().AddRange(Typed.ToList());
        SearchText = string.Empty;
        Load();
        _edited();
    }

    private void OnChanged(LinuxRemovalRow row, bool isRemoved)
    {
        _names().RemoveAll(n => Normalize(n) == row.Name);
        if (isRemoved)
        {
            _names().Add(row.Name);
        }

        AddCommand.NotifyCanExecuteChanged();
        _edited();
    }

    partial void OnSearchTextChanged(string value) => Load();
}
