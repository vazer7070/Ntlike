using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Registry;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.App.ViewModels.Registry;

/// <summary>Service de l'image, du catalogue ou du preset.</summary>
public sealed partial class ServiceRow : ObservableObject
{
    private readonly Action<ServiceRow, ServiceStartMode?> _changeMode;
    private readonly Action<ServiceRow, bool> _changeRemoval;
    private string? _searchKey;

    /// <param name="name">Nom court (clé sous <c>Services</c>).</param>
    /// <param name="changeMode">Écrit un mode dans le preset (null = inchangé), puis met la ligne à jour.</param>
    /// <param name="changeRemoval">Écrit la suppression dans le preset, puis met la ligne à jour.</param>
    public ServiceRow(string name, ServiceEntry? entry, ImageServiceInfo? image, Action<ServiceRow, ServiceStartMode?> changeMode, Action<ServiceRow, bool> changeRemoval)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Entry = entry;
        Image = image;
        _changeMode = changeMode ?? throw new ArgumentNullException(nameof(changeMode));
        _changeRemoval = changeRemoval ?? throw new ArgumentNullException(nameof(changeRemoval));
        Target = new RemovalTarget([name], [RemovalListEditor.Unit(name)]);
    }

    /// <summary>Modes proposés : tous, pour tous les services.</summary>
    public static IReadOnlyList<Choice<ServiceStartMode?>> AllModes { get; } =
    [
        new(null, "Inchangé"),
        new(ServiceStartMode.Automatic, ModeLabel(ServiceStartMode.Automatic)),
        new(ServiceStartMode.AutomaticDelayed, ModeLabel(ServiceStartMode.AutomaticDelayed)),
        new(ServiceStartMode.Manual, ModeLabel(ServiceStartMode.Manual)),
        new(ServiceStartMode.Disabled, ModeLabel(ServiceStartMode.Disabled)),
        new(ServiceStartMode.Boot, ModeLabel(ServiceStartMode.Boot)),
        new(ServiceStartMode.System, ModeLabel(ServiceStartMode.System)),
    ];

    /// <summary>Nom court.</summary>
    public string Name { get; }

    internal RemovalTarget Target { get; }

    public ServiceEntry? Entry { get; }

    /// <summary>Service lu dans l'image, ou null.</summary>
    public ImageServiceInfo? Image { get; }

    /// <summary>Nom affiché par Windows, sinon celui du catalogue, sinon le nom court.</summary>
    public string DisplayName => Entry?.Name ?? (string.IsNullOrWhiteSpace(Image?.DisplayName) ? Name.Trim().Length == 0 ? "(sans nom)" : Name : Image.DisplayName);

    public string Category => Entry?.Category ?? (IsDriver ? "Pilotes" : "Autres");

    public bool IsDriver => Image?.IsDriver ?? Entry?.IsDriver ?? false;

    /// <summary>Risque connu ; null pour un service hors catalogue. Un pilote de démarrage est risqué.</summary>
    public RiskLevel? Risk => Entry?.Risk ?? (Image is { IsDriver: true, StartMode: ServiceStartMode.Boot } ? RiskLevel.Risky : null);

    /// <summary>Services de l'image qui dépendent de celui-ci.</summary>
    public IReadOnlyList<string> Dependents { get; internal set; } = [];

    /// <summary>Mode actuel dans l'image, sinon mode par défaut de Windows.</summary>
    public ServiceStartMode? CurrentMode => Image is null ? DefaultMode : Image.StartMode;

    /// <summary>Mode par défaut de Windows pour l'édition visée (null = non documenté).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentMode), nameof(CurrentLabel), nameof(ToolTip))]
    private ServiceStartMode? _defaultMode;

    public string CurrentLabel => CurrentMode is { } mode ? ShortLabel(mode) : string.Empty;

    /// <summary>Mode conseillé par le catalogue, en abrégé.</summary>
    public string SuggestedLabel => Entry?.SuggestedStartMode is { } mode ? ShortLabel(mode) : string.Empty;

    public IReadOnlyList<Choice<ServiceStartMode?>> Modes => AllModes;

    /// <summary>Mode demandé par le preset, ou null (inchangé).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedMode), nameof(IsChosen), nameof(PlannedMode))]
    private ServiceStartMode? _mode;

    /// <summary>Option de la liste déroulante.</summary>
    public Choice<ServiceStartMode?>? SelectedMode
    {
        get => AllModes.FirstOrDefault(m => m.Value == Mode);
        set
        {
            // Null : la liste déroulante se vide quand la grille recycle une ligne ; ce n'est pas un choix de l'utilisateur.
            if (value is not null && value.Value != Mode)
            {
                _changeMode(this, value.Value);
            }
        }
    }

    /// <summary>Sort du service d'après <c>services.remove</c> et les ensembles cochés.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRemoved), nameof(IsKept), nameof(IsChosen), nameof(RemovalToolTip), nameof(Choice))]
    private RemovalVerdict _removal;

    /// <summary>Ensemble coché qui désactive le service, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChosen), nameof(PlannedMode), nameof(Choice))]
    private string? _disablingBundle;

    /// <summary>Mode écrit dans l'image, ou null (inchangé).</summary>
    public ServiceStartMode? PlannedMode => Mode ?? (DisablingBundle is null ? null : ServiceStartMode.Disabled);

    /// <summary>Raison pour laquelle un ensemble ne désactive pas le service, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsKept), nameof(Choice))]
    private string? _keptReason;

    /// <summary>Services dont le preset retire la dépendance à celui-ci.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChosen), nameof(Choice), nameof(ToolTip))]
    private IReadOnlyList<string> _removedDependencies = [];

    /// <summary>« Conservé », l'ensemble qui décide du sort du service, ou les dépendances retirées.</summary>
    public string? Choice => (Removal.Reason ?? KeptReason) is { } reason ? reason
        : IsKept ? "Conservé"
        : IsRemoved && Removal.Bundle is { } remover ? "Supprimé : " + remover
        : DisablingBundle is { } disabler ? "Désactivé : " + disabler
        : RemovedDependencies.Count > 0 && !IsRemoved ? "Sans dépendre de " + string.Join(", ", RemovedDependencies)
        : null;

    /// <summary>Protégé par un motif <c>!</c> ou par une fonction protégée.</summary>
    public bool IsKept => Removal.State == RemovalState.Kept || KeptReason is not null;

    public bool IsRemoved
    {
        get => Removal.State == RemovalState.Removed;
        set
        {
            if (value != IsRemoved)
            {
                // Demandé mais écarté par une fonction protégée ou par le niveau : la case annule la demande.
                _changeRemoval(this, value && !Removal.IsAsked);
            }
        }
    }

    /// <summary>Motif plus large que le nom du service, ou null.</summary>
    public string? RemovalToolTip =>
        !IsRemoved || Removal.Pattern is not { } pattern || pattern.Equals(Name, StringComparison.OrdinalIgnoreCase) ? null : $"Motif : {pattern}";

    public bool IsChosen => PlannedMode is not null || IsRemoved || RemovedDependencies.Count > 0;

    /// <summary>Mise en garde du validateur, ou null.</summary>
    [ObservableProperty]
    private string? _warning;

    public string? ToolTip
    {
        get
        {
            var facts = new List<string?>
            {
                DisplayName == Name ? null : Name,
                Dependents.Count == 0 ? null : "Requis par : " + ListOf(Dependents),
                Image?.Dependencies.Except(RemovedDependencies, StringComparer.OrdinalIgnoreCase).ToList() is not { Count: > 0 } needed ? null : "Dépend de : " + ListOf(needed),
                Image?.IsPerUser == true || Entry?.IsUserServiceTemplate == true ? "Un exemplaire par utilisateur" : null,
                DefaultMode is { } mode && Image is not null && mode != Image.StartMode ? "Mode d'origine : " + ModeLabel(mode) : null,
                string.IsNullOrWhiteSpace(Image?.Account) ? null : "Compte : " + Image.Account,
                Image?.ServiceDll ?? Image?.ImagePath,
            };
            return TweakRow.Join(
                Entry?.Description ?? Image?.Description,
                Entry?.Notes,
                string.Join(Environment.NewLine, facts.Where(f => !string.IsNullOrWhiteSpace(f))));
        }
    }

    internal string SearchKey => _searchKey ??= ChecklistViewModel.Fold(string.Join(' ',
        new[] { Name, DisplayName, Entry?.DisplayName, Image?.DisplayName, Entry?.Description ?? Image?.Description, Category }.Where(s => !string.IsNullOrEmpty(s))));

    /// <summary>
    /// Remet les choix affichés d'accord avec le preset. WPF ignore une notification émise pendant que la liste déroulante change
    /// elle-même de sélection : la seconde, différée, arrive après.
    /// </summary>
    internal void RaiseChoice()
    {
        OnPropertyChanged(string.Empty);
        SynchronizationContext.Current?.Post(_ => OnPropertyChanged(nameof(SelectedMode)), null);
    }

    /// <summary>Libellé français d'un mode de démarrage.</summary>
    public static string ModeLabel(ServiceStartMode mode) => mode switch
    {
        ServiceStartMode.Boot => "Démarrage (Boot)",
        ServiceStartMode.System => "Système (System)",
        ServiceStartMode.Automatic => "Automatique",
        ServiceStartMode.AutomaticDelayed => "Automatique différé",
        ServiceStartMode.Manual => "Manuel",
        ServiceStartMode.Disabled => "Désactivé",
        _ => $"Mode {(int)mode}",
    };

    /// <summary>Libellé abrégé, pour les colonnes étroites.</summary>
    public static string ShortLabel(ServiceStartMode mode) => mode switch
    {
        ServiceStartMode.Boot => "Démarrage",
        ServiceStartMode.System => "Système",
        ServiceStartMode.AutomaticDelayed => "Auto. différé",
        _ => ModeLabel(mode),
    };

    private static string ListOf(IReadOnlyList<string> names)
    {
        const int shown = 12;
        return string.Join(", ", names.Take(shown)) + (names.Count > shown ? $"… ({names.Count})" : string.Empty);
    }
}
