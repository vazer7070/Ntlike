using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog;
using Ntlike.Core.Linux.Settings;

namespace Ntlike.App.ViewModels.Linux.Tuning;

/// <summary>Réglage du catalogue Linux, ou identifiant du preset qu'il ne connaît pas.</summary>
public sealed partial class LinuxSettingRow : ObservableObject
{
    private readonly Action<LinuxSettingRow, bool, string?> _choose;
    private readonly TypedTexts _typed = new();
    private readonly List<Choice<string>> _choices;
    private string? _searchKey;

    /// <param name="choose">Écrit dans le preset si le réglage est appliqué, et sa valeur, puis met la ligne à jour.</param>
    public LinuxSettingRow(string id, LinuxSetting? entry, Action<LinuxSettingRow, bool, string?> choose)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Entry = entry;
        _choose = choose ?? throw new ArgumentNullException(nameof(choose));
        _choices = entry?.Input?.Choices.Select(c => new Choice<string>(c.Value, c.Label)).ToList() ?? [];
    }

    public string Id { get; }

    public LinuxSetting? Entry { get; }

    public string Name => Entry?.Name ?? Id;

    public string Category => Entry?.Category ?? "Hors catalogue";

    public RiskLevel Risk => Entry?.Risk ?? RiskLevel.Caution;

    public string? Description => Entry?.Description ?? Entry?.Notes;

    /// <summary>Valeur à choisir dans une liste.</summary>
    public bool HasChoices => _choices.Count > 0;

    /// <summary>Valeur à saisir.</summary>
    public bool HasText => Entry?.Input is not null && !HasChoices;

    /// <summary>Valeurs du catalogue, et celle du preset si elle n'en fait pas partie.</summary>
    public IReadOnlyList<Choice<string>> Choices => Value is { Length: > 0 } value && HasChoices && _choices.TrueForAll(c => c.Value != value) ? [.. _choices, new(value, value)] : _choices;

    public string? Placeholder => Entry?.Input is { } input ? input.Default ?? input.Example : null;

    public string? Unit => Entry?.Input?.Unit;

    [ObservableProperty]
    private bool _isChosen;

    /// <summary>Case « Appliquer ».</summary>
    public bool IsApplied
    {
        get => IsChosen;
        set
        {
            if (value != IsChosen)
            {
                _choose(this, value, value ? Value : null);
            }
        }
    }

    /// <summary>Valeur du preset ; null = celle du catalogue.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text), nameof(Choices), nameof(SelectedChoice))]
    private string? _value;

    /// <summary>Valeur saisie ; la saisir applique le réglage.</summary>
    public string Text
    {
        get => _typed.Show(Value) ?? string.Empty;
        set
        {
            var text = _typed.Keep(value, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
            if (text != Value)
            {
                _choose(this, true, text);
            }
        }
    }

    /// <summary>Valeur choisie ; la choisir applique le réglage.</summary>
    public Choice<string>? SelectedChoice
    {
        get => Choices.FirstOrDefault(c => c.Value == (Value ?? Entry?.Input?.Default));
        set
        {
            // Null : la liste déroulante se vide quand la grille recycle une ligne ; ce n'est pas un choix de l'utilisateur.
            if (value is not null && value.Value != (Value ?? Entry?.Input?.Default))
            {
                _choose(this, true, value.Value);
            }
        }
    }

    /// <summary>Tri de la colonne « Valeur » : ce que la ligne montre, et non sa forme dans le preset.</summary>
    public NaturalText? ValueOrder => NaturalText.Of(HasChoices ? SelectedChoice?.Label : HasText ? Text : null);

    /// <summary>Le réglage vise la distribution de l'image.</summary>
    public bool Concerns { get; internal set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImageLabel))]
    private LinuxSettingReading _image;

    /// <summary>Le réglage a un effet dans cette image, ou il n'a pas été possible de le savoir.</summary>
    public bool IsRelevant => Concerns && Image.State != LinuxSettingState.Irrelevant;

    /// <summary>Le choix écrirait autre chose que ce que l'image contient. Ce que l'image ne montre pas n'est pas compté.</summary>
    internal bool ChangesImage => IsChosen && Image.State switch
    {
        LinuxSettingState.NotApplied => true,
        LinuxSettingState.Applied => Entry?.Input is { } input && Image.Value != (Value ?? input.Default),
        _ => false,
    };

    /// <summary>État dans l'image, ou valeur pour un réglage qui en a une.</summary>
    public string ImageLabel => Image.State switch
    {
        LinuxSettingState.Applied when Image.Value is { Length: > 0 } value => Choices.FirstOrDefault(c => c.Value == value)?.Label ?? value + (Unit is null ? string.Empty : " " + Unit),
        LinuxSettingState.Applied => "Déjà appliqué",
        LinuxSettingState.Irrelevant => "Sans objet",
        _ => string.Empty,
    };

    [ObservableProperty]
    private string? _warning;

    internal string SearchKey => _searchKey ??= ChecklistViewModel.Fold(string.Join(' ',
        new[] { Id, Name, Entry?.Description, Entry?.Notes, Category }
            .Concat(Entry?.Tags ?? [])
            .Concat(Entry?.Operations.SelectMany(o => new[] { o.Key, o.File, o.Path, o.Schema, o.Name, o.Property, o.Pointer }).Distinct(StringComparer.Ordinal) ?? [])
            .Where(s => !string.IsNullOrEmpty(s))));

    /// <summary>Remet la ligne d'accord avec le preset ; la seconde notification passe après le changement de sélection en cours de WPF.</summary>
    internal void RaiseChoice()
    {
        OnPropertyChanged(string.Empty);
        SynchronizationContext.Current?.Post(_ => OnPropertyChanged(nameof(SelectedChoice)), null);
    }

    partial void OnIsChosenChanged(bool value) => OnPropertyChanged(nameof(IsApplied));
}

/// <summary>Détail du réglage sélectionné.</summary>
/// <param name="CanExpand">Le réglage peut devenir des valeurs libres.</param>
public sealed record LinuxSettingDetails(LinuxSettingRow Row, IReadOnlyList<LinuxSettingEffect> Effects, bool CanExpand);
