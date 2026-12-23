using System.Security.Cryptography;
using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.PostSetup;

/// <summary>Origine d'un secret du preset.</summary>
public enum SecretMode
{
    None,

    /// <summary>Chiffré par Windows, pour ce compte ou cet ordinateur.</summary>
    Protected,

    /// <summary>Demandé à la construction.</summary>
    Prompt,

    /// <summary>Variable d'environnement de l'ordinateur de construction.</summary>
    Environment,

    /// <summary>En clair dans le preset, sur choix explicite.</summary>
    Plain,
}

/// <summary>
/// Secret du preset : la saisie est convertie aussitôt en <see cref="SecretValue"/>, et une valeur enregistrée n'est jamais relue.
/// Tant que rien n'est saisi pour l'origine choisie, le preset garde la valeur précédente.
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.PostSetup.SecretFieldView</c>.</remarks>
public sealed class SecretFieldViewModel : ObservableObject
{
    private readonly Func<SecretValue?> _read;
    private readonly Action<SecretValue?> _write;
    private readonly ISecretProtector? _protector;
    private readonly Action _changed;
    private SecretMode _mode;
    private string _password = string.Empty;
    private string _text = string.Empty;
    private FieldIssue? _error;

    public SecretFieldViewModel(string label, Func<SecretValue?> read, Action<SecretValue?> write, IEnumerable<ISecretProtector> protectors, Action changed)
    {
        Label = label;
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        _protector = protectors.FirstOrDefault(p => p.IsAvailable);
        Reload();
    }

    public string Label { get; }

    public string? ToolTip { get; init; }

    public IReadOnlyList<Choice<SecretMode>> Modes => Choices.ForEnum<SecretMode>(
        m => m switch
        {
            SecretMode.Protected => "Chiffré par Windows",
            SecretMode.Prompt => "Saisi à la construction",
            SecretMode.Environment => "Variable d'environnement",
            SecretMode.Plain => "En clair dans le preset",
            _ => "Aucun",
        },
        _protector is null && ModeOf(_read()) != SecretMode.Protected ? [SecretMode.Protected] : []);

    public SecretMode Mode
    {
        get => _mode;
        set
        {
            if (!SetProperty(ref _mode, value))
            {
                return;
            }

            _text = string.Empty;
            switch (value)
            {
                case SecretMode.None:
                    _password = string.Empty;
                    Write(null);
                    break;
                case SecretMode.Prompt:
                    Write(SecretValue.PromptAtBuild());
                    break;
                case SecretMode.Protected or SecretMode.Plain when _password.Length > 0:
                    WritePassword();
                    break;
                case SecretMode.Protected when _read() is { Storage: SecretStorage.Plain, Data: { Length: > 0 } plain }:
                    Protect(plain);
                    break;
            }

            Refresh();
        }
    }

    /// <summary>Saisie masquée ; vide après un rechargement, même si une valeur est enregistrée.</summary>
    public string Password
    {
        get => _password;
        set
        {
            if (SetProperty(ref _password, value ?? string.Empty))
            {
                WritePassword();
                Refresh();
            }
        }
    }

    /// <summary>Nom de la variable d'environnement, ou libellé de la question posée à la construction.</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value ?? string.Empty))
            {
                var text = _text.Trim();
                Write(Mode == SecretMode.Prompt ? SecretValue.PromptAtBuild(text.Length == 0 ? null : text)
                    : text.Length == 0 ? null
                    : SecretValue.FromEnvironment(text));
                Refresh();
            }
        }
    }

    public string TextPlaceholder => Mode == SecretMode.Prompt ? "Question posée" : "Nom de la variable";

    public bool ShowPassword => Mode is SecretMode.Protected or SecretMode.Plain;

    public bool ShowText => Mode is SecretMode.Prompt or SecretMode.Environment;

    /// <summary>Une valeur masquée est dans le preset, sans avoir été saisie ici.</summary>
    public bool IsStored => ShowPassword && _password.Length == 0 && ModeOf(_read()) == Mode;

    /// <summary>Ce qui manque pour l'origine choisie.</summary>
    public FieldIssue? Issue => _error ?? (Mode != SecretMode.None && ModeOf(_read()) != Mode ? new FieldIssue(IssueSeverity.Warning, "À indiquer.") : null);

    /// <summary>Relit le preset.</summary>
    public void Reload()
    {
        var secret = _read();
        _mode = ModeOf(secret);
        _password = string.Empty;
        _text = _mode is SecretMode.Prompt or SecretMode.Environment ? secret?.Data ?? string.Empty : string.Empty;
        _error = null;
        OnPropertyChanged(nameof(Modes));
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(Password));
        Refresh();
    }

    private static SecretMode ModeOf(SecretValue? secret) => secret is null || secret.IsEmpty
        ? SecretMode.None
        : secret.Storage switch
        {
            SecretStorage.Protected => SecretMode.Protected,
            SecretStorage.Prompt => SecretMode.Prompt,
            SecretStorage.Environment => SecretMode.Environment,
            _ => SecretMode.Plain,
        };

    private void WritePassword()
    {
        if (_password.Length == 0)
        {
            Write(null);
            return;
        }

        if (Mode == SecretMode.Plain)
        {
            Write(SecretValue.FromPlain(_password));
            return;
        }

        Protect(_password);
    }

    private void Protect(string text)
    {
        if (_protector is null)
        {
            _error = new FieldIssue(IssueSeverity.Error, "Chiffrement indisponible sur cet ordinateur.");
            return;
        }

        try
        {
            Write(SecretValue.FromProtected(_protector.Id, _protector.Protect(text)));
        }
        catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException or InvalidOperationException)
        {
            _error = new FieldIssue(IssueSeverity.Error, "Chiffrement impossible.", ex.Message);
        }
    }

    private void Write(SecretValue? secret)
    {
        _error = null;
        if (secret is null && _read() is null)
        {
            return;
        }

        _write(secret);
        _changed();
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(TextPlaceholder));
        OnPropertyChanged(nameof(ShowPassword));
        OnPropertyChanged(nameof(ShowText));
        OnPropertyChanged(nameof(IsStored));
        OnPropertyChanged(nameof(Issue));
    }
}
