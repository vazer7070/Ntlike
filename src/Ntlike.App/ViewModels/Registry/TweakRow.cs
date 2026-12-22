using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog;
using Ntlike.Core.Registry;

namespace Ntlike.App.ViewModels.Registry;

/// <summary>Ligne de la page « Réglages ».</summary>
public sealed partial class TweakRow : ObservableObject
{
    private readonly Action<TweakRow, TweakChoice> _choose;
    private string? _searchKey;

    /// <param name="entry">Réglage du catalogue ; null pour un identifiant du preset absent du catalogue.</param>
    /// <param name="choose">Écrit le choix de l'utilisateur dans le preset, puis met la ligne à jour.</param>
    public TweakRow(string id, TweakEntry? entry, Action<TweakRow, TweakChoice> choose)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Entry = entry;
        _choose = choose ?? throw new ArgumentNullException(nameof(choose));
        CanRevert = entry?.GetRevertOperations().Count > 0;
        Operations = entry?.Operations ?? [];
    }

    public string Id { get; }

    public TweakEntry? Entry { get; }

    public string Name => Entry?.Name ?? Id;

    public string Category => Entry?.Category ?? "Hors catalogue";

    public RiskLevel Risk => Entry?.Risk ?? RiskLevel.Caution;

    public string? Description => Entry?.Description;

    /// <summary>Le catalogue sait remettre les valeurs de Windows.</summary>
    public bool CanRevert { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsApplied), nameof(IsReverted), nameof(IsChosen))]
    private TweakChoice _choice;

    /// <summary>Case « Appliquer ».</summary>
    public bool IsApplied
    {
        get => Choice == TweakChoice.Apply;
        set => Choose(value, TweakChoice.Apply);
    }

    /// <summary>Case « Désactiver ».</summary>
    public bool IsReverted
    {
        get => Choice == TweakChoice.Revert;
        set => Choose(value, TweakChoice.Revert);
    }

    public bool IsChosen => Choice != TweakChoice.None;

    /// <summary>Opérations écrites pour l'édition visée ; celles du catalogue si le réglage ne s'y applique pas.</summary>
    public IReadOnlyList<RegistryOperation> Operations { get; internal set; }

    /// <summary>Le réglage vaut pour la build et l'édition visées.</summary>
    [ObservableProperty]
    private bool _isApplicable = true;

    /// <summary>Mise en garde, ou null.</summary>
    [ObservableProperty]
    private string? _warning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImageLabel))]
    private TweakImageState _imageState;

    /// <summary>État dans l'image ; vide si les valeurs n'y sont pas.</summary>
    public string ImageLabel => ImageState switch
    {
        TweakImageState.Applied => "Déjà appliqué",
        TweakImageState.Partial => "Partiel",
        TweakImageState.Different => "Différent",
        _ => string.Empty,
    };

    public string? ToolTip => Join(Description, CatalogText.WithoutReferences(Entry?.Notes));

    internal string SearchKey => _searchKey ??= ChecklistViewModel.Fold(string.Join(' ',
        new[] { Id, Name, Description, Category }
            .Concat(Entry?.Tags ?? [])
            .Concat(Entry?.AllOperations().SelectMany(o => new[] { o.Key, o.Name }).Distinct(StringComparer.OrdinalIgnoreCase) ?? [])
            .Where(s => !string.IsNullOrEmpty(s))));

    /// <summary>Remet les cases d'accord avec le preset quand l'utilisateur renonce.</summary>
    internal void RaiseChoice() => OnPropertyChanged(string.Empty);

    internal static string? Join(params string?[] parts) =>
        string.Join(Environment.NewLine + Environment.NewLine, parts.Where(p => !string.IsNullOrWhiteSpace(p))) is { Length: > 0 } text ? text : null;

    private void Choose(bool isChecked, TweakChoice choice)
    {
        if (isChecked != (Choice == choice))
        {
            _choose(this, isChecked ? choice : TweakChoice.None);
        }
    }
}
