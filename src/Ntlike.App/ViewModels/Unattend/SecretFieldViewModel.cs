using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Security;

namespace Ntlike.App.ViewModels.Unattend;

/// <summary>Façon de conserver un mot de passe.</summary>
public enum SecretKind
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
/// Mot de passe du preset. La saisie est convertie aussitôt en <see cref="SecretValue"/> ; un mot de passe enregistré n'est
/// jamais relu ni affiché.
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Unattend.SecretFieldView</c>.</remarks>
public sealed partial class SecretFieldViewModel : ObservableObject
{
    private readonly SecretStore _store;
    private readonly Func<SecretValue?> _read;
    private readonly Action<SecretValue?> _write;
    private readonly Action _changed;
    private SecretKind _kind;
    private string _password = string.Empty;
    private readonly TypedTexts _typed = new();

    [ObservableProperty]
    private FieldIssue? _issue;

    [ObservableProperty]
    private bool _isVisible = true;

    /// <param name="changed">Appelé après chaque modification du preset.</param>
    public SecretFieldViewModel(string label, SecretStore store, Func<SecretValue?> read, Action<SecretValue?> write, Action changed)
    {
        Label = label;
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        Kinds =
        [
            new(SecretKind.None, "Aucun"),
            .. store.CanProtect || KindOf(read()) == SecretKind.Protected ? [new Choice<SecretKind>(SecretKind.Protected, "Chiffré")] : Array.Empty<Choice<SecretKind>>(),
            new(SecretKind.Prompt, "Demandé à la construction"),
            new(SecretKind.Environment, "Variable d'environnement"),
            new(SecretKind.Plain, "En clair"),
        ];
        _kind = KindOf(read());
    }

    public string Label { get; }

    public IReadOnlyList<Choice<SecretKind>> Kinds { get; }

    /// <summary>
    /// Façon de conserver. « Chiffré », « En clair » et « Variable » ne changent le preset qu'une fois la valeur saisie : le
    /// mot de passe déjà enregistré n'est pas perdu entre-temps. « Chiffré » chiffre aussitôt un mot de passe enregistré en clair.
    /// </summary>
    public SecretKind Kind
    {
        get => _kind;
        set
        {
            if (!SetProperty(ref _kind, value))
            {
                return;
            }

            switch (value)
            {
                case SecretKind.None:
                    _password = string.Empty;
                    Store(null);
                    break;

                case SecretKind.Prompt:
                    _password = string.Empty;
                    Store(SecretValue.PromptAtBuild());
                    break;

                case SecretKind.Protected or SecretKind.Plain when _password.Length > 0:
                    StorePassword();
                    break;

                case SecretKind.Protected when _read() is { Storage: SecretStorage.Plain, Data: { Length: > 0 } plain } && _store.Protect(plain) is { } secret:
                    Store(secret);
                    break;
            }

            RefreshState();
        }
    }

    /// <summary>Saisie en cours ; vide quand un mot de passe est déjà enregistré.</summary>
    public string Password
    {
        get => _password;
        set
        {
            var text = value ?? string.Empty;
            if (!SetProperty(ref _password, text))
            {
                return;
            }

            if (_kind == SecretKind.None && text.Length > 0)
            {
                _kind = SecretKind.Protected;
            }

            StorePassword();
            RefreshState();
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

    /// <summary>Champ de saisie du mot de passe. Sans chiffrement disponible, il n'apparaît qu'après le choix de « En clair ».</summary>
    public bool ShowPassword => _kind is SecretKind.Protected or SecretKind.Plain || (_kind == SecretKind.None && _store.CanProtect);

    public bool ShowVariable => _kind == SecretKind.Environment;

    /// <summary>Un mot de passe enregistré reste en place tant que rien n'est saisi.</summary>
    public bool IsStored => _kind is SecretKind.Protected or SecretKind.Plain && _password.Length == 0 && KindOf(_read()) == _kind;

    /// <summary>Relit le preset et oublie la saisie.</summary>
    public void Reload()
    {
        _password = string.Empty;
        _kind = KindOf(_read());
        Issue = null;
        RefreshState();
    }

    private static SecretKind KindOf(SecretValue? secret) => secret is null || secret.IsEmpty
        ? SecretKind.None
        : secret.Storage switch
        {
            SecretStorage.Protected => SecretKind.Protected,
            SecretStorage.Environment => SecretKind.Environment,
            SecretStorage.Prompt => SecretKind.Prompt,
            _ => SecretKind.Plain,
        };

    private void StorePassword()
    {
        if (_password.Length == 0)
        {
            Store(null);
        }
        else if (_kind == SecretKind.Plain)
        {
            Store(SecretValue.FromPlain(_password));
        }
        else if (_store.Protect(_password) is { } secret)
        {
            Store(secret);
        }
        else
        {
            // Chiffrement en échec : jamais de repli en clair.
            _kind = SecretKind.Prompt;
            _password = string.Empty;
            Store(SecretValue.PromptAtBuild());
        }
    }

    private void Store(SecretValue? secret)
    {
        if (secret is null && _read() is null)
        {
            return;
        }

        Issue = null;
        _write(secret);
        _changed();
    }

    private void RefreshState()
    {
        OnPropertyChanged(nameof(Kind));
        OnPropertyChanged(nameof(Password));
        OnPropertyChanged(nameof(Variable));
        OnPropertyChanged(nameof(ShowPassword));
        OnPropertyChanged(nameof(ShowVariable));
        OnPropertyChanged(nameof(IsStored));
    }
}
