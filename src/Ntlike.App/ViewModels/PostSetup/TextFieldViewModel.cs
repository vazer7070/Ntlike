using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.PostSetup;

/// <summary>
/// Champ de texte d'une propriété du preset : écrite à chaque frappe, sauf si la saisie est illisible (l'erreur est alors
/// affichée et le preset garde sa valeur).
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.PostSetup.TextFieldView</c>.</remarks>
public sealed partial class TextFieldViewModel : ObservableObject
{
    private readonly Func<string?> _read;
    private readonly Func<string, string?> _write;
    private readonly Action _changed;
    private string _text;
    private FieldIssue? _error;
    private FieldIssue? _checked;

    [ObservableProperty]
    private bool _isVisible = true;

    [ObservableProperty]
    private string? _placeholder;

    [ObservableProperty]
    private string _label = string.Empty;

    /// <summary>Valeur proposée en un clic, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SuggestionText))]
    private string? _suggestion;

    /// <param name="read">Valeur actuelle, telle qu'elle s'écrit dans le champ.</param>
    /// <param name="write">Écrit la valeur ; renvoie un message si la saisie est illisible.</param>
    /// <param name="changed">Appelé après chaque modification du preset.</param>
    public TextFieldViewModel(string label, Func<string?> read, Func<string, string?> write, Action changed)
    {
        Label = label;
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        _text = read() ?? string.Empty;
    }

    public string? ToolTip { get; init; }

    /// <summary>Bouton à droite du champ (« Parcourir… », « Calculer »), ou null.</summary>
    public string? ActionText { get; init; }

    public IRelayCommand? ActionCommand { get; init; }

    public string Text
    {
        get => _text;
        set
        {
            var text = value ?? string.Empty;
            if (!SetProperty(ref _text, text))
            {
                return;
            }

            var before = _read();
            _error = _write(text) is { } message ? new FieldIssue(IssueSeverity.Error, message) : null;

            // La remarque portait sur la valeur précédente : le prochain contrôle dira si elle reste vraie.
            _checked = null;
            OnPropertyChanged(nameof(Issue));
            if (_read() != before || _error is not null)
            {
                _changed();
            }
        }
    }

    /// <summary>Saisie illisible, sinon remarque du moteur.</summary>
    public FieldIssue? Issue => _error ?? _checked;

    public string? SuggestionText => Suggestion is null ? null : $"Utiliser {Suggestion}";

    /// <summary>Remarque du dernier contrôle.</summary>
    public void SetChecked(FieldIssue? issue)
    {
        if (_checked != issue)
        {
            _checked = issue;
            OnPropertyChanged(nameof(Issue));
        }
    }

    /// <summary>Relit le preset (valeur modifiée ailleurs que dans ce champ).</summary>
    public void Reload()
    {
        _error = null;
        _text = _read() ?? string.Empty;
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(Issue));
    }

    [RelayCommand]
    private void UseSuggestion()
    {
        if (Suggestion is { } suggestion)
        {
            Text = suggestion;
        }
    }

    /// <summary>Champ de texte libre ; vide, la propriété vaut null.</summary>
    public static Func<string, string?> Free(Action<string?> set) => text =>
    {
        set(string.IsNullOrWhiteSpace(text) ? null : text.Trim());
        return null;
    };

    /// <summary>Nombre entier positif ou nul.</summary>
    public static Func<string, string?> Number(Action<int> set, int minimum = 0) => text =>
    {
        if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < minimum)
        {
            return minimum == 0 ? "Nombre entier attendu." : $"Nombre entier attendu, {minimum} au moins.";
        }

        set(value);
        return null;
    };
}
