using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Registry;

/// <summary>
/// Paramètre de la page « Paramètres système » : une valeur technique (langue, clavier, édition, durée…), choisie dans une liste ou
/// saisie librement, sa traduction en clair et les problèmes signalés.
/// </summary>
public sealed partial class ChoiceFieldViewModel : ObservableObject
{
    private readonly Action<string?> _write;
    private readonly Func<string, string?> _describe;
    private readonly Func<string, InternationalChoice?>? _suggest;
    private string _value = string.Empty;
    private bool _isChangingChoices;

    /// <param name="hint">Infobulle, ou null.</param>
    /// <param name="write">Écrit la valeur dans le preset (null si le champ est vide) ; appelé à chaque modification de l'utilisateur.</param>
    /// <param name="describe">Traduit une valeur en clair, ou null si elle est inconnue.</param>
    /// <param name="suggest">Propose une valeur à la place d'une saisie inconnue (facultatif).</param>
    internal ChoiceFieldViewModel(
        string label,
        string? hint,
        IReadOnlyList<InternationalChoice> choices,
        Action<string?> write,
        Func<string, string?> describe,
        Func<string, InternationalChoice?>? suggest = null)
    {
        Label = label;
        Hint = hint;
        _choices = choices;
        _write = write;
        _describe = describe;
        _suggest = suggest;
    }

    public string Label { get; }

    public string? Hint { get; }

    [ObservableProperty]
    private IReadOnlyList<InternationalChoice> _choices;

    /// <summary>Texte du champ. Le preset reçoit la valeur sans espaces autour, ou null si le champ est vide.</summary>
    public string Value
    {
        get => _value;
        set
        {
            if (!_isChangingChoices && SetProperty(ref _value, value ?? string.Empty))
            {
                Refresh();
                _write(string.IsNullOrWhiteSpace(_value) ? null : _value.Trim());
            }
        }
    }

    /// <summary>Traduction de la valeur, ou null.</summary>
    public string? Description => string.IsNullOrWhiteSpace(_value) ? null : _describe(_value.Trim());

    /// <summary>Valeur proposée à la place d'une saisie inconnue (ex. « Paris »), ou null.</summary>
    public InternationalChoice? Suggestion { get; private set; }

    /// <summary>Libellé du bouton qui adopte <see cref="Suggestion"/>, ou null.</summary>
    public string? SuggestionText => Suggestion is { } s ? $"Utiliser « {s.Value} » : {s.Label}" : null;

    /// <summary>Problèmes signalés, du plus grave au moins grave.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private IReadOnlyList<ValidationIssue> _messages = [];

    public bool HasError => Messages.Any(m => m.Severity == IssueSeverity.Error);

    /// <summary>Remplace la saisie par la valeur proposée.</summary>
    [RelayCommand]
    private void UseSuggestion()
    {
        if (Suggestion is { } suggestion)
        {
            Value = suggestion.Value;
        }
    }

    /// <summary>Affiche la valeur du preset sans la réécrire.</summary>
    internal void Load(string? value)
    {
        _value = value ?? string.Empty;
        OnPropertyChanged(nameof(Value));
        Refresh();
    }

    /// <summary>Remplace les valeurs proposées ; une liste déroulante modifiable efface alors son texte, qui n'est pas une saisie.</summary>
    internal void SetChoices(IReadOnlyList<InternationalChoice> choices)
    {
        if (choices.SequenceEqual(Choices))
        {
            return;
        }

        _isChangingChoices = true;
        try
        {
            Choices = choices;
        }
        finally
        {
            _isChangingChoices = false;
        }

        OnPropertyChanged(nameof(Value));
    }

    private void Refresh()
    {
        Suggestion = _suggest?.Invoke(_value);
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(Suggestion));
        OnPropertyChanged(nameof(SuggestionText));
    }
}
