using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Exchange;
using Ntlike.Core.Import;

namespace Ntlike.App.ViewModels.Exchange;

/// <summary>Contenu d'une fenêtre d'import, de comparaison, d'historique ou de copie.</summary>
public abstract class ExchangeWindowViewModel : ObservableObject
{
    public abstract string Title { get; }

    /// <summary>Fichier, dossier ou ordinateur montré ; null si le titre suffit.</summary>
    public virtual string? Source => null;

    /// <summary>L'utilisateur a validé.</summary>
    public bool IsAccepted { get; private set; }

    /// <summary>La fenêtre doit se fermer.</summary>
    public event EventHandler? CloseRequested;

    protected void Accept()
    {
        IsAccepted = true;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Nom entier, chemin dans le preset, et ce que le réglage fait.</summary>
    internal static string ToolTipOf(string name, string path) => SettingDescriptions.Find(path) is { } text ? $"{name}\n{path}\n{text}" : $"{name}\n{path}";

    /// <summary>Le texte cherché est dans le nom, le chemin ou une valeur, sans tenir compte des accents ni des majuscules.</summary>
    internal static bool Matches(string search, params string?[] texts) =>
        texts.Any(t => t is not null && CultureInfo.InvariantCulture.CompareInfo.IndexOf(t, search.Trim(), CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);
}

/// <summary>Réglage qui diffère entre deux presets.</summary>
public sealed class DifferenceRow(PresetDifference difference)
{
    public string Name => difference.Name;

    public string ToolTip { get; } = ExchangeWindowViewModel.ToolTipOf(difference.Name, difference.Path);

    public string Before => difference.Kind == PresetDifferenceKind.Reordered ? "autre ordre" : difference.BeforeText ?? string.Empty;

    public string After => difference.AfterText ?? string.Empty;

    internal bool Matches(string search) => ExchangeWindowViewModel.Matches(search, Name, difference.Path, Before, After);
}

/// <summary>Partie d'un preset et ses différences.</summary>
public sealed class DifferencePart(PresetPart part, IReadOnlyList<DifferenceRow> rows)
{
    public string Title => part.Title;

    public IReadOnlyList<DifferenceRow> Rows { get; } = rows;

    public int Count => Rows.Count;

    /// <summary>Parties et réglages dans l'ordre des pages.</summary>
    public static List<DifferencePart> From(IEnumerable<PresetDifference> differences) =>
        PresetNames.InPageOrder(differences, d => d.Path).GroupBy(d => d.Part).Select(g => new DifferencePart(g.Key, g.Select(d => new DifferenceRow(d)).ToList())).ToList();

    /// <summary>Partie réduite aux réglages trouvés ; tous si son titre l'est.</summary>
    internal DifferencePart Find(string search) => ExchangeWindowViewModel.Matches(search, Title) ? this : new DifferencePart(part, Rows.Where(r => r.Matches(search)).ToList());
}

/// <summary>Différences entre deux presets, partie par partie.</summary>
public sealed partial class DifferencesViewModel : ObservableObject
{
    private IReadOnlyList<DifferencePart> _all = [];

    /// <summary>Titre de la colonne de gauche.</summary>
    [ObservableProperty]
    private string _beforeTitle = "Avant";

    /// <summary>Titre de la colonne de droite.</summary>
    [ObservableProperty]
    private string _afterTitle = "Après";

    /// <summary>Nom, chemin ou valeur cherchés dans toutes les parties.</summary>
    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<DifferencePart> _parts = [];

    [ObservableProperty]
    private DifferencePart? _selectedPart;

    /// <summary>Les deux presets ont les mêmes réglages.</summary>
    public bool IsEmpty => _all.Count == 0;

    /// <summary>La recherche ne trouve rien.</summary>
    public bool IsNotFound => _all.Count > 0 && Parts.Count == 0;

    public void Show(IEnumerable<PresetDifference> differences)
    {
        _all = DifferencePart.From(differences);
        OnPropertyChanged(nameof(IsEmpty));
        Filter();
    }

    partial void OnSearchTextChanged(string value) => Filter();

    private void Filter()
    {
        var title = SelectedPart?.Title;
        Parts = string.IsNullOrWhiteSpace(SearchText) ? _all : _all.Select(p => p.Find(SearchText)).Where(p => p.Count > 0).ToList();
        SelectedPart = Parts.FirstOrDefault(p => p.Title == title) ?? Parts.FirstOrDefault();
        OnPropertyChanged(nameof(IsNotFound));
    }
}
