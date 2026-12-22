using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>
/// Pilotes tiers à supprimer de l'image : liste des pilotes de l'image montée (cochés = visés par le preset), motifs libres et
/// images concernées.
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Integrate.DriverRemovalView</c>.</remarks>
public sealed partial class DriverRemovalViewModel : ObservableObject
{
    private readonly ProjectSession _session;
    private readonly IDialogService _dialogs;
    private readonly BusyService _busy;
    private readonly ActivityLog _log;
    private readonly Action _changed;
    private readonly LatestTask _loading = new();
    private readonly DeferredAction _refresh;
    private IReadOnlyList<DriverInfo> _drivers = [];

    /// <param name="changed">Appelé après chaque modification du preset.</param>
    public DriverRemovalViewModel(ProjectSession session, IDialogService dialogs, IMessenger messenger, BusyService busy, ActivityLog log, Action changed)
    {
        _session = session;
        _dialogs = dialogs;
        _busy = busy;
        _log = log;
        _changed = changed;
        _refresh = new DeferredAction(RefreshMatches);
        ImageStatus = new ImageStatusViewModel(session, messenger)
        {
            NotMountedText = "Aucune édition montée : montez-en une sur la page « Source » pour choisir les pilotes dans une liste. Les motifs saisis ici s'appliqueront de toute façon.",
        };
        Checklist = new ChecklistViewModel(ConfirmBootDrivers)
        {
            DetailHeader = "Fournisseur et version",
            EmptyText = "Aucun pilote tiers dans cette image.",
        };
        Checklist.ItemChanged += OnItemChanged;
        Patterns = new StringListEditorViewModel(() => Options.RemoveDrivers, OnPatternsChanged, ValidatePattern)
        {
            Hint = "Nom du fichier INF (netwtw10.inf) ou nom publié (oem12.inf) ; * remplace une suite de caractères.",
            EmptyText = "Aucun pilote à supprimer.",
        };
        Targets = new ImageTargetsViewModel(() => Options.RemoveDriverTargets, value => Options.RemoveDriverTargets = value, OnTargetsChanged);
    }

    public ImageStatusViewModel ImageStatus { get; }

    /// <summary>Pilotes tiers de l'image montée.</summary>
    public ChecklistViewModel Checklist { get; }

    /// <summary>Noms et motifs à supprimer (contenu du preset).</summary>
    public StringListEditorViewModel Patterns { get; }

    /// <summary>Images dont les pilotes sont supprimés.</summary>
    public ImageTargetsViewModel Targets { get; }

    /// <summary>Lecture de l'image en cours.</summary>
    [ObservableProperty]
    private bool _isLoading;

    /// <summary>La liste des pilotes de l'image est affichée.</summary>
    [ObservableProperty]
    private bool _hasImage;

    /// <summary>Lecture de l'image impossible : message, ou null.</summary>
    [ObservableProperty]
    private string? _loadError;

    /// <summary>Remarque sur les motifs (sans effet sur l'image, motif remplacé…), ou null.</summary>
    [ObservableProperty]
    private string? _notice;

    /// <summary>Images ciblées qui ne seront pas traitées, ou null.</summary>
    public string? TargetNotice => Options.RemoveDrivers.Count == 0 ? null : IntegrationText.UnprocessedTargets(Options.RemoveDriverTargets, _session.Preset.BootImage);

    private DriverOptions Options => _session.Preset.Drivers;

    /// <summary>Fin du chargement en cours.</summary>
    internal Task Loading => _loading.Completion;

    /// <summary>Relit le preset.</summary>
    internal void Reload()
    {
        Patterns.Reload();
        Targets.Refresh();
        Notice = null;
        RefreshMatches();
        OnPropertyChanged(nameof(TargetNotice));
    }

    /// <summary>Lit les pilotes de l'image montée (résultat conservé par la session) ; sans image, seuls les motifs restent.</summary>
    internal Task LoadAsync(bool refresh = false) => _loading.Start(async cancellationToken =>
    {
        LoadError = null;
        if (_session.Mounted is not { } mounted)
        {
            IsLoading = false;
            Show([], hasImage: false);
            return;
        }

        IsLoading = true;
        using var operation = _busy.Begin("Lecture des pilotes de l'image montée…");
        try
        {
            var drivers = await _session.Contents.GetDriversAsync(mounted.ImageRef, refresh, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Show(drivers.Where(d => !d.Inbox && !string.IsNullOrWhiteSpace(d.PublishedName)).ToList(), hasImage: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            Show([], hasImage: false);
            LoadError = "Les pilotes de l'image n'ont pas pu être lus. " + (ex is DismException { Explanation: { } explanation } ? explanation : ex.Message);
            _log.Warning(LoadError);
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    });

    internal void CancelLoading()
    {
        _loading.Cancel();
        IsLoading = false;
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync(refresh: true);

    private void Show(IReadOnlyList<DriverInfo> drivers, bool hasImage)
    {
        _drivers = drivers;
        HasImage = hasImage;
        Checklist.SetItems(drivers.Select(CreateItem));
        RefreshMatches();
    }

    private static ChecklistItem CreateItem(DriverInfo driver)
    {
        var name = NameToWrite(driver);
        var isBootCritical = driver.BootCritical == true;
        var date = DriverSourceAnalyzer.ParseDate(driver.Date)?.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture) ?? driver.Date;
        return new ChecklistItem(driver.PublishedName, name)
        {
            Category = DriverClassLabels.For(driver.ClassName),
            Risk = isBootCritical ? RiskLevel.Risky : RiskLevel.Safe,
            Description = $"{name} ({driver.PublishedName}){(string.IsNullOrWhiteSpace(date) ? string.Empty : $", daté du {date}")}",
            Notes = isBootCritical
                ? "Pilote nécessaire au démarrage : sans lui, Windows ne démarre plus sur les ordinateurs qui en dépendent."
                : null,
            Detail = string.Join(" · ", new[] { driver.ProviderName, driver.Version }.Where(s => !string.IsNullOrWhiteSpace(s))),
            Keywords = new[] { driver.PublishedName, driver.ClassName, driver.OriginalFileName }.OfType<string>().ToList(),
            Tag = driver,
        };
    }

    /// <summary>Nom écrit dans le preset : le nom d'origine, commun à toutes les images, plutôt que le nom publié (oemN.inf).</summary>
    private static string NameToWrite(DriverInfo driver) =>
        string.IsNullOrWhiteSpace(driver.OriginalFileName) ? driver.PublishedName : WinPath.GetFileName(driver.OriginalFileName);

    private static IReadOnlyList<string> Names(DriverInfo driver) =>
        string.IsNullOrWhiteSpace(driver.OriginalFileName) ? [driver.PublishedName] : [NameToWrite(driver), driver.PublishedName];

    private static string? ValidatePattern(string value) =>
        PatternEditing.FirstError(new Preset { Drivers = new DriverOptions { RemoveDrivers = { value } } }, "drivers.removeDrivers");

    private bool ConfirmBootDrivers(IReadOnlyList<ChecklistItem> items) =>
        !_session.Settings.ConfirmRiskyRemovals
        || _dialogs.Confirm(
            "Supprimer des pilotes de démarrage",
            $"{IntegrationText.Join(items.Select(i => i.Name).ToList())}\n\nSans ces pilotes de stockage ou de démarrage, Windows ne démarre plus sur les ordinateurs qui en dépendent. Les supprimer ?",
            isDanger: true);

    private void OnItemChanged(object? sender, ChecklistItemChangedEventArgs e)
    {
        var driver = (DriverInfo)e.Item.Tag!;
        var patterns = Options.RemoveDrivers;
        Notice = null;
        if (e.IsChecked)
        {
            if (!patterns.Any(p => !string.IsNullOrWhiteSpace(p) && Names(driver).Any(n => Wildcard.IsMatch(n, p.Trim()))))
            {
                patterns.Add(NameToWrite(driver));
            }
        }
        else if (PatternEditing.Exclude(patterns, driver, _drivers, Names) is { Count: > 0 } replaced)
        {
            Notice = $"Motif remplacé par les noms des pilotes restants de cette image : {string.Join(", ", replaced)}.";
        }

        _changed();
        _refresh.Request();
    }

    private void OnPatternsChanged()
    {
        Notice = null;
        _changed();
        RefreshMatches();
    }

    private void OnTargetsChanged()
    {
        _changed();
        OnPropertyChanged(nameof(TargetNotice));
    }

    /// <summary>Coche les pilotes visés par le preset, comme le fera l'exécution.</summary>
    private void RefreshMatches()
    {
        Patterns.Reload();
        OnPropertyChanged(nameof(TargetNotice));
        if (!HasImage)
        {
            return;
        }

        var action = new RemoveDriversAction(_session.Mounted?.MountDirectory ?? string.Empty, Options.RemoveDrivers);
        var matches = DismPatternMatcher.Match(action, _drivers);
        var patterns = matches.ToDictionary(m => m.Name, m => m.Pattern, StringComparer.OrdinalIgnoreCase);
        foreach (var item in Checklist.AllItems)
        {
            item.StatusNote = patterns.TryGetValue(item.Id, out var pattern) && Wildcard.HasWildcards(pattern) ? $"Visé par le motif {pattern}" : null;
        }

        Checklist.SetChecked(item => patterns.ContainsKey(item.Id));
        if (Notice is null && DismPatternMatcher.UnmatchedPatterns(action, matches) is { Count: > 0 } unmatched)
        {
            Notice = $"Sans effet sur l'image montée : {IntegrationText.Join(unmatched)}.";
        }
    }
}
