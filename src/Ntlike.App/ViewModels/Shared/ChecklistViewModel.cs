using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.Core.Catalog;

namespace Ntlike.App.ViewModels.Shared;

/// <summary>Élément d'une liste à cocher (entrée de catalogue, application de l'image, service...).</summary>
public sealed partial class ChecklistItem : ObservableObject
{
    private string? _searchKey;

    public ChecklistItem(string id, string name)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Name = string.IsNullOrWhiteSpace(name) ? id : name;
    }

    /// <summary>Identifiant (id de catalogue, nom de paquet...), utilisé pour écrire dans le preset.</summary>
    public string Id { get; }

    /// <summary>Nom affiché.</summary>
    public string Name { get; }

    public string? Description { get; init; }

    /// <summary>Catégorie (filtre et colonne).</summary>
    public string? Category { get; init; }

    public RiskLevel Risk { get; init; } = RiskLevel.Safe;

    /// <summary>Remarques techniques affichées dans l'infobulle.</summary>
    public string? Notes { get; init; }

    /// <summary>Texte secondaire (nom complet du paquet, état, version...).</summary>
    public string? Detail { get; init; }

    /// <summary>Objet d'origine (entrée de catalogue, information lue dans l'image...).</summary>
    public object? Tag { get; init; }

    /// <summary>Mots-clés supplémentaires pour la recherche.</summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];

    [ObservableProperty]
    private bool _isChecked;

    /// <summary>Faux si l'élément ne s'applique pas (absent de l'image, build non concernée...) : affiché grisé.</summary>
    [ObservableProperty]
    private bool _isAvailable = true;

    /// <summary>Raison de l'indisponibilité, ou remarque d'état (affichée en clair).</summary>
    [ObservableProperty]
    private string? _statusNote;

    /// <summary>Infobulle : description, puis remarques.</summary>
    public string? ToolTip =>
        string.Join(Environment.NewLine + Environment.NewLine,
            new[] { Description, Notes, StatusNote }.Where(s => !string.IsNullOrWhiteSpace(s))) is { Length: > 0 } text
            ? text
            : null;

    internal ChecklistViewModel? Owner { get; set; }

    internal string SearchKey => _searchKey ??= ChecklistViewModel.Fold(
        string.Join(' ', new[] { Id, Name, Description, Category, Detail }.Concat(Keywords).Where(s => !string.IsNullOrEmpty(s))));

    partial void OnIsCheckedChanged(bool value) => Owner?.OnItemCheckedChanged(this, value);

    partial void OnStatusNoteChanged(string? value) => OnPropertyChanged(nameof(ToolTip));
}

/// <summary>Changement d'état d'un élément coché par l'utilisateur.</summary>
public sealed class ChecklistItemChangedEventArgs(ChecklistItem item, bool isChecked) : EventArgs
{
    public ChecklistItem Item { get; } = item;

    public bool IsChecked { get; } = isChecked;
}

/// <summary>
/// Liste à cocher filtrable (recherche insensible à la casse et aux accents, catégorie, éléments cochés seulement),
/// avec confirmation des éléments risqués. Les pages remplissent la liste avec <see cref="SetItems"/> (sans événement),
/// puis réagissent à <see cref="ItemChanged"/> pour écrire dans le preset.
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Shared.ChecklistView</c>. Elle doit recevoir une hauteur bornée (ligne <c>*</c>).</remarks>
public sealed partial class ChecklistViewModel : ObservableObject
{
    /// <summary>Entrée du filtre de catégorie qui affiche tout.</summary>
    public const string AllCategories = "Toutes les catégories";

    private readonly List<ChecklistItem> _all = new();
    private readonly Func<IReadOnlyList<ChecklistItem>, bool>? _confirm;
    private int _suppressEvents;

    /// <param name="confirm">
    /// Confirmation demandée quand l'utilisateur coche des éléments dont le risque atteint <see cref="ConfirmThreshold"/>
    /// (ex. <c>items =&gt; dialogs.Confirm(..., isDanger: true)</c>) ; refus = les éléments restent décochés.
    /// </param>
    public ChecklistViewModel(Func<IReadOnlyList<ChecklistItem>, bool>? confirm = null)
    {
        _confirm = confirm;
        Categories.Add(AllCategories);
    }

    /// <summary>Niveau de risque à partir duquel la confirmation est demandée.</summary>
    public RiskLevel ConfirmThreshold { get; init; } = RiskLevel.Risky;

    /// <summary>Libellé de la colonne « Détail » (vide = colonne masquée).</summary>
    public string? DetailHeader { get; init; }

    /// <summary>Texte affiché quand aucun élément n'est chargé.</summary>
    public string EmptyText { get; init; } = "Aucun élément à afficher.";

    /// <summary>Éléments visibles (après filtres).</summary>
    public ObservableCollection<ChecklistItem> Items { get; } = new();

    /// <summary>Tous les éléments.</summary>
    public IReadOnlyList<ChecklistItem> AllItems => _all;

    /// <summary>Catégories présentes, précédées de <see cref="AllCategories"/>.</summary>
    public ObservableCollection<string> Categories { get; } = new();

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _selectedCategory = AllCategories;

    [ObservableProperty]
    private bool _showCheckedOnly;

    [ObservableProperty]
    private bool _hideUnavailable;

    [ObservableProperty]
    private ChecklistItem? _selectedItem;

    /// <summary>Déclenché quand l'utilisateur coche ou décoche un élément (pas lors de <see cref="SetItems"/> ni <see cref="SetChecked"/>).</summary>
    public event EventHandler<ChecklistItemChangedEventArgs>? ItemChanged;

    public int TotalCount => _all.Count;

    public int CheckedCount => _all.Count(i => i.IsChecked);

    public int VisibleCount => Items.Count;

    public bool HasCategories => Categories.Count > 2;

    /// <summary>Résumé affiché sous la liste.</summary>
    public string Summary =>
        TotalCount == 0
            ? EmptyText
            : $"{CheckedCount} sélectionné(s) sur {TotalCount}" + (VisibleCount != TotalCount ? $" — {VisibleCount} affiché(s)" : string.Empty);

    /// <summary>Remplace les éléments (aucun événement <see cref="ItemChanged"/>).</summary>
    public void SetItems(IEnumerable<ChecklistItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        foreach (var item in _all)
        {
            item.Owner = null;
        }

        _all.Clear();
        _all.AddRange(items);
        foreach (var item in _all)
        {
            item.Owner = this;
        }

        var selected = SelectedCategory;
        Categories.Clear();
        Categories.Add(AllCategories);
        foreach (var category in _all.Select(i => i.Category).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.CurrentCultureIgnoreCase)
                     .Order(StringComparer.CurrentCultureIgnoreCase))
        {
            Categories.Add(category!);
        }

        SelectedCategory = Categories.Contains(selected) ? selected : AllCategories;
        Refilter();
        OnPropertyChanged(nameof(HasCategories));
    }

    /// <summary>Coche les éléments qui satisfont le prédicat et décoche les autres, sans événement (chargement depuis le preset).</summary>
    public void SetChecked(Func<ChecklistItem, bool> isChecked)
    {
        ArgumentNullException.ThrowIfNull(isChecked);
        _suppressEvents++;
        try
        {
            foreach (var item in _all)
            {
                item.IsChecked = isChecked(item);
            }
        }
        finally
        {
            _suppressEvents--;
        }

        if (ShowCheckedOnly)
        {
            Refilter();
        }

        RaiseCounts();
    }

    /// <summary>Recherche un élément par identifiant (insensible à la casse).</summary>
    public ChecklistItem? Find(string id) => _all.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));

    [RelayCommand]
    private void CheckVisible() => SetCheckedByUser(Items.Where(i => i.IsAvailable && !i.IsChecked).ToList(), true);

    [RelayCommand]
    private void UncheckVisible() => SetCheckedByUser(Items.Where(i => i.IsChecked).ToList(), false);

    [RelayCommand]
    private void ClearFilters()
    {
        SearchText = string.Empty;
        SelectedCategory = AllCategories;
        ShowCheckedOnly = false;
        HideUnavailable = false;
    }

    partial void OnSearchTextChanged(string value) => Refilter();

    partial void OnSelectedCategoryChanged(string value) => Refilter();

    partial void OnShowCheckedOnlyChanged(bool value) => Refilter();

    partial void OnHideUnavailableChanged(bool value) => Refilter();

    internal void OnItemCheckedChanged(ChecklistItem item, bool isChecked)
    {
        if (_suppressEvents > 0)
        {
            return;
        }

        if (isChecked && item.Risk >= ConfirmThreshold && _confirm is not null && !_confirm([item]))
        {
            _suppressEvents++;
            try
            {
                item.IsChecked = false;
            }
            finally
            {
                _suppressEvents--;
            }

            return;
        }

        ItemChanged?.Invoke(this, new ChecklistItemChangedEventArgs(item, isChecked));
        RaiseCounts();
    }

    private void SetCheckedByUser(IReadOnlyList<ChecklistItem> items, bool isChecked)
    {
        if (items.Count == 0)
        {
            return;
        }

        var accepted = items;
        if (isChecked && _confirm is not null)
        {
            var risky = items.Where(i => i.Risk >= ConfirmThreshold).ToList();
            if (risky.Count > 0 && !_confirm(risky))
            {
                accepted = items.Where(i => i.Risk < ConfirmThreshold).ToList();
            }
        }

        _suppressEvents++;
        try
        {
            foreach (var item in accepted)
            {
                item.IsChecked = isChecked;
            }
        }
        finally
        {
            _suppressEvents--;
        }

        foreach (var item in accepted)
        {
            ItemChanged?.Invoke(this, new ChecklistItemChangedEventArgs(item, isChecked));
        }

        if (ShowCheckedOnly)
        {
            Refilter();
        }

        RaiseCounts();
    }

    private void Refilter()
    {
        var terms = Fold(SearchText).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var category = SelectedCategory;
        var visible = _all.Where(i =>
                (category == AllCategories || string.Equals(i.Category, category, StringComparison.CurrentCultureIgnoreCase)) &&
                (!ShowCheckedOnly || i.IsChecked) &&
                (!HideUnavailable || i.IsAvailable) &&
                terms.All(t => i.SearchKey.Contains(t, StringComparison.Ordinal)))
            .ToList();

        if (!visible.SequenceEqual(Items))
        {
            Items.Clear();
            foreach (var item in visible)
            {
                Items.Add(item);
            }
        }

        RaiseCounts();
    }

    private void RaiseCounts()
    {
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(CheckedCount));
        OnPropertyChanged(nameof(VisibleCount));
        OnPropertyChanged(nameof(Summary));
    }

    /// <summary>Minuscules sans accents (recherche « parametres » = « Paramètres »), indépendante de la culture.</summary>
    internal static string Fold(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            builder.Append(char.ToLowerInvariant(c) switch
            {
                'à' or 'â' or 'ä' or 'á' or 'ã' or 'å' => "a",
                'ç' => "c",
                'é' or 'è' or 'ê' or 'ë' => "e",
                'î' or 'ï' or 'í' or 'ì' => "i",
                'ô' or 'ö' or 'ó' or 'ò' or 'õ' => "o",
                'ù' or 'û' or 'ü' or 'ú' => "u",
                'ÿ' or 'ý' => "y",
                'œ' => "oe",
                'æ' => "ae",
                '\t' or '\r' or '\n' => " ",
                var lower => lower.ToString(),
            });
        }

        return builder.ToString();
    }
}
