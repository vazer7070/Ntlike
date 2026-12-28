using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Components;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>
/// Pilotes à retirer de l'image : pilotes tiers (<c>drivers.removeDrivers</c>) ou pilotes fournis avec Windows
/// (<c>drivers.removeInboxDrivers</c>). Liste de l'image montée, motifs libres et images concernées.
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Integrate.DriverRemovalView</c>.</remarks>
public sealed partial class DriverRemovalViewModel : ObservableObject
{
    private const string BootDriver = "Sans ce pilote, certains PC ne démarrent plus.";

    /// <summary>Classes dont dépend le démarrage de Windows.</summary>
    private static readonly HashSet<string> BootClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Computer", "DiskDrive", "HDC", "Processor", "SCSIAdapter", "System", "Volume", "VolumeManager",
    };

    private readonly ProjectSession _session;
    private readonly IDialogService _dialogs;
    private readonly RemovalCatalogs _removals;
    private readonly Action _changed;

    /// <param name="inbox">Vrai pour les pilotes fournis avec Windows.</param>
    /// <param name="changed">Appelé après chaque modification du preset.</param>
    public DriverRemovalViewModel(ProjectSession session, IDialogService dialogs, IMessenger messenger, BusyService busy, ActivityLog log, RemovalCatalogs removals, bool inbox, Action changed)
    {
        _session = session;
        _dialogs = dialogs;
        _removals = removals;
        _changed = changed;
        IsInbox = inbox;
        List = new ContentListViewModel(Apply, "Toutes les classes")
        {
            Filters =
            [
                new(ContentFilter.All, "Tous"),
                new(ContentFilter.Removed, "À retirer"),
                new(ContentFilter.Attention, "Démarrage"),
            ],
            EmptyText = "Aucun pilote",
            IsGrouped = inbox,
        };
        Image = new ImageReadingViewModel(session, messenger, busy, log, "des pilotes", ReadAsync, () => Show([]));
        Patterns = new StringListEditorViewModel(() => Current, OnPatternsChanged, PatternEditing.Validate) { EmptyText = "Aucun motif" };
        Targets = new ImageTargetsViewModel(() => Options.RemoveDriverTargets, value => Options.RemoveDriverTargets = value, OnTargetsChanged);
    }

    /// <summary>Pilotes fournis avec Windows ; sinon pilotes tiers.</summary>
    public bool IsInbox { get; }

    public bool IsThirdParty => !IsInbox;

    public ImageReadingViewModel Image { get; }

    /// <summary>Pilotes de l'image montée.</summary>
    public ContentListViewModel List { get; }

    /// <summary>Noms et motifs à retirer (contenu du preset).</summary>
    public StringListEditorViewModel Patterns { get; }

    /// <summary>Images dont les pilotes sont retirés (réglage commun aux deux listes).</summary>
    public ImageTargetsViewModel Targets { get; }

    /// <summary>« 714 pilotes, 12 à retirer (45 Mo) ».</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>Motifs sans effet sur l'image montée, ou null.</summary>
    [ObservableProperty]
    private string? _notice;

    /// <summary>Affiche les motifs et les images.</summary>
    [ObservableProperty]
    private bool _showsPatterns = true;

    /// <summary>« Motifs (3) ».</summary>
    public string PatternsHeader => Patterns.Count == 0 ? "Motifs et images" : $"Motifs ({Patterns.Count}) et images";

    /// <summary>Images ciblées qui ne seront pas traitées, ou null.</summary>
    public string? TargetNotice => Current.Count == 0 ? null : IntegrationText.UnprocessedTargets(Options.RemoveDriverTargets, _session.Preset.BootImage);

    /// <summary>Déclenché quand les images concernées changent.</summary>
    internal event EventHandler? TargetsChanged;

    private DriverOptions Options => _session.Preset.Drivers;

    private List<string> Current => IsInbox ? Options.RemoveInboxDrivers : Options.RemoveDrivers;

    /// <summary>Relit le preset.</summary>
    internal void Reload()
    {
        Targets.Refresh();
        RefreshChoices();
    }

    private async Task ReadAsync(DismImageRef image, bool refresh, CancellationToken cancellationToken)
    {
        IReadOnlyList<ContentRow> rows;
        if (IsInbox)
        {
            var drivers = _session.Mounted is { } mounted ? await _session.Contents.GetAllDriversAsync(mounted, refresh, cancellationToken) : [];
            rows = drivers.Where(d => d.IsInbox && !string.IsNullOrWhiteSpace(d.InfName)).Select(CreateRow).ToList();
        }
        else
        {
            var drivers = await _session.Contents.GetDriversAsync(image, refresh, cancellationToken);
            rows = drivers.Where(d => !d.Inbox && !string.IsNullOrWhiteSpace(d.PublishedName)).Select(CreateRow).ToList();
        }

        cancellationToken.ThrowIfCancellationRequested();
        Show(rows);
    }

    private void Show(IReadOnlyList<ContentRow> rows)
    {
        if ((rows.Count == 0) != (List.AllRows.Count == 0))
        {
            // Sans image, les motifs sont la seule façon de choisir.
            ShowsPatterns = rows.Count == 0;
        }

        SetChoices(rows);
        List.SetRows(rows.OrderBy(r => r.Group, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase));
        RefreshSummary();
    }

    private static ContentRow CreateRow(ImageDriverInfo driver) => new([driver.InfName], driver.InfName)
    {
        Group = DriverClassLabels.For(driver.ClassName),
        Provider = driver.Provider,
        Version = driver.Version,
        SizeBytes = driver.SizeBytes,
        Description = Describe(driver.Date),
        Keywords = [driver.ClassName, driver.Architecture],
        Risk = driver.ClassName is { } name && BootClasses.Contains(name.Trim()) ? BootDriver : null,
    };

    private static ContentRow CreateRow(DriverInfo driver)
    {
        // Le nom d'origine est commun à toutes les images ; le nom publié (oemN.inf) dépend de l'ordre d'installation.
        var original = string.IsNullOrWhiteSpace(driver.OriginalFileName) ? null : WinPath.GetFileName(driver.OriginalFileName);
        return new ContentRow(original is null ? [driver.PublishedName] : [original, driver.PublishedName], original ?? driver.PublishedName)
        {
            PublishedName = driver.PublishedName,
            Group = DriverClassLabels.For(driver.ClassName),
            Provider = driver.ProviderName,
            Version = driver.Version,
            Description = DriverSourceAnalyzer.ParseDate(driver.Date) is { } date ? Describe(date) : driver.Date,
            Keywords = [driver.ClassName, driver.OriginalFileName],
            Risk = driver.BootCritical == true ? BootDriver : null,
        };
    }

    private static string? Describe(DateOnly? date) => date?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private void Apply(IReadOnlyList<ContentRow> rows, RowAction action)
    {
        if (action == RowAction.Remove && !Confirm(rows.Where(r => r.Risk is not null && r.IsRemoved != true).ToList()))
        {
            return;
        }

        foreach (var row in rows)
        {
            if (action == RowAction.Remove)
            {
                PatternEditing.Include(Current, row.Names, List.AllRows.Select(r => r.Names));
            }
            else
            {
                PatternEditing.Exclude(Current, row.Names);
            }
        }

        _changed();
        RefreshChoices();
    }

    private bool Confirm(IReadOnlyList<ContentRow> boot) =>
        boot.Count == 0
        || !_session.Settings.ConfirmRiskyRemovals
        || _dialogs.Confirm("Retirer des pilotes de démarrage", $"{IntegrationText.Join(boot.Select(r => r.Name).ToList())}\n\nCertains PC ne démarreront plus. Continuer ?", isDanger: true);

    private void OnPatternsChanged()
    {
        _changed();
        RefreshChoices();
    }

    private void OnTargetsChanged()
    {
        _changed();
        OnPropertyChanged(nameof(TargetNotice));
        TargetsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Relit les choix du preset.</summary>
    private void RefreshChoices()
    {
        if (!Patterns.Items.SequenceEqual(Current))
        {
            Patterns.Reload();
        }

        OnPropertyChanged(nameof(PatternsHeader));
        OnPropertyChanged(nameof(TargetNotice));
        SetChoices(List.AllRows);
        List.Refresh();
        RefreshSummary();
    }

    private void SetChoices(IEnumerable<ContentRow> rows)
    {
        // Même résultat que le plan : le niveau ou une fonction protégée peut garder un pilote que le preset retire.
        var outcome = new RemovalOutcome(_session.Preset, _removals.Bundles);
        var list = IsInbox ? RemovalList.InboxDrivers : RemovalList.Drivers;
        foreach (var row in rows)
        {
            var hit = PatternEditing.Find(Current, row.Names);
            var verdict = hit.State != PatternState.Matched ? default
                : outcome.Apply(new RemovalVerdict(RemovalState.Removed, hit.Pattern), new RemovalTarget([row.Names[0]], [RemovalListEditor.Unit(row.Names[0], [.. row.Names])]), list);
            if (verdict.Reason is { } reason)
            {
                (row.Choice, row.ChoiceText, row.ChoiceDetail, row.Warning) = (RowChoice.Kept, reason, hit.Pattern, null);
                continue;
            }

            row.Choice = hit.State switch
            {
                PatternState.Matched => RowChoice.Removed,
                PatternState.Kept => RowChoice.Kept,
                _ => RowChoice.None,
            };
            row.ChoiceText = hit.State switch
            {
                PatternState.Matched => "À retirer",
                PatternState.Kept => "Conservé",
                _ => null,
            };
            row.ChoiceDetail = hit.Pattern;
            row.Warning = row.Risk;
        }
    }

    private void RefreshSummary()
    {
        var rows = List.AllRows;
        var removed = rows.Where(r => r.Choice == RowChoice.Removed).ToList();
        var size = removed.Sum(r => r.SizeBytes ?? 0);
        Summary = rows.Count == 0 ? string.Empty
            : IntegrationText.Count(rows.Count, "pilote")
                + (removed.Count == 0 ? string.Empty : $", {removed.Count} à retirer")
                + (size == 0 ? string.Empty : $" ({IntegrationText.Size(size)})");
        Notice = rows.Count > 0 && PatternEditing.Unmatched(Current, rows.Select(r => r.Names).ToList()) is { Count: > 0 } unmatched
            ? $"Sans effet sur l'image : {IntegrationText.Join(unmatched)}"
            : null;
    }
}
