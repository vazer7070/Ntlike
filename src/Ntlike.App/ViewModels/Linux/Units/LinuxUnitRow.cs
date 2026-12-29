using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog;
using Ntlike.Core.Linux.Services;

namespace Ntlike.App.ViewModels.Linux.Units;

/// <summary>Unité systemd de l'image, du catalogue ou du preset ; ou motif du preset.</summary>
public sealed partial class LinuxUnitRow : ObservableObject
{
    private readonly Action<LinuxUnitRow, LinuxUnitChoice> _choose;
    private string? _searchKey;

    /// <param name="name">Nom complet, ou motif.</param>
    /// <param name="choose">Écrit le choix dans le preset, puis met la ligne à jour.</param>
    public LinuxUnitRow(string name, LinuxServiceInfo? entry, LinuxUnit? image, Action<LinuxUnitRow, LinuxUnitChoice> choose)
    {
        Unit = name ?? throw new ArgumentNullException(nameof(name));
        Entry = entry;
        Image = image;
        _choose = choose ?? throw new ArgumentNullException(nameof(choose));
        Names = new LinuxUnitNames(name, image is null ? null : [.. image.Aliases.Select(a => (image.IsUser ? LinuxUnitName.User : string.Empty) + a)]);
    }

    public static IReadOnlyList<Choice<LinuxUnitChoice>> AllChoices { get; } = Choices.ForEnum<LinuxUnitChoice>(c => c switch
    {
        LinuxUnitChoice.Enable => "Activé",
        LinuxUnitChoice.Disable => "Désactivé",
        LinuxUnitChoice.Mask => "Bloqué",
        LinuxUnitChoice.Unmask => "Débloqué",
        _ => "Inchangé",
    });

    /// <summary>Nom complet (<c>cups.service</c>), ou motif.</summary>
    public string Unit { get; }

    public LinuxServiceInfo? Entry { get; }

    /// <summary>Unité lue dans l'image, ou null.</summary>
    public LinuxUnit? Image { get; }

    internal LinuxUnitNames Names { get; }

    public string Name => Entry?.Name ?? Image?.Description ?? (Names.IsPattern ? "Motif" : Unit);

    public string Category => Names.IsPattern ? "Motifs" : Entry?.Category ?? (Unit.StartsWith(LinuxUnitName.User, StringComparison.Ordinal) ? "Sessions" : Unit[(Unit.LastIndexOf('.') + 1)..] switch
    {
        "socket" => "Autres sockets",
        "timer" => "Autres minuteries",
        "path" => "Dossiers surveillés",
        "target" => "Cibles",
        "mount" or "automount" or "swap" => "Montages",
        "slice" or "scope" => "Tranches",
        _ => "Autres services",
    });

    public RiskLevel? Risk => Entry?.Risk;

    /// <summary>Unité que l'utilisateur a des raisons de changer : ni une cible ou un montage, ni un service que seuls d'autres démarrent.</summary>
    public bool IsMain => Entry is not null || Image is null || (Image.Kind is "service" or "socket" or "timer" or "path" && Image.State != LinuxUnitState.Static);

    public bool IsStarted => Image?.State == LinuxUnitState.Enabled;

    /// <summary>Le catalogue conseille de l'arrêter, et l'image ne l'a pas déjà fait.</summary>
    public bool IsUnneeded => Entry?.Advice == LinuxServiceAdvice.Disable && Image?.State is not (LinuxUnitState.Disabled or LinuxUnitState.Masked);

    /// <summary>État dans l'image.</summary>
    public string ImageLabel => Image?.State switch
    {
        LinuxUnitState.Enabled => "Activé",
        LinuxUnitState.Disabled => "Désactivé",
        LinuxUnitState.Masked => "Bloqué",
        LinuxUnitState.Static => "À la demande",
        _ => string.Empty,
    };

    public IReadOnlyList<Choice<LinuxUnitChoice>> Options => AllChoices;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedChoice), nameof(IsChosen))]
    private LinuxUnitChoice _choice;

    /// <summary>Option de la liste déroulante.</summary>
    public Choice<LinuxUnitChoice>? SelectedChoice
    {
        get => AllChoices.First(c => c.Value == Choice);
        set
        {
            // Null : la liste déroulante se vide quand la grille recycle une ligne ; ce n'est pas un choix de l'utilisateur.
            if (value is not null && value.Value != Choice)
            {
                _choose(this, value.Value);
            }
        }
    }

    public bool IsChosen => Choice != LinuxUnitChoice.None;

    /// <summary>Le choix changerait l'état de l'unité dans l'image.</summary>
    internal bool ChangesImage => Image is { State: var state } && Choice switch
    {
        LinuxUnitChoice.Enable => state != LinuxUnitState.Enabled,
        LinuxUnitChoice.Disable => state is not (LinuxUnitState.Disabled or LinuxUnitState.Masked),
        LinuxUnitChoice.Mask => state != LinuxUnitState.Masked,
        LinuxUnitChoice.Unmask => state == LinuxUnitState.Masked,
        _ => false,
    };

    /// <summary>Motif du preset qui atteint cette unité, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolTip))]
    private string? _pattern;

    [ObservableProperty]
    private string? _warning;

    /// <summary>Unités qui démarrent encore ce service désactivé.</summary>
    public IReadOnlyList<LinuxUnitRow> Starters { get; internal set; } = [];

    public string? ToolTip
    {
        get
        {
            var lines = new[]
            {
                Image?.Description is { } description && description != Name ? description : null,
                Entry?.Notes,
                Pattern is null ? null : "Motif : " + Pattern,
                Image is not { StartedBy.Count: > 0 } ? null : "Démarré par : " + ListOf(Image.StartedBy),
                Image is not { Aliases.Count: > 0 } ? null : "Autres noms : " + ListOf(Image.Aliases),
                Image?.Package is null ? null : "Paquet : " + Image.Package,
                Image?.IsModified == true ? "Complété dans l'image" : null,
                Image?.Path,
            };
            return string.Join(Environment.NewLine, lines.Where(l => !string.IsNullOrWhiteSpace(l))) is { Length: > 0 } text ? text : null;
        }
    }

    internal string SearchKey => _searchKey ??= ChecklistViewModel.Fold(string.Join(' ',
        new[] { Unit, Name, Image?.Description, Image?.Package, Category }.Concat(Image?.Aliases ?? []).Where(s => !string.IsNullOrEmpty(s))));

    /// <summary>
    /// Remet le choix affiché d'accord avec le preset. WPF ignore une notification émise pendant que la liste déroulante change
    /// elle-même de sélection : la seconde, différée, arrive après.
    /// </summary>
    internal void RaiseChoice()
    {
        OnPropertyChanged(string.Empty);
        SynchronizationContext.Current?.Post(_ => OnPropertyChanged(nameof(SelectedChoice)), null);
    }

    private static string ListOf(IReadOnlyList<string> names)
    {
        const int shown = 8;
        return string.Join(", ", names.Take(shown)) + (names.Count > shown ? $"… ({names.Count})" : string.Empty);
    }
}
