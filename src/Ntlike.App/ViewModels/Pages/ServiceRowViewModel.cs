using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Ligne de la page « Services » : service du catalogue ou service ajouté par l'utilisateur.</summary>
public sealed partial class ServiceRowViewModel : ObservableObject
{
    /// <summary>Catégorie des services du preset absents du catalogue.</summary>
    public const string CustomCategory = "Services ajoutés";

    private static readonly Choice<ServiceStartMode?> Unchanged = new(null, "Inchangé", "Garder le mode de démarrage de l'image");

    private readonly Func<ServiceRowViewModel, ServiceStartMode?, bool> _changeMode;
    private ServiceStartMode? _mode;
    private string? _searchKey;

    /// <param name="serviceName">Nom court (clé sous <c>Services</c>).</param>
    /// <param name="entry">Entrée du catalogue, ou null pour un service ajouté.</param>
    /// <param name="mode">Mode demandé par le preset, ou null.</param>
    /// <param name="changeMode">Applique un nouveau mode (preset, puis <see cref="SetMode"/>) ; faux si l'utilisateur y renonce.</param>
    public ServiceRowViewModel(
        string serviceName,
        ServiceEntry? entry,
        ServiceStartMode? mode,
        Func<ServiceRowViewModel, ServiceStartMode?, bool> changeMode)
    {
        ServiceName = serviceName ?? throw new ArgumentNullException(nameof(serviceName));
        Entry = entry;
        _mode = mode;
        _changeMode = changeMode ?? throw new ArgumentNullException(nameof(changeMode));

        // La liste ne change plus pendant la vie de la ligne : un pilote, ou un preset qui utilise déjà ces modes, les propose.
        Modes = entry is null ? CustomModes
            : entry.IsDriver || mode is ServiceStartMode.Boot or ServiceStartMode.System ? DriverModes
            : StandardModes;
    }

    /// <summary>Modes proposés pour un service.</summary>
    public static IReadOnlyList<Choice<ServiceStartMode?>> StandardModes { get; } =
    [
        Unchanged,
        Create(ServiceStartMode.Automatic),
        Create(ServiceStartMode.AutomaticDelayed),
        Create(ServiceStartMode.Manual),
        Create(ServiceStartMode.Disabled),
    ];

    /// <summary>Modes proposés pour un pilote.</summary>
    public static IReadOnlyList<Choice<ServiceStartMode?>> DriverModes { get; } =
        [Unchanged, Create(ServiceStartMode.Boot), Create(ServiceStartMode.System), .. StandardModes.Skip(1)];

    /// <summary>Modes proposés pour un service ajouté : il se retire, il ne revient pas à « Inchangé ».</summary>
    public static IReadOnlyList<Choice<ServiceStartMode?>> CustomModes { get; } = [.. StandardModes.Skip(1), .. DriverModes.Skip(1).Take(2)];

    /// <summary>Nom court du service.</summary>
    public string ServiceName { get; }

    /// <summary>Entrée du catalogue, ou null.</summary>
    public ServiceEntry? Entry { get; }

    /// <summary>Le service ne figure pas dans le catalogue.</summary>
    public bool IsCustom => Entry is null;

    /// <summary>Nom affiché (français).</summary>
    public string Name => Entry?.Name ?? (ServiceName.Trim().Length == 0 ? "(sans nom)" : ServiceName);

    /// <summary>Nom court, avec le nom anglais affiché par Windows s'il est connu.</summary>
    public string TechnicalName =>
        string.IsNullOrWhiteSpace(Entry?.DisplayName) || Entry.DisplayName.Equals(ServiceName, StringComparison.OrdinalIgnoreCase)
            ? ServiceName
            : $"{ServiceName} — {Entry.DisplayName}";

    public string Description => Entry?.Description
        ?? "Service absent du catalogue : son mode est écrit seulement si le service existe dans l'image.";

    public string Category => Entry?.Category ?? CustomCategory;

    public RiskLevel Risk => Entry?.Risk ?? RiskLevel.Caution;

    /// <summary>Remarques du catalogue.</summary>
    public string? Notes => CatalogText.WithoutReferences(Entry?.Notes);

    /// <summary>Précision sur la nature du service (pilote, modèle par utilisateur), ou null.</summary>
    public string? Kind => Entry switch
    {
        { IsDriver: true } => "Pilote",
        { IsUserServiceTemplate: true } => "Modèle de service par utilisateur : le mode choisi vaut pour toutes les sessions",
        _ => null,
    };

    /// <summary>Mode par défaut de Windows pour l'édition visée (null = non documenté).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DefaultLabel))]
    private ServiceStartMode? _defaultMode;

    /// <summary>Problème signalé par la validation du preset pour ce service, ou null.</summary>
    [ObservableProperty]
    private string? _warning;

    /// <summary>Mode par défaut, en abrégé.</summary>
    public string DefaultLabel => DefaultMode is { } mode ? ShortLabel(mode) : "Inconnu";

    /// <summary>Mode conseillé en abrégé, ou « Conserver ».</summary>
    public string SuggestedLabel => IsCustom ? string.Empty : Entry?.SuggestedStartMode is { } mode ? ShortLabel(mode) : "Conserver";

    /// <summary>Un mode est conseillé par le catalogue.</summary>
    public bool HasSuggestion => Entry?.SuggestedStartMode is not null;

    /// <summary>Modes proposés dans la liste déroulante.</summary>
    public IReadOnlyList<Choice<ServiceStartMode?>> Modes { get; }

    /// <summary>Mode demandé par le preset, ou null (inchangé).</summary>
    public ServiceStartMode? Mode => _mode;

    public bool IsModified => _mode is not null;

    /// <summary>Option choisie dans la liste déroulante.</summary>
    public Choice<ServiceStartMode?>? SelectedMode
    {
        get => Modes.FirstOrDefault(m => m.Value == _mode);
        set
        {
            // Null : la liste déroulante se vide quand la grille recycle une ligne ; ce n'est pas un choix de l'utilisateur.
            if (value is null || value.Value == _mode)
            {
                return;
            }

            if (!_changeMode(this, value.Value))
            {
                RestoreSelection();
            }
        }
    }

    /// <summary>Ce qui sera écrit dans l'image.</summary>
    public string Effect
    {
        get
        {
            if (_mode is not { } mode)
            {
                return "Aucune modification.";
            }

            if (!ServiceCatalog.IsValidServiceName(ServiceName.Trim()) || !Enum.IsDefined(mode))
            {
                return "Rien ne sera écrit tant que le nom ou le mode est invalide.";
            }

            var operations = RegistryPlanner.BuildServiceOperations(ServiceName.Trim(), mode).Select(o => RegistryOperationPreview.Create(o)).ToList();
            return $"{operations[0].Key} : " + string.Join(", ", operations.Select(o =>
                o.Operation.Kind == RegistryOperationKind.SetValue ? $"{o.ValueName} = {o.Data}" : $"valeur {o.ValueName} supprimée"));
        }
    }

    internal string SearchKey => _searchKey ??= ChecklistViewModel.Fold(
        string.Join(' ', new[] { ServiceName, Name, Entry?.DisplayName, Description, Category, Notes }.Where(s => !string.IsNullOrEmpty(s))));

    /// <summary>Applique un mode déjà écrit dans le preset, sans confirmation ni écriture.</summary>
    internal void SetMode(ServiceStartMode? mode)
    {
        if (_mode == mode)
        {
            return;
        }

        _mode = mode;
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(SelectedMode));
        OnPropertyChanged(nameof(IsModified));
        OnPropertyChanged(nameof(Effect));
    }

    /// <summary>Libellé français d'un mode de démarrage.</summary>
    public static string ModeLabel(ServiceStartMode mode) => mode switch
    {
        ServiceStartMode.Boot => "Démarrage (Boot)",
        ServiceStartMode.System => "Système (System)",
        ServiceStartMode.Automatic => "Automatique",
        ServiceStartMode.AutomaticDelayed => "Automatique (début différé)",
        ServiceStartMode.Manual => "Manuel",
        ServiceStartMode.Disabled => "Désactivé",
        _ => $"Mode inconnu ({(int)mode})",
    };

    /// <summary>Libellé abrégé, pour les colonnes étroites.</summary>
    public static string ShortLabel(ServiceStartMode mode) => mode switch
    {
        ServiceStartMode.Boot => "Démarrage",
        ServiceStartMode.System => "Système",
        ServiceStartMode.AutomaticDelayed => "Auto. différé",
        _ => ModeLabel(mode),
    };

    /// <summary>
    /// Remet la liste déroulante sur l'ancien mode. WPF ignore une notification émise pendant que la liste change elle-même de
    /// sélection : la seconde, différée, arrive après.
    /// </summary>
    private void RestoreSelection()
    {
        OnPropertyChanged(nameof(SelectedMode));
        SynchronizationContext.Current?.Post(_ => OnPropertyChanged(nameof(SelectedMode)), null);
    }

    private static Choice<ServiceStartMode?> Create(ServiceStartMode mode) => new(mode, ModeLabel(mode), mode switch
    {
        ServiceStartMode.Boot => "Pilote chargé par le chargeur de démarrage",
        ServiceStartMode.System => "Pilote chargé à l'initialisation du noyau",
        ServiceStartMode.Automatic => "Démarre avec Windows",
        ServiceStartMode.AutomaticDelayed => "Démarre peu après l'ouverture de Windows",
        ServiceStartMode.Manual => "Démarre à la demande d'un programme ou d'un déclencheur",
        ServiceStartMode.Disabled => "Ne peut plus démarrer",
        _ => null,
    });
}
