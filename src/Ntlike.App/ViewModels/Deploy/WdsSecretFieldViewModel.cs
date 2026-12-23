using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Security;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Façon de garder un secret dans le preset.</summary>
public enum WdsSecretKind
{
    None,

    /// <summary>Chiffré dans le preset.</summary>
    Protected,

    /// <summary>Demandé au moment de s'en servir.</summary>
    Prompt,

    /// <summary>Lu dans une variable d'environnement.</summary>
    Environment,

    /// <summary>En clair dans le preset, par choix explicite.</summary>
    Plain,
}

/// <summary>
/// Mot de passe du preset. La saisie est convertie aussitôt ; une valeur enregistrée n'est jamais relue ni montrée.
/// </summary>
/// <remarks>Vue : <c>WdsSecretFieldView</c>.</remarks>
public sealed class WdsSecretFieldViewModel : ObservableObject
{
    private readonly ISecretProtector? _protector;
    private readonly Func<SecretValue?> _read;
    private readonly Action<SecretValue?> _write;
    private readonly Action _changed;
    private WdsSecretKind _kind;
    private string _input = string.Empty;
    private readonly TypedTexts _typed = new();

    public WdsSecretFieldViewModel(string label, IEnumerable<ISecretProtector> protectors, Func<SecretValue?> read, Action<SecretValue?> write, Action changed)
    {
        Label = label;
        _protector = (protectors ?? throw new ArgumentNullException(nameof(protectors))).FirstOrDefault(p => p.IsAvailable);
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        _kind = KindOf(read());
    }

    public string Label { get; }

    public IReadOnlyList<Choice<WdsSecretKind>> Kinds { get; } =
    [
        new(WdsSecretKind.None, "Aucun"),
        new(WdsSecretKind.Protected, "Chiffré"),
        new(WdsSecretKind.Prompt, "Demandé"),
        new(WdsSecretKind.Environment, "Variable d'environnement"),
        new(WdsSecretKind.Plain, "En clair"),
    ];

    /// <summary>
    /// « Chiffré », « En clair » et « Variable » n'écrivent qu'une fois la valeur saisie : le secret enregistré n'est pas perdu
    /// entre-temps. « Chiffré » chiffre aussitôt un secret enregistré en clair.
    /// </summary>
    public WdsSecretKind Kind
    {
        get => _kind;
        set
        {
            if (value == _kind)
            {
                return;
            }

            _kind = value;
            if (value is WdsSecretKind.None or WdsSecretKind.Prompt)
            {
                _input = string.Empty;
                Write(value == WdsSecretKind.None ? null : SecretValue.PromptAtBuild());
            }
            else if (_input.Length > 0 && value != WdsSecretKind.Environment)
            {
                WriteInput();
            }
            else if (value == WdsSecretKind.Protected && _read() is { Storage: SecretStorage.Plain, Data: { Length: > 0 } plain } && Protect(plain) is { } secret)
            {
                Write(secret);
            }

            Refresh();
        }
    }

    /// <summary>Saisie en cours ; vide quand le secret vient du preset.</summary>
    public string Input
    {
        get => _input;
        set
        {
            var text = value ?? string.Empty;
            if (text == _input)
            {
                return;
            }

            _input = text;
            if (_kind == WdsSecretKind.None)
            {
                _kind = WdsSecretKind.Protected;
            }

            WriteInput();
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
                Write(name.Length == 0 ? null : SecretValue.FromEnvironment(name));
                OnPropertyChanged();
            }
        }
    }

    private string StoredVariable => _read() is { Storage: SecretStorage.Environment } secret ? secret.Data ?? string.Empty : string.Empty;

    /// <summary>Champ de saisie. Sans chiffrement possible, il n'apparaît qu'après le choix de « En clair ».</summary>
    public bool IsTyped => _kind == WdsSecretKind.Plain || (_kind is WdsSecretKind.Protected or WdsSecretKind.None && _protector is not null);

    public bool IsVariable => _kind == WdsSecretKind.Environment;

    /// <summary>Un secret est enregistré et rien n'est saisi.</summary>
    public bool IsStored => _kind is WdsSecretKind.Protected or WdsSecretKind.Plain && _input.Length == 0 && KindOf(_read()) == _kind;

    /// <summary>Relit le preset et oublie la saisie.</summary>
    public void Reload()
    {
        _input = string.Empty;
        _kind = KindOf(_read());
        Refresh();
    }

    private static WdsSecretKind KindOf(SecretValue? secret) => secret is null || secret.IsEmpty
        ? WdsSecretKind.None
        : secret.Storage switch
        {
            SecretStorage.Protected => WdsSecretKind.Protected,
            SecretStorage.Prompt => WdsSecretKind.Prompt,
            SecretStorage.Environment => WdsSecretKind.Environment,
            _ => WdsSecretKind.Plain,
        };

    private void WriteInput()
    {
        if (_input.Length == 0)
        {
            Write(null);
        }
        else if (_kind == WdsSecretKind.Plain)
        {
            Write(SecretValue.FromPlain(_input));
        }
        else if (Protect(_input) is { } secret)
        {
            Write(secret);
        }
        else
        {
            // Jamais de repli en clair.
            _input = string.Empty;
            _kind = WdsSecretKind.Prompt;
            Write(SecretValue.PromptAtBuild());
        }
    }

    private SecretValue? Protect(string text)
    {
        try
        {
            return _protector is null ? null : SecretValue.FromProtected(_protector.Id, _protector.Protect(text));
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or PlatformNotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    private void Write(SecretValue? secret)
    {
        if (secret is null && _read() is null)
        {
            return;
        }

        _write(secret);
        _changed();
    }

    private void Refresh()
    {
        foreach (var property in new[] { nameof(Kind), nameof(Input), nameof(Variable), nameof(IsTyped), nameof(IsVariable), nameof(IsStored) })
        {
            OnPropertyChanged(property);
        }
    }
}
