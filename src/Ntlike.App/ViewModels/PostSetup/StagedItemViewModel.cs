using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.PostSetup;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.PostSetup;

/// <summary>
/// Élément d'une liste ordonnée par moment d'exécution (logiciel, script, commande de construction) : ligne de la liste et
/// panneau de détail.
/// </summary>
public abstract partial class StagedItemViewModel : ObservableObject
{
    private readonly Dictionary<string, TextFieldViewModel> _fields = new(StringComparer.Ordinal);
    private Action<StagedItemViewModel>? _edited;
    private Action<StagedItemViewModel>? _restaged;

    /// <summary>Premier élément de son moment : la liste écrit le nom du moment au-dessus de lui.</summary>
    [ObservableProperty]
    private bool _isFirstOfStage;

    /// <summary>Remarque sur le moment d'exécution.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Attention))]
    private FieldIssue? _stageIssue;

    /// <summary>Remarque sur l'élément entier.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Attention))]
    private FieldIssue? _itemIssue;

    /// <summary>Objet du preset.</summary>
    public abstract object Model { get; }

    public abstract string Name { get; }

    /// <summary>Nom affiché dans la liste.</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? "Sans nom" : Name.Trim();

    /// <summary>Seconde ligne : type et origine.</summary>
    public abstract string Summary { get; }

    /// <summary>Rang du moment d'exécution, dans l'ordre chronologique.</summary>
    public abstract int StageRank { get; }

    public abstract string StageLabel { get; }

    /// <summary>Moments possibles, dans l'ordre de leur rang.</summary>
    public abstract IReadOnlyList<string> StageLabels { get; }

    /// <summary>Nom donné au moment pour ce type d'élément : « Phase », « Moment » ou « Passe ».</summary>
    public abstract string StageCaption { get; }

    /// <summary>Ordre explicite du preset, dans le moment.</summary>
    public virtual int Order => 0;

    public abstract bool Enabled { get; set; }

    /// <summary>Faux si le preset ne sait pas désactiver l'élément : la liste n'affiche pas de case.</summary>
    public virtual bool CanDisable => true;

    /// <summary>Faux si la recherche de la liste masque l'élément.</summary>
    [ObservableProperty]
    private bool _isMatch = true;

    /// <summary>Remarque la plus grave de l'élément.</summary>
    public FieldIssue? Attention => FieldIssue.Worst(_fields.Values.Where(f => f.IsVisible).Select(f => f.Issue).Append(StageIssue).Append(ItemIssue));

    /// <summary>Nom JSON de la propriété qui porte le moment d'exécution.</summary>
    protected abstract string StageProperty { get; }

    /// <summary>Change le moment sans passer par la liste (réordonnancement).</summary>
    public abstract void SetStageRank(int rank);

    /// <summary>Efface l'ordre explicite : celui de la liste s'applique.</summary>
    public virtual void ClearOrder()
    {
    }

    /// <summary>Élément identique, à placer après celui-ci.</summary>
    public abstract StagedItemViewModel Duplicate();

    /// <summary>L'élément vient d'être sélectionné.</summary>
    public virtual void OnSelected()
    {
    }

    /// <summary>Remarques du dernier contrôle ; une seule par champ, la plus grave.</summary>
    public void SetIssues(IEnumerable<LocatedIssue> issues)
    {
        var byProperty = issues.ToLookup(i => _fields.ContainsKey(i.Property) || i.Property == StageProperty ? i.Property : string.Empty, i => i.Issue);
        foreach (var (property, field) in _fields)
        {
            field.SetChecked(Pick(byProperty[property]));
        }

        StageIssue = Pick(byProperty[StageProperty]);
        ItemIssue = Pick(byProperty[string.Empty]);
        OnPropertyChanged(nameof(Attention));
    }

    internal void Attach(Action<StagedItemViewModel> edited, Action<StagedItemViewModel> restaged)
    {
        _edited = edited;
        _restaged = restaged;
    }

    protected TextFieldViewModel Field(string property, TextFieldViewModel field)
    {
        _fields.Add(property, field);
        return field;
    }

    /// <summary>À appeler après chaque modification du preset.</summary>
    protected void OnEdited()
    {
        Refresh();
        _edited?.Invoke(this);
    }

    /// <summary>Moment changé dans le panneau de détail : la liste déplace l'élément.</summary>
    protected void OnRestaged()
    {
        Refresh();
        _restaged?.Invoke(this);
    }

    /// <summary>Met à jour ce qui se déduit du preset.</summary>
    protected internal virtual void Refresh()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(StageLabel));
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(Attention));
    }

    /// <summary>
    /// Validation et préparation signalent parfois le même défaut : la formulation de la validation (codes NTL-POST-1xx) est
    /// préférée.
    /// </summary>
    private static FieldIssue? Pick(IEnumerable<ValidationIssue> issues) =>
        issues.OrderByDescending(i => i.Severity).ThenByDescending(i => i.Code, StringComparer.Ordinal).Select(FieldIssue.From).FirstOrDefault();
}

/// <summary>Élément que NTLike exécute lui-même : son délai et la suite donnée à un échec se règlent.</summary>
public interface IExecutedItem
{
    bool ContinueOnError { get; set; }

    TextFieldViewModel Timeout { get; }
}
