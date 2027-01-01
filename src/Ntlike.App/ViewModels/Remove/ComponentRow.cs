using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Inventory;

namespace Ntlike.App.ViewModels.Remove;

/// <summary>Page qui applique les choix faits sur ses lignes.</summary>
internal interface IComponentOwner
{
    /// <summary>Case d'une ligne cochée ou décochée par l'utilisateur.</summary>
    void Toggle(ComponentRow row);

    void Toggle(BundlePart part);

    IReadOnlyList<BundlePart> DescribeBundle(RemovalBundle bundle);

    /// <summary>« Conservé pour … » d'un élément d'un ensemble, ou null.</summary>
    string? NoteOf(BundleLine line);
}

/// <summary>Élément de la page « Composants » : ensemble, application, capacité, fonctionnalité ou paquet.</summary>
public sealed partial class ComponentRow : ObservableObject
{
    private readonly IComponentOwner _owner;
    private RemovalVerdict _verdict;
    private string? _searchKey;
    private IReadOnlyList<BundlePart>? _parts;

    internal ComponentRow(IComponentOwner owner, ComponentGroup group, string name, string identity, RemovalTarget target)
    {
        _owner = owner;
        Group = group;
        Name = string.IsNullOrWhiteSpace(name) ? identity : name;
        Identity = identity;
        Target = target;
    }

    public ComponentGroup Group { get; }

    public string Type => ComponentGroups.Label(Group);

    public string Name { get; }

    /// <summary>Nom technique, ou identifiant d'un ensemble.</summary>
    public string Identity { get; }

    /// <summary>Nom qui reste le même d'une image à l'autre : sans la version, avec la langue.</summary>
    public string FavoriteId => Group + ":" + (Group == ComponentGroup.SystemApp && ShellPart.Find(Identity) is { } shellPart ? shellPart.Pattern : Identity.Split('~') is { Length: >= 5 } parts ? $"{parts[0]}~{parts[3]}".TrimEnd('~') : Identity.Split('~')[0]);

    public string? Description { get; init; }

    public string? Notes { get; init; }

    /// <summary>Risque connu, ou null.</summary>
    public RiskLevel? Risk { get; init; }

    /// <summary>Faux pour une entrée du catalogue absente de l'image montée.</summary>
    public bool IsInImage { get; init; } = true;

    /// <summary>Paquet que DISM ne montre pas.</summary>
    public bool IsHidden { get; init; }

    /// <summary>État, version, ou catégorie d'un ensemble.</summary>
    public string? Status { get; init; }

    /// <summary>Noms complets couverts par la ligne.</summary>
    public IReadOnlyList<string> Identities { get; init; } = [];

    internal RemovalBundle? Bundle { get; init; }

    internal RemovalTarget Target { get; }

    public bool IsBundle => Bundle is not null;

    [ObservableProperty]
    private long? _size;

    /// <summary>Détail affiché sous la ligne.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Parts))]
    private bool _isExpanded;

    /// <summary>Contenu d'un ensemble, établi à l'ouverture du détail.</summary>
    public IReadOnlyList<BundlePart> Parts => IsExpanded && Bundle is not null ? _parts ??= _owner.DescribeBundle(Bundle) : _parts ?? [];

    public RemovalState State => _verdict.State;

    public bool IsKept => State == RemovalState.Kept;

    /// <summary>Vrai si le preset demande ce retrait, même quand une fonction protégée ou le niveau l'écarte.</summary>
    internal bool IsAsked => _verdict.IsAsked;

    /// <summary>Case « Retirer » : indéterminée si une partie seulement est retirée. Une écriture inverse le choix.</summary>
    public bool? IsRemoved
    {
        get => State switch
        {
            RemovalState.Removed => true,
            RemovalState.Partial => null,
            _ => false,
        };
        set
        {
            _owner.Toggle(this);
            OnPropertyChanged();
        }
    }

    /// <summary>« Conservé », ou ce qui retire la ligne quand ce n'est pas un choix fait sur elle (ensemble, motif).</summary>
    public string? Choice => ChoiceText(_verdict, Target);

    public string? ToolTip => IsInImage ? Description : "Absent de l'image";

    internal string SearchKey => _searchKey ??= ChecklistViewModel.Fold(
        string.Join(' ', new[] { Name, Identity, Description, Status }.Concat(Identities).Where(s => !string.IsNullOrEmpty(s))));

    internal void SetVerdict(RemovalVerdict verdict)
    {
        if (verdict != _verdict)
        {
            _verdict = verdict;
            OnPropertyChanged(nameof(State));
            OnPropertyChanged(nameof(IsRemoved));
            OnPropertyChanged(nameof(IsKept));
            OnPropertyChanged(nameof(Choice));
        }
    }

    /// <summary>Oublie le contenu établi d'un ensemble : le niveau en montre un autre.</summary>
    internal void ResetParts()
    {
        _parts = null;
        OnPropertyChanged(nameof(Parts));
    }

    internal void RefreshParts()
    {
        foreach (var part in _parts ?? [])
        {
            part.Refresh();
        }
    }

    internal static string? ChoiceText(RemovalVerdict verdict, RemovalTarget target) => verdict switch
    {
        { Reason: { } reason } => reason,
        { State: RemovalState.Kept } => "Conservé",
        { State: RemovalState.None or RemovalState.Partial } => null,
        { Bundle: { } bundle } => bundle,
        { Pattern: { } pattern } when !target.Patterns.Contains(pattern, StringComparer.OrdinalIgnoreCase) => pattern,
        _ => null,
    };
}

/// <summary>Élément d'un ensemble : décoché, il est conservé (<c>!</c>) même si l'ensemble est retiré.</summary>
public sealed class BundlePart : ObservableObject
{
    private readonly IComponentOwner _owner;
    private readonly BundleLine _line;

    internal BundlePart(IComponentOwner owner, BundleLine line)
    {
        _owner = owner;
        _line = line;
    }

    public string Type => _line.Type;

    public string Text => _line.Text;

    /// <summary>Faux pour ce qui ne se conserve pas séparément (registre, ensemble lié, service désactivé).</summary>
    public bool CanKeep => _line.List is not null;

    public bool IsIncluded
    {
        get => !_line.IsKept;
        set
        {
            _owner.Toggle(this);
            OnPropertyChanged();
        }
    }

    /// <summary>« Conservé pour … », ou null.</summary>
    public string? Note => _owner.NoteOf(_line);

    internal void Toggle() => _line.SetKept(IsIncluded);

    internal void Refresh()
    {
        OnPropertyChanged(nameof(IsIncluded));
        OnPropertyChanged(nameof(Note));
    }
}
