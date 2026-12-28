using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Deploy;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Security;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>
/// Numéro d'un objet du serveur : liste du serveur (ou valeurs connues de FOG sans connexion), et saisie libre d'un nom de la liste
/// ou d'un numéro.
/// </summary>
/// <remarks>Vue : <c>FogIdFieldView</c>. La saisie est écrite à la sortie du champ, un choix dans la liste tout de suite.</remarks>
public sealed partial class FogIdFieldViewModel : ObservableObject
{
    private readonly Func<int?> _read;
    private readonly Action<int?> _write;
    private readonly Action _changed;
    private IReadOnlyList<FogNamed> _items = [];
    private bool _refreshing;

    /// <summary>Texte refusé, laissé dans le champ avec son erreur.</summary>
    private string? _refused;

    [ObservableProperty]
    private string? _error;

    public FogIdFieldViewModel(string placeholder, Func<int?> read, Action<int?> write, Action changed)
    {
        Placeholder = placeholder;
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
    }

    /// <summary>Valeur retenue quand le champ est vide.</summary>
    public string Placeholder { get; }

    /// <summary>Libellés proposés, uniques.</summary>
    public IReadOnlyList<string> Labels { get; private set; } = [];

    public int? Value => _read();

    /// <summary>Libellé choisi dans la liste ; null pour un numéro hors liste.</summary>
    public string? Selected
    {
        get => _read() is { } id ? LabelOf(id) : null;
        set
        {
            if (value is not null)
            {
                Text = value;
            }
        }
    }

    public string Text
    {
        get => _refused ?? (_read() is { } id ? LabelOf(id) ?? id.ToString(CultureInfo.InvariantCulture) : string.Empty);
        set
        {
            if (_refreshing)
            {
                return;
            }

            var text = (value ?? string.Empty).Trim();
            int? id = null;
            if (text.Length > 0)
            {
                var index = Labels.ToList().FindIndex(l => string.Equals(l, text, StringComparison.CurrentCultureIgnoreCase));
                if (index >= 0)
                {
                    id = _items[index].Id;
                }
                else if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0)
                {
                    id = number;
                }
                else
                {
                    _refused = text;
                    Error = "Numéro ou nom de la liste attendu.";
                    return;
                }
            }

            _refused = null;
            Error = null;
            if (id != _read())
            {
                _write(id);
                _changed();
            }

            Refresh();
        }
    }

    /// <summary>Remplace la liste ; la valeur du preset ne change pas.</summary>
    public void SetItems(IEnumerable<FogNamed> items)
    {
        _items = items.ToList();
        var names = _items.CountBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToDictionary(p => p.Key, p => p.Value, StringComparer.CurrentCultureIgnoreCase);
        _refreshing = true;
        Labels = _items.Select(i => names[i.Name] > 1 ? $"{i.Name} ({i.Id})" : i.Name).ToList();
        OnPropertyChanged(nameof(Labels));
        _refreshing = false;
        Refresh();
    }

    /// <summary>Relit le preset.</summary>
    public void Reload()
    {
        _refused = null;
        Error = null;
        Refresh();
    }

    private void Refresh()
    {
        // La liste modifiable de WPF vide son texte quand son choix disparaît : le texte est redonné après le choix.
        _refreshing = true;
        OnPropertyChanged(nameof(Selected));
        _refreshing = false;
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(Value));
    }

    private string? LabelOf(int id)
    {
        for (var i = 0; i < _items.Count; i++)
        {
            if (_items[i].Id == id)
            {
                return Labels[i];
            }
        }

        return null;
    }
}

/// <summary>Texte libre avec des propositions ; le texte vide affiche ce que FOG ou NTLike retiendra.</summary>
/// <remarks>Vue : <c>FogTextFieldView</c>.</remarks>
public sealed class FogTextFieldViewModel : ObservableObject
{
    private readonly Func<string?> _read;
    private readonly Action<string?> _write;
    private readonly Action _changed;
    private readonly TypedTexts _typed = new();

    public FogTextFieldViewModel(string placeholder, Func<string?> read, Action<string?> write, Action changed, IEnumerable<string>? suggestions = null)
    {
        Placeholder = placeholder;
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        Suggestions = [.. suggestions ?? []];
    }

    /// <summary>Ce qui est retenu quand le champ est vide.</summary>
    public string Placeholder
    {
        get;
        set => SetProperty(ref field, value);
    }

    public ObservableCollection<string> Suggestions { get; }

    public string Text
    {
        get => _typed.Show(_read() ?? string.Empty);
        set
        {
            var text = value ?? string.Empty;
            if (text != Text)
            {
                var before = _read();
                _write(text.Trim().Length == 0 ? null : text);
                _typed.Keep(text, _read());
                OnPropertyChanged();
                if (_read() != before)
                {
                    _changed();
                }
            }
        }
    }

    public void Suggest(IEnumerable<string> values)
    {
        var wanted = values.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!wanted.SequenceEqual(Suggestions, StringComparer.Ordinal))
        {
            Suggestions.Clear();
            wanted.ForEach(Suggestions.Add);
            OnPropertyChanged(nameof(Text));
        }
    }

    public void Reload() => OnPropertyChanged(nameof(Text));
}

/// <summary>Noms d'objets du serveur (groupes, snapins) : saisie libre, séparée par des points-virgules, et ajout depuis la liste du serveur.</summary>
/// <remarks>Vue : <c>FogNamesFieldView</c>.</remarks>
public sealed partial class FogNamesFieldViewModel : ObservableObject
{
    private readonly Func<List<string>> _list;
    private readonly Action _changed;
    private string? _pending;

    public FogNamesFieldViewModel(Func<List<string>> list, Action changed)
    {
        _list = list ?? throw new ArgumentNullException(nameof(list));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
    }

    /// <summary>Texte du champ vide.</summary>
    public string Placeholder { get; init; } = "Noms séparés par « ; »";

    /// <summary>Noms du serveur qui ne sont pas encore choisis.</summary>
    public ObservableCollection<string> Suggestions { get; } = [];

    private IReadOnlyList<string> Known { get; set; } = [];

    public bool HasSuggestions => Suggestions.Count > 0;

    /// <summary>Noms séparés par « ; ». Pendant la frappe, le texte reste tel quel ; seuls les noms sont écrits.</summary>
    public string Text
    {
        get => _pending ?? string.Join("; ", _list());
        set
        {
            var names = (value ?? string.Empty).Split([';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            _pending = value;
            var list = _list();
            if (!list.SequenceEqual(names, StringComparer.Ordinal))
            {
                list.Clear();
                list.AddRange(names);
                RefreshSuggestions();
                _changed();
            }
        }
    }

    /// <summary>Nom choisi dans la liste : il est ajouté, et la liste revient à vide.</summary>
    public string? Picked
    {
        get => null;
        set
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                Text = string.Join("; ", _list().Append(value));
                _pending = null;
                OnPropertyChanged(nameof(Text));
                OnPropertyChanged();
            }
        }
    }

    public IReadOnlyList<string> Names => _list();

    public void SetKnown(IEnumerable<string> names)
    {
        Known = names.ToList();
        RefreshSuggestions();
    }

    public void Reload()
    {
        _pending = null;
        RefreshSuggestions();
        OnPropertyChanged(nameof(Text));
    }

    private void RefreshSuggestions()
    {
        var wanted = Known.Except(_list(), StringComparer.OrdinalIgnoreCase).ToList();
        if (!wanted.SequenceEqual(Suggestions, StringComparer.Ordinal))
        {
            Suggestions.Clear();
            wanted.ForEach(Suggestions.Add);
            OnPropertyChanged(nameof(HasSuggestions));
        }
    }
}

/// <summary>Façon de garder un secret.</summary>
public enum FogSecretKind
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
/// Secret du preset : chiffré, demandé au moment de s'en servir, lu dans une variable, ou en clair par choix. La saisie est
/// convertie aussitôt ; un secret enregistré n'est jamais relu ni montré.
/// </summary>
/// <remarks>Vue : <c>FogSecretFieldView</c>.</remarks>
public sealed class FogSecretFieldViewModel : ObservableObject
{
    private readonly ISecretProtector? _protector;
    private readonly Func<SecretValue?> _read;
    private readonly Action<SecretValue?> _write;
    private readonly Action _changed;
    private FogSecretKind _kind;
    private string _input = string.Empty;
    private readonly TypedTexts _typed = new();

    public FogSecretFieldViewModel(string label, IEnumerable<ISecretProtector> protectors, Func<SecretValue?> read, Action<SecretValue?> write, Action changed)
    {
        Label = label;
        _protector = (protectors ?? throw new ArgumentNullException(nameof(protectors))).FirstOrDefault(p => p.IsAvailable);
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        _kind = KindOf(read());
    }

    public string Label { get; }

    public IReadOnlyList<Choice<FogSecretKind>> Kinds { get; } =
    [
        new(FogSecretKind.None, "Aucun"),
        new(FogSecretKind.Protected, "Chiffré"),
        new(FogSecretKind.Prompt, "Demandé"),
        new(FogSecretKind.Environment, "Variable d'environnement"),
        new(FogSecretKind.Plain, "En clair"),
    ];

    /// <summary>
    /// Façon de garder le secret. « Chiffré », « En clair » et « Variable » n'écrivent qu'une fois la valeur saisie : le secret
    /// enregistré n'est pas perdu entre-temps. « Chiffré » chiffre aussitôt un secret enregistré en clair.
    /// </summary>
    public FogSecretKind Kind
    {
        get => _kind;
        set
        {
            if (value == _kind)
            {
                return;
            }

            _kind = value;
            if (value is FogSecretKind.None or FogSecretKind.Prompt)
            {
                _input = string.Empty;
                Write(value == FogSecretKind.None ? null : SecretValue.PromptAtBuild());
            }
            else if (_input.Length > 0 && value != FogSecretKind.Environment)
            {
                WriteInput();
            }
            else if (value == FogSecretKind.Protected && _read() is { Storage: SecretStorage.Plain, Data: { Length: > 0 } plain } && Protect(plain) is { } secret)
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
            if (_kind == FogSecretKind.None)
            {
                _kind = FogSecretKind.Protected;
            }

            WriteInput();
            Refresh();
        }
    }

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
    public bool IsTyped => _kind is FogSecretKind.Protected or FogSecretKind.Plain || (_kind == FogSecretKind.None && _protector is not null);

    public bool IsVariable => _kind == FogSecretKind.Environment;

    /// <summary>Un secret est enregistré et rien n'est saisi.</summary>
    public bool IsStored => _kind is FogSecretKind.Protected or FogSecretKind.Plain && _input.Length == 0 && KindOf(_read()) == _kind;

    /// <summary>Relit le preset et oublie la saisie.</summary>
    public void Reload()
    {
        _input = string.Empty;
        _kind = KindOf(_read());
        Refresh();
    }

    private static FogSecretKind KindOf(SecretValue? secret) => secret is null || secret.IsEmpty
        ? FogSecretKind.None
        : secret.Storage switch
        {
            SecretStorage.Protected => FogSecretKind.Protected,
            SecretStorage.Prompt => FogSecretKind.Prompt,
            SecretStorage.Environment => FogSecretKind.Environment,
            _ => FogSecretKind.Plain,
        };

    private void WriteInput()
    {
        if (_input.Length == 0)
        {
            Write(null);
        }
        else if (_kind == FogSecretKind.Plain)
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
            _kind = FogSecretKind.Prompt;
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
