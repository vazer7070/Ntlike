using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.PostSetup;

namespace Ntlike.App.ViewModels.Unattend;

/// <summary>Champ libre avec des valeurs proposées (langue, clavier, fuseau horaire, clé) et la traduction de la valeur saisie.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Unattend.SuggestedFieldView</c>.</remarks>
public sealed class SuggestedFieldViewModel : ObservableObject
{
    private readonly Func<string, string?> _describe;
    private readonly Func<string, InternationalChoice?>? _suggest;

    /// <param name="describe">Traduit une valeur en clair, ou null si elle est inconnue.</param>
    /// <param name="suggest">Propose une valeur à la place d'une saisie inconnue.</param>
    public SuggestedFieldViewModel(TextFieldViewModel field, IReadOnlyList<InternationalChoice> choices, Func<string, string?> describe, Func<string, InternationalChoice?>? suggest = null)
    {
        Field = field ?? throw new ArgumentNullException(nameof(field));
        Choices = choices ?? throw new ArgumentNullException(nameof(choices));
        _describe = describe ?? throw new ArgumentNullException(nameof(describe));
        _suggest = suggest;
        field.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TextFieldViewModel.Text))
            {
                Refresh();
            }
        };
        Refresh();
    }

    public TextFieldViewModel Field { get; }

    /// <summary>Valeurs proposées ; <see cref="Offer"/> les change.</summary>
    public IReadOnlyList<InternationalChoice> Choices { get; private set; }

    /// <summary>Valeur en clair, ou null.</summary>
    public string? Description => string.IsNullOrWhiteSpace(Field.Text) ? null : _describe(Field.Text.Trim());

    /// <summary>Propose d'autres valeurs. Une liste modifiable efface sa saisie quand sa source change : le champ la reprend.</summary>
    public void Offer(IReadOnlyList<InternationalChoice> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        if (!choices.SequenceEqual(Choices))
        {
            var text = Field.Text;
            Choices = choices;
            OnPropertyChanged(nameof(Choices));
            Field.Text = text;
        }
    }

    private void Refresh()
    {
        Field.Suggestion = _suggest?.Invoke(Field.Text)?.Value;
        OnPropertyChanged(nameof(Description));
    }
}
