using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Shared;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Ce que le preset fait d'un élément de l'image.</summary>
public enum RowChoice
{
    None,
    Added,
    Removed,

    /// <summary>Un motif <c>!</c> le conserve.</summary>
    Kept,

    /// <summary>À la fois ajouté et retiré.</summary>
    Conflict,
}

/// <summary>Modification demandée depuis la liste.</summary>
public enum RowAction
{
    Add,
    Remove,

    /// <summary>Laisse l'élément comme il est.</summary>
    Reset,
}

/// <summary>
/// Ligne d'une liste qui réunit le contenu de l'image montée et le catalogue (pilote, fonctionnalité, capacité), ou groupe de ces
/// lignes. L'état affiché vient du preset ; cocher une case demande la modification à la page.
/// </summary>
public sealed partial class ContentRow : ObservableObject
{
    private string? _searchKey;

    /// <param name="names">Noms reconnus par les motifs du preset ; le premier est celui qui est écrit.</param>
    public ContentRow(IReadOnlyList<string> names, string name)
    {
        ArgumentNullException.ThrowIfNull(names);
        Names = names;
        Name = name;
    }

    internal IReadOnlyList<string> Names { get; }

    public string Id => Names[0];

    /// <summary>Vide pour un groupe, qui n'a pas d'étoile.</summary>
    public string? FavoriteId => IsGroup ? null : Id;

    /// <summary>Nom affiché.</summary>
    public string Name { get; }

    /// <summary>Nom technique, s'il n'est pas déjà affiché.</summary>
    public string? Caption { get; init; }

    /// <summary>Classe, catégorie ou langue.</summary>
    public string? Group { get; init; }

    /// <summary>État dans l'image (« Présente », « Désactivée »…), ou état habituel sans image.</summary>
    public string? State { get; init; }

    /// <summary>Présent ou activé dans l'image.</summary>
    public bool IsPresent { get; init; }

    public string? Provider { get; init; }

    public string? Version { get; init; }

    /// <summary>Ordre de la colonne : les nombres comme des nombres.</summary>
    public NaturalText? VersionOrder => NaturalText.Of(Version);

    /// <summary>Nom publié d'un pilote tiers (<c>oem12.inf</c>).</summary>
    public string? PublishedName { get; init; }

    /// <summary>Ordre de la colonne : les nombres comme des nombres.</summary>
    public NaturalText? PublishedOrder => NaturalText.Of(PublishedName);

    public long? SizeBytes { get; init; }

    public string? Description { get; init; }

    /// <summary>Mots-clés supplémentaires pour la recherche.</summary>
    internal IReadOnlyList<string?> Keywords { get; init; } = [];

    /// <summary>Objet d'origine (information lue dans l'image, entrée du catalogue).</summary>
    internal object? Tag { get; init; }

    /// <summary>Risque du retrait, à signaler même si rien n'est coché ; null sinon.</summary>
    internal string? Risk { get; init; }

    /// <summary>Vrai si le preset demande ce retrait, mais qu'une fonction protégée ou le niveau l'écarte.</summary>
    internal bool IsOverruled { get; set; }

    internal ContentListViewModel? Owner { get; set; }

    /// <summary>Provenance des fichiers à ajouter, ou null.</summary>
    [ObservableProperty]
    private string? _origin;

    /// <summary>Reçoit la ligne choisie par défaut.</summary>
    internal Action<ContentRow>? DefaultChosen { get; init; }

    private bool _isDefault;

    /// <summary>Choix unique de la liste (langue par défaut) ; la page l'écrit.</summary>
    public bool IsDefault
    {
        get => _isDefault;
        set
        {
            if (value && !_isDefault)
            {
                DefaultChosen?.Invoke(this);
            }

            OnPropertyChanged();
        }
    }

    internal void ShowDefault(bool value) => SetProperty(ref _isDefault, value, nameof(IsDefault));

    // ----- Groupe -----

    public bool IsGroup { get; internal init; }

    /// <summary>Lignes affichées du groupe.</summary>
    internal IReadOnlyList<ContentRow> Children { get; set; } = [];

    /// <summary>Nombre de lignes affichées du groupe, ou null.</summary>
    public int? Count => IsGroup ? Children.Count : null;

    /// <summary>La ligne est présentée sous son groupe.</summary>
    [ObservableProperty]
    private bool _isNested;

    public bool IsExpanded
    {
        get => IsGroup && Owner?.IsExpanded(this) == true;
        set => Owner?.SetExpanded(this, value);
    }

    // ----- Choix du preset -----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAdded), nameof(IsRemoved))]
    private RowChoice _choice;

    /// <summary>« À retirer », « Conservé »…</summary>
    [ObservableProperty]
    private string? _choiceText;

    /// <summary>Précision sur le choix (motif du preset), ou null.</summary>
    [ObservableProperty]
    private string? _choiceDetail;

    /// <summary>Problème ou risque, ou null.</summary>
    [ObservableProperty]
    private string? _warning;

    /// <summary>À ajouter ; null pour un groupe dont une partie seulement est cochée.</summary>
    public bool? IsAdded
    {
        get => IsGroup ? Combine(r => r.IsAdded == true) : Choice is RowChoice.Added or RowChoice.Conflict;
        set => Toggle(IsAdded, value, RowAction.Add);
    }

    /// <summary>À retirer ; null pour un groupe dont une partie seulement est cochée.</summary>
    public bool? IsRemoved
    {
        get => IsGroup ? Combine(r => r.IsRemoved == true) : Choice is RowChoice.Removed or RowChoice.Conflict;
        set => Toggle(IsRemoved, value, RowAction.Remove);
    }

    /// <summary>Taille du groupe ou de l'élément.</summary>
    public long? TotalSize => IsGroup ? Children.Sum(c => c.SizeBytes ?? 0) is > 0 and var total ? total : null : SizeBytes;

    public string? SizeText => TotalSize is { } size ? IntegrationText.Size(size) : null;

    public string ToolTip => string.Join(
        Environment.NewLine,
        new[] { Name, Caption, PublishedName, Version, Description }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase));

    internal string SearchKey => _searchKey ??= ChecklistViewModel.Fold(
        string.Join(' ', Names.Concat([Name, Caption, Group, Provider, Version, PublishedName, Description]).Concat(Keywords).Where(s => !string.IsNullOrEmpty(s))));

    /// <summary>Le contenu du groupe a changé.</summary>
    internal void RefreshGroup()
    {
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(TotalSize));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(IsAdded));
        OnPropertyChanged(nameof(IsRemoved));
        OnPropertyChanged(nameof(IsExpanded));
    }

    private bool? Combine(Func<ContentRow, bool> isChecked)
    {
        var count = Children.Count(isChecked);
        return count == 0 ? false : count == Children.Count ? true : null;
    }

    private void Toggle(bool? current, bool? value, RowAction action)
    {
        if (current != value || current is null)
        {
            // Décocher l'un des deux choix contraires garde l'autre.
            Owner?.Toggle(this, current != true ? action
                : Choice != RowChoice.Conflict ? RowAction.Reset
                : action == RowAction.Add ? RowAction.Remove : RowAction.Add);
        }

        // Le preset décide : la case reprend son état s'il n'a pas changé.
        OnPropertyChanged(nameof(IsAdded));
        OnPropertyChanged(nameof(IsRemoved));
    }
}
