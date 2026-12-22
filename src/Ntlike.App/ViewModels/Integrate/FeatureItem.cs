using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Integrate;
using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Imaging;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Ce que le preset fait d'une fonctionnalité.</summary>
public enum FeatureChoice
{
    Unchanged,
    Enable,
    Disable,
}

/// <summary>Fonctionnalité facultative de Windows : état connu, description du catalogue et choix du preset.</summary>
public sealed partial class FeatureItem : ObservableObject
{
    private readonly Action<FeatureItem, FeatureChoice> _choose;
    private FeatureChoice? _choice = FeatureChoice.Unchanged;

    private FeatureItem(IReadOnlyList<string> names, FeatureCatalogEntry? entry, FeatureState? state, string stateText, Action<FeatureItem, FeatureChoice> choose)
    {
        Names = names;
        Entry = entry;
        State = state;
        StateText = stateText;
        _choose = choose;
    }

    /// <summary>Fonctionnalité de l'image montée.</summary>
    internal static FeatureItem FromImage(FeatureInfo feature, Action<FeatureItem, FeatureChoice> choose) =>
        new([feature.Name], CatalogMatcher.FindEntry(feature), feature.State, StateLabel(feature.State) ?? feature.RawState ?? "Inconnu", choose);

    /// <summary>Fonctionnalité du catalogue, dans son état habituel.</summary>
    internal static FeatureItem FromCatalog(FeatureCatalogEntry entry, Action<FeatureItem, FeatureChoice> choose)
    {
        FeatureState? state = entry.DefaultState switch
        {
            FeatureDefaultState.Enabled => FeatureState.Enabled,
            FeatureDefaultState.Disabled => FeatureState.Disabled,
            FeatureDefaultState.DisabledWithPayloadRemoved => FeatureState.DisabledWithPayloadRemoved,
            _ => null,
        };
        return new FeatureItem(entry.NamePatterns, entry, state, state is { } known ? StateLabel(known)! : "Selon l'édition", choose);
    }

    /// <summary>Nom du preset absent de la liste (image ou catalogue).</summary>
    internal static FeatureItem Missing(string name, bool isImage, Action<FeatureItem, FeatureChoice> choose) =>
        new([name], CatalogMatcher.FindFeature(name), null, isImage ? "Absente de l'image" : "Non répertoriée", choose) { IsMissing = true };

    /// <summary>Noms techniques ; le premier est celui qui est écrit dans le preset.</summary>
    public IReadOnlyList<string> Names { get; }

    public string TechnicalName => Names[0];

    /// <summary>Fiche du catalogue, ou null pour une fonctionnalité non répertoriée.</summary>
    public FeatureCatalogEntry? Entry { get; }

    /// <summary>Le preset la cite, mais elle n'est ni dans l'image ni dans le catalogue de cette version.</summary>
    public bool IsMissing { get; private init; }

    /// <summary>État dans l'image, ou état habituel ; null s'il est inconnu.</summary>
    public FeatureState? State { get; }

    public string StateText { get; }

    public bool IsOn => State is FeatureState.Enabled or FeatureState.EnablePending;

    public bool IsOff => State is FeatureState.Disabled or FeatureState.DisabledWithPayloadRemoved or FeatureState.DisablePending;

    public string Name => Entry?.Name ?? TechnicalName;

    /// <summary>Nom technique, s'il ne sert pas déjà de nom.</summary>
    public string? Caption => Entry is null ? null : TechnicalName;

    public string? Description => Entry?.Description;

    public string? Notes => IntegrationText.CatalogNote(Entry?.Notes);

    /// <summary>Risque de la désactivation, ou null s'il n'est pas connu.</summary>
    public RiskLevel? Risk => Entry?.Risk;

    /// <summary>Sous-fonctionnalités, désactivées avec elle.</summary>
    public string? Children => Entry is { Children.Count: > 0 } entry ? $"Comprend {string.Join(", ", entry.Children)}." : null;

    /// <summary>L'activer affaiblit la sécurité de l'image.</summary>
    public bool IsObsolete => Entry?.Tags.Contains("obsolete", StringComparer.OrdinalIgnoreCase) == true;

    /// <summary>Faux pour les composants que Windows ne peut pas perdre.</summary>
    public bool CanDisable => Entry is not ({ CanDisable: false } or { Protected: true });

    /// <summary>
    /// Choix du preset ; null si la fonctionnalité est à la fois activée et désactivée (aucun bouton n'est alors coché :
    /// n'importe quel choix résout le conflit).
    /// </summary>
    public FeatureChoice? Choice
    {
        get => _choice;
        set
        {
            if (value is { } choice && value != _choice)
            {
                _choose(this, choice);
            }

            // Un choix refusé (confirmation) doit aussi rétablir le bouton.
            OnPropertyChanged();
        }
    }

    /// <summary>Le preset agit sur cette fonctionnalité.</summary>
    public bool IsChanged => _choice != FeatureChoice.Unchanged;

    /// <summary>Remarques sur le choix.</summary>
    public IssueListViewModel Issues { get; } = new();

    public bool NeedsAttention => Issues.Highest >= IssueSeverity.Warning;

    public string? AttentionGlyph => NeedsAttention ? IssueLine.GlyphFor(Issues.Highest!.Value) : null;

    /// <summary>Vrai si <paramref name="name"/> (exact, espaces de bord ignorés) désigne cette fonctionnalité.</summary>
    internal bool IsNamed(string? name) => !string.IsNullOrWhiteSpace(name) && Names.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>Premier motif qui la désigne, ou null.</summary>
    internal string? FindPattern(IEnumerable<string> patterns) =>
        patterns.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && Names.Any(n => Wildcard.IsMatch(n, p.Trim())))?.Trim();

    /// <summary>Affiche ce que dit le preset.</summary>
    internal void ShowChoice(FeatureChoice? choice)
    {
        if (SetProperty(ref _choice, choice, nameof(Choice)))
        {
            OnPropertyChanged(nameof(IsChanged));
        }
    }

    internal void ShowIssues(IEnumerable<IssueLine> issues)
    {
        Issues.Set(issues);
        OnPropertyChanged(nameof(NeedsAttention));
        OnPropertyChanged(nameof(AttentionGlyph));
    }

    private static string? StateLabel(FeatureState state) => state switch
    {
        FeatureState.Enabled => "Activée",
        FeatureState.Disabled => "Désactivée",
        FeatureState.DisabledWithPayloadRemoved => "Désactivée, sans fichiers",
        FeatureState.EnablePending => "Activation en attente",
        FeatureState.DisablePending => "Désactivation en attente",
        _ => null,
    };
}
