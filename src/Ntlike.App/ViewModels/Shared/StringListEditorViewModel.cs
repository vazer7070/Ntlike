using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Shared;

/// <summary>
/// Éditeur d'une liste de chaînes du preset (motifs à jokers, noms de paquets, identifiants...).
/// La liste est lue par un accesseur (le preset peut être remplacé) : appeler <see cref="Reload"/> après
/// <c>ProjectSession.PresetReplaced</c>. Chaque modification écrit aussitôt dans la liste du preset puis appelle
/// le rappel <c>changed</c> (en général <c>Session.MarkDirty</c>).
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Shared.StringListEditorView</c> (via <c>ViewLocator</c>).</remarks>
public partial class StringListEditorViewModel : ObservableObject
{
    private readonly Func<List<string>> _list;
    private readonly Action _changed;
    private readonly Func<string, string?>? _validate;

    /// <param name="list">Accesseur de la liste du preset (relu à chaque opération).</param>
    /// <param name="changed">Appelé après chaque modification (ex. <c>session.MarkDirty</c>).</param>
    /// <param name="validate">Validation d'une valeur : message d'erreur français, ou <c>null</c> si elle est valide.</param>
    /// <param name="ignoreCase">Doublons détectés sans tenir compte de la casse (par défaut).</param>
    public StringListEditorViewModel(Func<List<string>> list, Action changed, Func<string, string?>? validate = null, bool ignoreCase = true)
    {
        _list = list ?? throw new ArgumentNullException(nameof(list));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        _validate = validate;
        Comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        Reload();
    }

    /// <summary>Titre court affiché au-dessus de la liste (facultatif).</summary>
    public string? Header { get; init; }

    /// <summary>Aide affichée sous le champ de saisie (ex. « Jokers * et ? acceptés »).</summary>
    public string? Hint { get; init; }

    /// <summary>Texte affiché quand la liste est vide.</summary>
    public string EmptyText { get; init; } = "Aucun élément.";

    /// <summary>Comparateur utilisé pour détecter les doublons.</summary>
    public StringComparer Comparer { get; }

    /// <summary>Copie affichée de la liste du preset.</summary>
    public ObservableCollection<string> Items { get; } = new();

    /// <summary>Valeur en cours de saisie (plusieurs valeurs possibles, séparées par « ; » ou par ligne).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    private string _newItem = string.Empty;

    [ObservableProperty]
    private string? _selectedItem;

    /// <summary>Dernière erreur de saisie (null si aucune).</summary>
    [ObservableProperty]
    private string? _error;

    /// <summary>Déclenché après chaque modification de la liste.</summary>
    public event EventHandler? Changed;

    public int Count => Items.Count;

    /// <summary>Indique si la valeur est déjà présente (selon <see cref="Comparer"/>).</summary>
    public bool Contains(string value) => Items.Contains(value, Comparer);

    /// <summary>Relit la liste du preset (après remplacement du preset).</summary>
    public void Reload()
    {
        Items.Clear();
        foreach (var item in _list())
        {
            Items.Add(item);
        }

        Error = null;
        OnPropertyChanged(nameof(Count));
    }

    /// <summary>Ajoute des valeurs (espaces de début et de fin retirés, vides et doublons ignorés).</summary>
    /// <returns>Nombre de valeurs ajoutées. Les valeurs invalides sont ignorées et la première erreur est affichée.</returns>
    public int AddRange(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var list = _list();
        var added = 0;
        string? firstError = null;
        foreach (var raw in values)
        {
            var value = Normalize(raw);
            if (value.Length == 0 || list.Contains(value, Comparer))
            {
                continue;
            }

            var error = _validate?.Invoke(value);
            if (error is not null)
            {
                firstError ??= $"{value} : {error}";
                continue;
            }

            list.Add(value);
            Items.Add(value);
            added++;
        }

        Error = firstError;
        if (added > 0)
        {
            NotifyChanged();
        }

        return added;
    }

    /// <summary>Retire une valeur (comparaison selon <see cref="Comparer"/>).</summary>
    public bool RemoveValue(string value)
    {
        var list = _list();
        var removed = list.RemoveAll(v => Comparer.Equals(v, value)) > 0;
        var shown = Items.Where(v => Comparer.Equals(v, value)).ToList();
        foreach (var item in shown)
        {
            Items.Remove(item);
        }

        if (removed || shown.Count > 0)
        {
            NotifyChanged();
            return true;
        }

        return false;
    }

    /// <summary>Remplace tout le contenu de la liste.</summary>
    public void ReplaceAll(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var list = _list();
        list.Clear();
        Items.Clear();
        AddRange(values);
        NotifyChanged();
    }

    private bool CanAdd() => !string.IsNullOrWhiteSpace(NewItem);

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add()
    {
        var values = SplitLines(NewItem);
        var before = Count;
        AddRange(values);
        if (Error is null)
        {
            NewItem = string.Empty;
        }
        else if (Count > before)
        {
            // Une partie a été ajoutée : ne garder que ce qui reste à corriger.
            NewItem = string.Join("; ", values.Select(Normalize).Where(v => v.Length > 0 && !Contains(v)));
        }
    }

    [RelayCommand]
    private void Remove(string? item)
    {
        item ??= SelectedItem;
        if (item is not null)
        {
            RemoveValue(item);
        }
    }

    [RelayCommand]
    private void Clear()
    {
        if (Items.Count == 0 && _list().Count == 0)
        {
            return;
        }

        _list().Clear();
        Items.Clear();
        Error = null;
        NotifyChanged();
    }

    /// <summary>Découpe une saisie de plusieurs valeurs (séparées par « ; » ou par ligne, ex. copier-coller d'une liste).</summary>
    public static IReadOnlyList<string> SplitLines(string? text) =>
        string.IsNullOrEmpty(text)
            ? []
            : text.Split(['\r', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Validation standard d'un motif à jokers : refuse les caractères de contrôle et les guillemets.</summary>
    public static string? ValidatePattern(string value)
    {
        if (value.Any(char.IsControl))
        {
            return "caractère de contrôle interdit.";
        }

        if (value.Contains('"'))
        {
            return "les guillemets ne sont pas autorisés.";
        }

        return Wildcard.HasWildcards(value) && value.Trim('*', '?').Length == 0
            ? "un motif composé uniquement de jokers sélectionnerait tout."
            : null;
    }

    protected virtual string Normalize(string? value) => (value ?? string.Empty).Trim();

    private void NotifyChanged()
    {
        OnPropertyChanged(nameof(Count));
        _changed();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
