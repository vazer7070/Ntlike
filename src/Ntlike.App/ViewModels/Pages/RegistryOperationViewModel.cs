using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>
/// Opération de registre personnalisée en cours d'édition. Chaque saisie est écrite aussitôt dans l'opération du preset, sous
/// sa forme normalisée (racine courte, nombre sans espaces…) ; le texte affiché reste celui que l'utilisateur tape.
/// </summary>
public sealed partial class RegistryOperationViewModel : ObservableObject
{
    private const string PlainSecretRemark = "Cette donnée semble secrète : elle est enregistrée en clair dans le preset, puis dans l'image.";

    private readonly Action<RegistryOperationViewModel> _edited;
    private string _key;
    private string _valueName;
    private string _data;
    private string _comment;

    /// <param name="operation">Opération du preset.</param>
    /// <param name="edited">Appelé après chaque modification.</param>
    public RegistryOperationViewModel(RegistryOperation operation, Action<RegistryOperationViewModel> edited)
    {
        Operation = operation ?? throw new ArgumentNullException(nameof(operation));
        _edited = edited ?? throw new ArgumentNullException(nameof(edited));
        _key = operation.Key ?? string.Empty;
        _valueName = operation.Name ?? string.Empty;
        _data = operation.Data ?? string.Empty;
        _comment = operation.Comment ?? string.Empty;
        _preview = RegistryOperationPreview.Create(operation);
    }

    /// <summary>Actions proposées.</summary>
    public static IReadOnlyList<Choice<RegistryOperationKind>> Kinds { get; } =
        Choices.ForEnum<RegistryOperationKind>(RegistryOperationPreview.ActionLabel);

    /// <summary>Types de valeur proposés.</summary>
    public static IReadOnlyList<Choice<RegistryValueType>> Types { get; } = Choices.ForEnum<RegistryValueType>(type => type switch
    {
        RegistryValueType.String => "REG_SZ (texte)",
        RegistryValueType.ExpandString => "REG_EXPAND_SZ (variables)",
        RegistryValueType.MultiString => "REG_MULTI_SZ (liste)",
        RegistryValueType.DWord => "REG_DWORD (32 bits)",
        RegistryValueType.QWord => "REG_QWORD (64 bits)",
        RegistryValueType.Binary => "REG_BINARY (octets)",
        RegistryValueType.None => "REG_NONE (sans type)",
        _ => RegistryValueEncoder.TypeLabel(type),
    });

    /// <summary>Opération du preset.</summary>
    public RegistryOperation Operation { get; }

    /// <summary>Actions proposées (pour la liste déroulante).</summary>
    public IReadOnlyList<Choice<RegistryOperationKind>> KindChoices => Kinds;

    /// <summary>Types proposés (pour la liste déroulante).</summary>
    public IReadOnlyList<Choice<RegistryValueType>> TypeChoices => Types;

    /// <summary>Aperçu de l'opération et de sa destination dans l'image.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Severity), nameof(Problem), nameof(IsValid))]
    private RegistryOperationPreview _preview;

    /// <summary>Erreur sur la clé, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Severity), nameof(Problem), nameof(IsValid))]
    private string? _keyError;

    /// <summary>Erreur sur la donnée, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Severity), nameof(Problem), nameof(IsValid))]
    private string? _dataError;

    public Choice<RegistryOperationKind>? SelectedKind
    {
        get => Kinds.FirstOrDefault(k => k.Value == Operation.Kind);
        set
        {
            if (value is null || value.Value == Operation.Kind)
            {
                return;
            }

            Operation.Kind = value.Value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasValueName));
            OnPropertyChanged(nameof(HasData));
            _edited(this);
        }
    }

    public Choice<RegistryValueType>? SelectedType
    {
        get => Types.FirstOrDefault(t => t.Value == Operation.Type);
        set
        {
            if (value is null || value.Value == Operation.Type)
            {
                return;
            }

            Operation.Type = value.Value;
            Operation.Data = CleanData(value.Value, _data);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsMultiLine));
            OnPropertyChanged(nameof(DataHint));
            OnPropertyChanged(nameof(DataExample));
            _edited(this);
        }
    }

    /// <summary>Clé telle que saisie ; <see cref="NormalizeKey"/> la remplace par sa forme courte en quittant le champ.</summary>
    public string Key
    {
        get => _key;
        set
        {
            if (SetProperty(ref _key, value ?? string.Empty))
            {
                Operation.Key = OfflineRegistryTranslator.NormalizeKey(_key) ?? _key.Trim();
                _edited(this);
            }
        }
    }

    /// <summary>Nom de la valeur ; vide pour la valeur par défaut de la clé.</summary>
    public string ValueName
    {
        get => _valueName;
        set
        {
            if (SetProperty(ref _valueName, value ?? string.Empty))
            {
                Operation.Name = _valueName.Length == 0 ? null : _valueName;
                _edited(this);
            }
        }
    }

    public string Data
    {
        get => _data;
        set
        {
            if (SetProperty(ref _data, value ?? string.Empty))
            {
                Operation.Data = CleanData(Operation.Type, _data);
                _edited(this);
            }
        }
    }

    public string Comment
    {
        get => _comment;
        set
        {
            if (SetProperty(ref _comment, value ?? string.Empty))
            {
                Operation.Comment = string.IsNullOrWhiteSpace(_comment) ? null : _comment.Trim();
                _edited(this);
            }
        }
    }

    public bool OnlyIfKeyExists
    {
        get => Operation.OnlyIfKeyExists;
        set
        {
            if (Operation.OnlyIfKeyExists != value)
            {
                Operation.OnlyIfKeyExists = value;
                OnPropertyChanged();
                _edited(this);
            }
        }
    }

    /// <summary>L'action porte sur une valeur nommée.</summary>
    public bool HasValueName => Operation.Kind is RegistryOperationKind.SetValue or RegistryOperationKind.DeleteValue;

    /// <summary>L'action écrit une donnée typée.</summary>
    public bool HasData => Operation.Kind == RegistryOperationKind.SetValue;

    /// <summary>La donnée s'écrit sur plusieurs lignes.</summary>
    public bool IsMultiLine => Operation.Type == RegistryValueType.MultiString;

    /// <summary>Forme attendue de la donnée (infobulle).</summary>
    public string DataHint => Operation.Type switch
    {
        RegistryValueType.String => "Texte, sans guillemets.",
        RegistryValueType.ExpandString => "Texte avec des variables d'environnement, remplacées à la lecture (%SystemRoot%, %ProgramFiles%…).",
        RegistryValueType.MultiString => "Liste de textes : un élément par ligne.",
        RegistryValueType.DWord => "Nombre décimal (0 à 4294967295) ou hexadécimal (0x…).",
        RegistryValueType.QWord => "Nombre décimal ou hexadécimal (0x…, 16 chiffres au plus).",
        _ => "Octets en hexadécimal : 01,ff,00 ou 01ff00 (texte « hex:… » d'un fichier .reg accepté).",
    };

    /// <summary>Exemple affiché dans le champ vide.</summary>
    public string DataExample => Operation.Type switch
    {
        RegistryValueType.String => "texte",
        RegistryValueType.ExpandString => @"ex. %SystemRoot%\Web",
        RegistryValueType.MultiString => "un élément par ligne",
        RegistryValueType.DWord or RegistryValueType.QWord => "ex. 1 ou 0x1f",
        _ => "ex. 01,ff,00",
    };

    public bool IsValid => KeyError is null && DataError is null;

    /// <summary>Gravité affichée dans la liste.</summary>
    public IssueSeverity Severity => !IsValid ? IssueSeverity.Error
        : Preview.IsRefused ? IssueSeverity.Info
        : Preview.HidesData ? IssueSeverity.Warning
        : Preview.Severity;

    /// <summary>Erreur ou remarque à afficher dans la liste, ou null.</summary>
    public string? Problem => KeyError ?? DataError ?? Remark;

    /// <summary>Remarque qui ne bloque pas la construction (clé à surveiller, secret en clair), ou null.</summary>
    public string? Remark => !IsValid ? null : Preview.HidesData ? PlainSecretRemark : Preview.Message;

    /// <summary>Remplace la clé saisie par sa forme normalisée (<c>HKEY_LOCAL_MACHINE</c> ou <c>HKLM:</c> deviennent <c>HKLM</c>).</summary>
    public void NormalizeKey()
    {
        if (_key != Operation.Key)
        {
            SetProperty(ref _key, Operation.Key, nameof(Key));
        }
    }

    /// <summary>Recalcule l'aperçu et les messages d'erreur.</summary>
    /// <param name="issues">Problèmes signalés par la validation du preset pour cette opération.</param>
    internal void Refresh(IReadOnlyCollection<ValidationIssue> issues)
    {
        Preview = RegistryOperationPreview.Create(Operation);
        KeyError = FindKeyError(issues);
        DataError = FindDataError(issues);
        OnPropertyChanged(nameof(Remark));
    }

    private string? FindKeyError(IReadOnlyCollection<ValidationIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(Operation.Key))
        {
            return @"Indiquez la clé, par exemple HKLM\SOFTWARE\Contoso.";
        }

        return !Preview.Translation.IsSupported || (Operation.Kind == RegistryOperationKind.DeleteKey && Preview.IsRefused)
            ? WithoutKey(Preview.Message)
            : ErrorAt(issues, ".key");
    }

    private string? FindDataError(IReadOnlyCollection<ValidationIssue> issues)
    {
        if (!HasData)
        {
            return null;
        }

        if (Operation.Type is RegistryValueType.DWord or RegistryValueType.QWord && string.IsNullOrWhiteSpace(Operation.Data))
        {
            return "Indiquez un nombre, décimal ou hexadécimal (0x…).";
        }

        // La clé est vérifiée à part : seule la donnée est jugée ici.
        var problem = RegistryValueEncoder.Validate(OfflineRegistryTranslator.WithKey(Operation, "HKLM"));
        return problem is null ? ErrorAt(issues, ".data") : $"Donnée invalide. {DataHint}";
    }

    /// <summary>Raison d'un refus sans le rappel de la clé (« Clé de registre « … » refusée : »), inutile à côté du champ.</summary>
    private static string? WithoutKey(string? message)
    {
        const string marker = " refusée : ";
        var index = message?.IndexOf(marker, StringComparison.Ordinal) ?? -1;
        if (index < 0 || !message!.StartsWith("Clé de registre", StringComparison.Ordinal))
        {
            return message;
        }

        var reason = message[(index + marker.Length)..];
        return reason.Length == 0 ? message : char.ToUpperInvariant(reason[0]) + reason[1..];
    }

    private static string? ErrorAt(IEnumerable<ValidationIssue> issues, string pathSuffix) =>
        issues.FirstOrDefault(i => i.Severity == IssueSeverity.Error && i.Path?.EndsWith(pathSuffix, StringComparison.Ordinal) == true)?.Message;

    /// <summary>Donnée écrite dans le preset : espaces inutiles et préfixes copiés d'un fichier .reg retirés.</summary>
    private static string? CleanData(RegistryValueType type, string text)
    {
        var clean = text;
        switch (type)
        {
            case RegistryValueType.DWord:
            case RegistryValueType.QWord:
                clean = text.Trim();
                if (clean.StartsWith("dword:", StringComparison.OrdinalIgnoreCase))
                {
                    clean = "0x" + clean["dword:".Length..].Trim();
                }

                break;
            case RegistryValueType.Binary:
            case RegistryValueType.None:
                clean = string.Concat(text.Where(c => !char.IsWhiteSpace(c) && c != '\\'));
                var colon = clean.IndexOf(':', StringComparison.Ordinal);
                if (colon > 0 && clean.StartsWith("hex", StringComparison.OrdinalIgnoreCase))
                {
                    clean = clean[(colon + 1)..];
                }

                break;
            case RegistryValueType.MultiString:
                clean = text.ReplaceLineEndings("\n").TrimEnd('\n');
                break;
        }

        return clean.Length == 0 ? null : clean;
    }
}
