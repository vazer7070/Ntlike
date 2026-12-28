using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Remove;

/// <summary>Fonctions protégées du preset (<c>components.protect</c>) : une case par fonction du catalogue.</summary>
public sealed partial class ProtectionListViewModel : ObservableObject
{
    private readonly Func<Preset> _preset;
    private readonly Action _changed;
    private IReadOnlyList<ProtectionRow> _all;

    internal ProtectionListViewModel(Func<Preset> preset, Action changed)
    {
        _preset = preset;
        _changed = changed;
        _all = ProtectionCatalog.Default.Entries.Select(f => new ProtectionRow(this, f)).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        Rows.ReplaceAll(_all);
    }

    public BulkCollection<ProtectionRow> Rows { get; } = [];

    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>« 3 fonctions protégées, 12 éléments conservés ».</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>Lignes sélectionnées, fournies par la vue.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleSelectionCommand))]
    private IReadOnlyList<ProtectionRow> _selection = [];

    private bool HasSelection() => Selection.Count > 0;

    /// <summary>Espace : protège la sélection, ou cesse de la protéger.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ToggleSelection() => Set(Selection, !Selection[0].IsProtected);

    internal void Set(ProtectionRow row, bool value) => Set(Selection.Contains(row) ? Selection : [row], value);

    /// <summary>Fonctions protégées en tête, à l'ouverture de la page ou d'un preset.</summary>
    internal void Arrange()
    {
        _all = _all.OrderByDescending(r => r.IsProtected).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        ApplySearch();
    }

    /// <summary>Aligne les lignes sur le preset.</summary>
    internal void Refresh(RemovalOutcome outcome)
    {
        var own = Protected.Where(id => id is not null).Select(id => id.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var kept = outcome.Removals.Kept.ToLookup(k => k.Function.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var row in _all)
        {
            // Une fonction entraînée par une autre est protégée sans être cochée.
            var needing = own.Contains(row.Id) ? null : _all.FirstOrDefault(r => own.Contains(r.Id) && Requires(r.Id, row.Id, []))?.Name;
            row.Update(own.Contains(row.Id), needing, kept[row.Id].Select(k => k.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        }

        var count = outcome.Removals.Kept.DistinctBy(k => (k.List, k.Name.ToUpperInvariant())).Count();
        Summary = RemoveText.Count(_all.Count(r => r.IsProtected), "fonction protégée", "fonctions protégées")
            + (count == 0 ? string.Empty : ", " + RemoveText.Count(count, "élément conservé", "éléments conservés"));
    }

    /// <summary>Vrai si une fonction en demande une autre, directement ou non.</summary>
    private static bool Requires(string id, string other, HashSet<string> seen) =>
        seen.Add(id) && ProtectionCatalog.Default.Find(id) is { } function
        && function.Requires.Exists(r => string.Equals(r, other, StringComparison.OrdinalIgnoreCase) || Requires(r, other, seen));

    private List<string> Protected => _preset().Components.Protect;

    private void Set(IReadOnlyList<ProtectionRow> rows, bool value)
    {
        foreach (var row in rows.Where(r => r.IsProtected != value))
        {
            Protected.RemoveAll(id => string.Equals(id?.Trim(), row.Id, StringComparison.OrdinalIgnoreCase));
            if (value)
            {
                Protected.Add(row.Id);
            }
        }

        _changed();
    }

    partial void OnSearchTextChanged(string value) => ApplySearch();

    private void ApplySearch()
    {
        var terms = ChecklistViewModel.Fold(SearchText).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Rows.ReplaceAll(_all.Where(r => terms.All(t => r.SearchKey.Contains(t, StringComparison.Ordinal))));
    }
}

/// <summary>Fonction de Windows à protéger.</summary>
public sealed partial class ProtectionRow : ObservableObject
{
    private readonly ProtectionListViewModel _owner;
    private readonly ProtectedFunction _function;
    private IReadOnlyList<ProtectedContent>? _contents;
    private bool _isProtected;

    internal ProtectionRow(ProtectionListViewModel owner, ProtectedFunction function)
    {
        _owner = owner;
        _function = function;
        SearchKey = ChecklistViewModel.Fold(string.Join(' ', RemovalLists.All.SelectMany(function.Of).Prepend(function.Description ?? string.Empty).Prepend(function.Name)));
    }

    public string Id => _function.Id;

    public string Name => _function.Name;

    public string? Description => _function.Description;

    public string? Category => _function.Category;

    public bool IsProtected
    {
        get => _isProtected;
        set
        {
            if (value != _isProtected)
            {
                _owner.Set(this, value);
            }

            OnPropertyChanged();
        }
    }

    /// <summary>Ce que les retraits du preset laissent en place pour elle, ou la fonction qui l'entraîne.</summary>
    [ObservableProperty]
    private string? _effect;

    /// <summary>Tout ce qui est conservé pour elle.</summary>
    [ObservableProperty]
    private string? _effectDetail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Contents))]
    private bool _isExpanded;

    /// <summary>Ce qu'il lui faut, par type, à l'ouverture du détail.</summary>
    public IReadOnlyList<ProtectedContent> Contents => IsExpanded ? _contents ??= Describe() : _contents ?? [];

    internal string SearchKey { get; }

    internal void Update(bool isProtected, string? needing, IReadOnlyList<string> kept)
    {
        if (_isProtected != isProtected)
        {
            _isProtected = isProtected;
            OnPropertyChanged(nameof(IsProtected));
        }

        Effect = kept.Count > 0 ? $"Conservé : {string.Join(", ", kept)}" : needing is null ? null : $"Nécessaire à : {needing}";
        EffectDetail = kept.Count > 0 ? string.Join(Environment.NewLine, kept) : null;
    }

    private List<ProtectedContent> Describe()
    {
        var contents = new List<ProtectedContent>();
        if (_function.Requires.Count > 0)
        {
            contents.Add(new ProtectedContent("Fonctions", string.Join(", ", _function.Requires.Select(id => ProtectionCatalog.Default.Find(id)?.Name ?? id)), null));
        }

        foreach (var (key, label, items) in new (string, string, IReadOnlyList<string>)[]
        {
            ("appx", "Applications", _function.Appx),
            ("systemApps", "Applications système", _function.SystemApps),
            ("capabilities", "Capacités", _function.Capabilities),
            ("features", "Fonctionnalités", _function.Features),
            ("packages", "Paquets", _function.Packages),
            ("paths", "Fichiers", _function.Paths),
            ("folders", "Dossiers", _function.Folders),
            ("tasks", "Tâches", _function.Tasks),
            ("services", "Services", _function.Services),
            ("inboxDrivers", "Pilotes", _function.InboxDrivers),
            ("registry", "Registre", _function.Registry),
        })
        {
            if (items.Count > 0)
            {
                contents.Add(new ProtectedContent(label, string.Join(", ", items), _function.Sources.GetValueOrDefault(key)));
            }
        }

        if (_function.ComponentStore)
        {
            contents.Add(new ProtectedContent("Magasin", @"Windows\WinSxS entier", _function.Sources.GetValueOrDefault("componentStore")));
        }

        return contents;
    }
}

/// <summary>Éléments d'un type nécessaires à une fonction.</summary>
/// <param name="Source">Origine de cette connaissance, ou null.</param>
public sealed record ProtectedContent(string Type, string Items, string? Source);
