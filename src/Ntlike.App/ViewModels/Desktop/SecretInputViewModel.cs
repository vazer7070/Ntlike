using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Security;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Façon de conserver un mot de passe ou une clé.</summary>
public enum SecretKeeping
{
    None,

    /// <summary>Chiffré dans le preset.</summary>
    Protected,

    /// <summary>Demandé à chaque construction.</summary>
    Prompt,

    /// <summary>Lu dans une variable d'environnement.</summary>
    Environment,

    /// <summary>En clair dans le preset, par choix explicite.</summary>
    Plain,
}

/// <summary>
/// Secret du preset : la saisie devient aussitôt un <see cref="SecretValue"/> ; un secret enregistré n'est jamais relu ni affiché.
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Desktop.SecretInputView</c>.</remarks>
public sealed partial class SecretInputViewModel : ObservableObject
{
    private readonly SecretStore _store;
    private readonly Func<SecretValue?> _read;
    private readonly Action<SecretValue?> _write;
    private readonly Action _changed;
    private SecretKeeping _keeping;
    private string _text = string.Empty;
    private readonly TypedTexts _typed = new();

    [ObservableProperty]
    private string _label;

    [ObservableProperty]
    private bool _isVisible = true;

    [ObservableProperty]
    private FieldIssue? _issue;

    /// <param name="changed">Appelé après chaque modification du preset.</param>
    public SecretInputViewModel(string label, SecretStore store, Func<SecretValue?> read, Action<SecretValue?> write, Action changed)
    {
        _label = label;
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        _keeping = KeepingOf(read());
        Keepings =
        [
            new(SecretKeeping.None, "Aucun"),
            .. store.CanProtect || _keeping == SecretKeeping.Protected ? [new Choice<SecretKeeping>(SecretKeeping.Protected, "Chiffré")] : Array.Empty<Choice<SecretKeeping>>(),
            new(SecretKeeping.Prompt, "Demandé à la construction"),
            new(SecretKeeping.Environment, "Variable d'environnement"),
            new(SecretKeeping.Plain, "En clair"),
        ];
    }

    public IReadOnlyList<Choice<SecretKeeping>> Keepings { get; }

    /// <summary>
    /// Façon de conserver. « Chiffré », « En clair » et « Variable » n'écrivent le preset qu'une fois la valeur saisie : le secret
    /// déjà enregistré n'est pas perdu entre-temps. « Chiffré » chiffre aussitôt un secret enregistré en clair.
    /// </summary>
    public SecretKeeping Keeping
    {
        get => _keeping;
        set
        {
            if (_keeping == value)
            {
                return;
            }

            _keeping = value;
            if (value is SecretKeeping.None or SecretKeeping.Prompt)
            {
                _text = string.Empty;
                Store(value == SecretKeeping.Prompt ? SecretValue.PromptAtBuild() : null);
            }
            else if (value != SecretKeeping.Environment && _text.Length > 0)
            {
                StoreText();
            }
            else if (value == SecretKeeping.Protected && _read() is { Storage: SecretStorage.Plain, Data: { Length: > 0 } plain } && _store.Protect(plain) is { } secret)
            {
                Store(secret);
            }

            Refresh();
        }
    }

    /// <summary>Saisie en cours ; vide quand un secret est déjà enregistré.</summary>
    public string Text
    {
        get => _text;
        set
        {
            var text = value ?? string.Empty;
            if (_text == text)
            {
                return;
            }

            _text = text;
            if (_keeping == SecretKeeping.None && text.Length > 0)
            {
                _keeping = SecretKeeping.Protected;
            }

            StoreText();
            Refresh();
        }
    }

    /// <summary>Nom de la variable d'environnement.</summary>
    public string Variable
    {
        get => _typed.Show(StoredVariable);
        set
        {
            var name = _typed.Keep(value, (value ?? string.Empty).Trim());
            if (name != StoredVariable)
            {
                Store(name.Length == 0 ? null : SecretValue.FromEnvironment(name));
                OnPropertyChanged();
            }
        }
    }

    private string StoredVariable => _read() is { Storage: SecretStorage.Environment } secret ? secret.Data ?? string.Empty : string.Empty;

    /// <summary>Sans chiffrement disponible, la saisie n'apparaît qu'après le choix de « En clair ».</summary>
    public bool ShowText => _keeping is SecretKeeping.Protected or SecretKeeping.Plain || (_keeping == SecretKeeping.None && _store.CanProtect);

    public bool ShowVariable => _keeping == SecretKeeping.Environment;

    /// <summary>Un secret enregistré reste en place tant que rien n'est saisi.</summary>
    public bool IsStored => _keeping is SecretKeeping.Protected or SecretKeeping.Plain && _text.Length == 0 && KeepingOf(_read()) == _keeping;

    private static SecretKeeping KeepingOf(SecretValue? secret) => secret is null || secret.IsEmpty ? SecretKeeping.None : secret.Storage switch
    {
        SecretStorage.Protected => SecretKeeping.Protected,
        SecretStorage.Environment => SecretKeeping.Environment,
        SecretStorage.Prompt => SecretKeeping.Prompt,
        _ => SecretKeeping.Plain,
    };

    private void StoreText()
    {
        if (_text.Length == 0)
        {
            Store(null);
        }
        else if (_keeping == SecretKeeping.Plain)
        {
            Store(SecretValue.FromPlain(_text));
        }
        else if (_store.Protect(_text) is { } secret)
        {
            Store(secret);
        }
        else
        {
            // Chiffrement en échec : jamais de repli en clair.
            _keeping = SecretKeeping.Prompt;
            _text = string.Empty;
            Store(SecretValue.PromptAtBuild());
        }
    }

    private void Store(SecretValue? secret)
    {
        if (secret is not null || _read() is not null)
        {
            _write(secret);
            _changed();
        }
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(Keeping));
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(Variable));
        OnPropertyChanged(nameof(ShowText));
        OnPropertyChanged(nameof(ShowVariable));
        OnPropertyChanged(nameof(IsStored));
    }
}
