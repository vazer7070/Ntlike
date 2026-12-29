using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Registry;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Réglages montrés par la page « Réglages ».</summary>
public enum TweakFilter
{
    /// <summary>Valables pour la build et l'édition visées, et ceux du preset.</summary>
    Applicable,
    All,
    Recommended,
    Applied,

    /// <summary>L'image fixe une autre valeur que le réglage.</summary>
    OtherValue,
    Modified,
    Favorites,

    /// <summary>Choix que l'image n'a pas encore.</summary>
    Different,
}

/// <summary>
/// Page « Réglages » : réglages de registre du catalogue, à appliquer ou à désactiver, avec leur état dans l'image et leurs valeurs
/// modifiables. Écrit <c>registry.tweaks</c>, et <c>registry.operations</c> pour les réglages désactivés ou personnalisés.
/// </summary>
public sealed partial class TweaksViewModel : PageViewModel
{
    public const string AllCategories = "Toutes les catégories";

    private readonly IDialogService _dialogs;
    private readonly IMessenger _messenger;
    private readonly PresetSectionValidator _validator;
    private readonly ImageRegistryReader _registry;
    private readonly TweakCatalog _catalog = TweakCatalog.Default;
    private readonly LatestTask _reading = new();
    private readonly List<TweakRow> _all = [];
    private Dictionary<string, OfflineRegistryKey?> _imageKeys = new(StringComparer.OrdinalIgnoreCase);
    private ILookup<string, IssueNote> _warnings = Enumerable.Empty<IssueNote>().ToLookup(n => n.Message);
    private bool _isActive;

    public TweaksViewModel(ProjectSession session, IDialogService dialogs, IMessenger messenger, PresetSectionValidator validator, ImageRegistryReader registry)
        : base(session)
    {
        _dialogs = dialogs;
        _messenger = messenger;
        _validator = validator;
        _registry = registry;
        session.PresetReplaced += (_, _) => Reload();
        session.PropertyChanged += OnSessionPropertyChanged;
        session.Contents.Invalidated += (_, _) => ReadImage();
        Reload();
    }

    public override string Title => "Réglages";

    public override string Glyph => "\uE9E9";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 10;

    public static IReadOnlyList<Choice<TweakFilter>> FilterChoices { get; } = ListFilters.With(
    [
        new(TweakFilter.Applicable, "Applicables"),
        new(TweakFilter.All, "Tous"),
        new(TweakFilter.Recommended, "Recommandés"),
        new(TweakFilter.Applied, "Déjà appliqués"),
        new(TweakFilter.OtherValue, "Autre valeur dans l'image"),
    ], TweakFilter.Modified, TweakFilter.Favorites, TweakFilter.Different);

    public static IReadOnlyList<Choice<RiskLevel?>> RiskChoices { get; } =
    [
        new(null, "Tous les risques"),
        new(RiskLevel.Safe, "Sûr"),
        new(RiskLevel.Caution, "Prudence"),
        new(RiskLevel.Risky, "Risqué"),
        new(RiskLevel.Dangerous, "Dangereux"),
    ];

    public IReadOnlyList<Choice<TweakFilter>> Filters => FilterChoices;

    public IReadOnlyList<Choice<RiskLevel?>> Risks => RiskChoices;

    public FavoriteList Favorites => Session.Favorites["tweaks"];

    /// <summary>Réglages affichés.</summary>
    public RowList<TweakRow> Rows { get; } = [];

    /// <summary>Tous les réglages, identifiants inconnus du preset compris.</summary>
    public IReadOnlyList<TweakRow> AllRows => _all;

    public ObservableCollection<string> Categories { get; } = [AllCategories];

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string? _selectedCategory = AllCategories;

    [ObservableProperty]
    private Choice<RiskLevel?>? _selectedRisk = RiskChoices[0];

    [ObservableProperty]
    private TweakFilter _filter = TweakFilter.Applicable;

    [ObservableProperty]
    private TweakRow? _selectedRow;

    /// <summary>Lignes sélectionnées, fournies par la vue.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand), nameof(RevertCommand), nameof(ResetCommand))]
    private IReadOnlyList<TweakRow> _selection = [];

    /// <summary>Détail du réglage sélectionné, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsHeader))]
    [NotifyCanExecuteChangedFor(nameof(CopyToRegistryCommand))]
    private TweakDetails? _details;

    /// <summary>Titre du détail repliable (fenêtre étroite).</summary>
    public string DetailsHeader => Details?.Row.Name ?? "Détail";

    /// <summary>Registre de l'image illisible, ou null.</summary>
    [ObservableProperty]
    private string? _error;

    /// <summary>L'état dans l'image est connu.</summary>
    [ObservableProperty]
    private bool _hasImageState;

    public string Summary
    {
        get
        {
            var applied = _all.Count(r => r.IsApplied);
            var reverted = _all.Count(r => r.IsReverted);
            return $"{Rows.Count} affichés, {applied} à appliquer" + (reverted == 0 ? string.Empty : $", {reverted} à désactiver");
        }
    }

    /// <summary>Fin de la lecture de l'image en cours.</summary>
    internal Task Reading => _reading.Completion;

    public override Task OnActivatedAsync()
    {
        _isActive = true;
        RefreshChoices();
        ReadImage();
        return Reading;
    }

    public override void OnDeactivated()
    {
        _isActive = false;
        StopReading();
    }

    /// <summary>Relit le preset (chargement, nouveau preset).</summary>
    public void Reload()
    {
        var selected = SelectedRow?.Id;
        _all.Clear();
        _all.AddRange(_catalog.Entries.Select(e => new TweakRow(e.Id, e, Choose)));
        _all.AddRange(Tweaks
            .Where(id => !string.IsNullOrWhiteSpace(id) && !_catalog.Contains(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(id => new TweakRow(id, null, Choose)));
        _warnings = ReadWarnings();
        RefreshCategories();
        RefreshChoices();
        RefreshStates();
        SelectedRow = (selected is null ? null : Find(selected)) is { } row && Rows.Contains(row) ? row : Rows.FirstOrDefault();
    }

    public TweakRow? Find(string id) => _all.FirstOrDefault(r => TweakChoices.SameId(id, r.Id));

    /// <summary>Applique les réglages recommandés pour l'édition visée.</summary>
    [RelayCommand(CanExecute = nameof(CanSelectRecommended))]
    private void Recommended() => ChooseAll(MissingRecommended().ToList(), TweakChoice.Apply);

    private bool CanSelectRecommended() => MissingRecommended().Any();

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Apply() => ChooseAll(Selection, TweakChoice.Apply);

    [RelayCommand(CanExecute = nameof(CanRevert))]
    private void Revert() => ChooseAll(Selection.Where(r => r.CanRevert).ToList(), TweakChoice.Revert);

    /// <summary>Retire la sélection du preset.</summary>
    [RelayCommand(CanExecute = nameof(CanReset))]
    private void Reset() => ChooseAll(Selection, TweakChoice.None);

    /// <summary>Barre d'espace : applique la sélection, ou la retire si elle est déjà appliquée.</summary>
    [RelayCommand]
    private void ToggleSelection() => ChooseAll(Selection, Selection.All(r => r.IsApplied) ? TweakChoice.None : TweakChoice.Apply);

    /// <summary>Copie les opérations du réglage dans la page « Registre », où elles s'appliquent à toutes les éditions.</summary>
    [RelayCommand(CanExecute = nameof(CanCopyToRegistry))]
    private void CopyToRegistry()
    {
        if (SelectedRow is not { Entry: { } entry } row)
        {
            return;
        }

        // Le script du réglage n'a pas d'équivalent dans la page « Registre » : un réglage qui en a un reste appliqué.
        var operations = TweakChoices.ToOperations(entry, Details!.Lines.Select(l => l.ToOperation()));
        TweakChoices.Set(Session.Preset, row.Id, entry, TweakChoice.None);
        TweakChoices.Set(Session.Preset, row.Id, entry, entry.HasOnlinePart ? TweakChoice.Apply : TweakChoice.None);
        Session.Preset.Registry.Operations.AddRange(operations);
        AfterChange();
        _messenger.Send(new NavigateToPageNamedRequest(nameof(RegistryViewModel)));
    }

    private bool CanCopyToRegistry() => Details is { Lines.Count: > 0 };

    private bool HasSelection() => Selection.Count > 0;

    private bool CanRevert() => Selection.Any(r => r.CanRevert);

    private bool CanReset() => Selection.Any(r => r.IsChosen);

    private List<string> Tweaks => Session.Preset.Registry.Tweaks;

    private IEnumerable<TweakRow> MissingRecommended() => _all.Where(r => r is { Entry.Recommended: true, IsApplicable: true, IsChosen: false });

    private void Choose(TweakRow row, TweakChoice choice) => ChooseAll([row], choice);

    private void ChooseAll(IReadOnlyList<TweakRow> rows, TweakChoice choice)
    {
        var risky = rows.Where(r => r.Risk >= RiskLevel.Risky && !r.IsApplied).ToList();
        if (choice == TweakChoice.Apply && risky.Count > 0 && Session.Settings.ConfirmRiskyRemovals
            && !_dialogs.Confirm("Réglages risqués", string.Join('\n', risky.Select(r => r.Name)) + "\n\nLes appliquer ?", isDanger: true))
        {
            foreach (var row in rows)
            {
                row.RaiseChoice();
            }

            return;
        }

        var changed = false;
        foreach (var row in rows)
        {
            changed |= TweakChoices.Set(Session.Preset, row.Id, row.Entry, choice);
        }

        if (changed)
        {
            AfterChange();
        }
    }

    private void AfterChange()
    {
        Session.MarkDirty();
        RefreshChoices();
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProjectSession.SelectedEdition) or nameof(ProjectSession.Mounted))
        {
            _warnings = ReadWarnings();
            RefreshChoices();
            RefreshStates();
        }
    }

    partial void OnSelectedRowChanged(TweakRow? value) => RefreshDetails();

    public override bool ShowItem(string path, string text)
    {
        (Filter, SelectedCategory, SelectedRisk, SearchText) = (TweakFilter.All, AllCategories, RiskChoices[0], text);
        SelectedRow = Rows.FirstOrDefault(r => r.Id == text) ?? SelectedRow;
        return true;
    }

    partial void OnSearchTextChanged(string value) => Refilter();

    partial void OnSelectedCategoryChanged(string? value) => Refilter();

    partial void OnSelectedRiskChanged(Choice<RiskLevel?>? value) => Refilter();

    partial void OnFilterChanged(TweakFilter value) => Refilter();

    /// <summary>Aligne les lignes sur le preset et l'édition visée.</summary>
    private void RefreshChoices()
    {
        var target = TargetEdition.Of(Session);
        foreach (var row in _all)
        {
            row.Choice = TweakChoices.Get(Session.Preset, row.Id);
            if (row.Entry is { } entry)
            {
                var resolution = entry.Resolve(target?.Build, target);
                row.IsApplicable = resolution.IsApplicable;
                row.Operations = resolution.IsApplicable ? resolution.Operations : entry.Operations;
            }
        }

        foreach (var row in _all)
        {
            row.Warning = WarningsOf(row).FirstOrDefault()?.FullText;
        }

        Refilter();
        RefreshDetails();
        ResetCommand.NotifyCanExecuteChanged();
        RecommendedCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Mises en garde, de la plus gênante à la moins gênante. Rien n'est dit d'un réglage non choisi qui ne s'applique pas.</summary>
    private IEnumerable<IssueNote> WarningsOf(TweakRow row)
    {
        if (row.Entry is not { } entry)
        {
            yield return new IssueNote("Inconnu du catalogue.");
            yield break;
        }

        if (!row.IsApplicable)
        {
            yield return new IssueNote(row.IsApplied ? $"Ignoré : {LimitsOf(entry)}." : $"Prévu pour : {LimitsOf(entry)}.");
        }

        if (row.IsApplied)
        {
            foreach (var other in ConflictsOf(entry).Where(o => o.IsApplied))
            {
                yield return new IssueNote($"Incompatible avec « {other.Name} » : le dernier appliqué l'emporte.");
            }
        }

        if (entry.UcpdProtected)
        {
            yield return new IssueNote("Valeur protégée par UCPD : l'écriture peut échouer depuis un poste en 24H2 ou plus récent.");
        }

        foreach (var warning in _warnings[entry.Id])
        {
            yield return warning;
        }
    }

    private IEnumerable<TweakRow> ConflictsOf(TweakEntry entry) =>
        _all.Where(o => o.Entry is { } other && !ReferenceEquals(other, entry)
            && (entry.Conflicts.Contains(other.Id, StringComparer.OrdinalIgnoreCase) || other.Conflicts.Contains(entry.Id, StringComparer.OrdinalIgnoreCase)));

    private static string LimitsOf(TweakEntry entry)
    {
        var editions = entry.Editions.Count == 0 ? null : TargetEdition.EditionList(entry.Editions);
        return string.Join(", ", new[] { TargetEdition.BuildRange(entry.MinBuild, entry.MaxBuild), editions }.OfType<string>());
    }

    /// <summary>
    /// Avertissements du validateur de presets pour chaque réglage du catalogue et l'édition visée : les règles restent dans
    /// Ntlike.Core, et l'utilisateur les voit avant même de choisir.
    /// </summary>
    private ILookup<string, IssueNote> ReadWarnings()
    {
        var preset = new Preset();
        preset.Registry.Tweaks.AddRange(_catalog.Entries.Select(e => e.Id));
        const string prefix = "registry.tweaks[";
        var target = TargetEdition.Of(Session);
        return _validator.Validate(preset, prefix)
            .Where(i => i.Severity >= IssueSeverity.Warning)
            .Select(i => (Index: int.TryParse(i.Path![prefix.Length..].Split(']')[0], out var index) ? index : -1, Note: IssueNote.Of(i)))
            .Where(i => i.Index >= 0 && i.Index < preset.Registry.Tweaks.Count)
            .Select(i => (Entry: _catalog.Entries[i.Index], i.Note))
            .Where(i => i.Entry.Resolve(target?.Build, target).IsApplicable)
            .ToLookup(i => i.Entry.Id, i => i.Note, StringComparer.OrdinalIgnoreCase);
    }

    private void RefreshCategories()
    {
        var selected = SelectedCategory;
        Categories.Clear();
        foreach (var category in _all.Select(r => r.Category).Distinct(StringComparer.CurrentCulture).Order(StringComparer.CurrentCultureIgnoreCase).Prepend(AllCategories))
        {
            Categories.Add(category);
        }

        SelectedCategory = selected is not null && Categories.Contains(selected) ? selected : AllCategories;
    }

    private void Refilter()
    {
        var terms = ChecklistViewModel.Fold(SearchText).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Rows.ReplaceAll(_all.Where(r =>
            (SelectedCategory is null or AllCategories || r.Category == SelectedCategory)
            && (SelectedRisk?.Value is not { } risk || r.Risk == risk)
            && Filter switch
            {
                TweakFilter.Applicable => r.IsApplicable || r.IsChosen,
                TweakFilter.Modified => r.IsChosen,
                TweakFilter.Favorites => Favorites.Contains(r.Id),
                TweakFilter.Different => ChangesImage(r),
                TweakFilter.Recommended => r.Entry?.Recommended == true,
                TweakFilter.Applied => r.ImageState == TweakImageState.Applied,
                TweakFilter.OtherValue => r.ImageState is TweakImageState.Different or TweakImageState.Partial,
                _ => true,
            }
            && terms.All(t => r.SearchKey.Contains(t, StringComparison.Ordinal))).ToList());
        OnPropertyChanged(nameof(Summary));
    }

    /// <summary>Le choix écrirait autre chose que ce que l'image contient. Ce que l'image ne montre pas n'est pas compté.</summary>
    private bool ChangesImage(TweakRow row)
    {
        var operations = row.Choice switch
        {
            TweakChoice.Apply => row.Operations.Select(o => TweakChoices.FindValue(Session.Preset, o) ?? o),
            TweakChoice.Revert => row.Entry?.GetRevertOperations() ?? [],
            _ => [],
        };
        return operations.Any(o => _imageKeys.TryGetValue(o.Key, out var key) && !RegistryComparison.IsInPlace(o, key));
    }

    private void RefreshDetails()
    {
        if (SelectedRow is not { } row)
        {
            Details = null;
            return;
        }

        var warnings = WarningsOf(row).ToList();
        if (warnings.Count == 0 && !string.IsNullOrWhiteSpace(row.Entry?.ApplyWarning))
        {
            warnings.Add(new IssueNote(row.Entry.ApplyWarning.Trim()));
        }

        Details = new TweakDetails
        {
            Row = row,
            Warnings = warnings,
            Lines = row.Operations.Select(o => new TweakValueLine(o, TweakChoices.FindValue(Session.Preset, o)?.Data, WriteValue)).ToList(),
            OnlineScript = row.Entry is { HasOnlinePart: true } entry ? entry.SetupCompleteScript!.Trim() : null,
        };
        ShowImageData();
    }

    /// <summary>Personnaliser une valeur applique le réglage.</summary>
    private void WriteValue(TweakValueLine line, string? data)
    {
        if (SelectedRow is not { Entry: { } entry } row)
        {
            return;
        }

        // Le détail n'est pas reconstruit : la saisie est en cours dans un de ses champs.
        TweakChoices.Set(Session.Preset, row.Id, entry, TweakChoice.Apply);
        TweakChoices.SetValue(Session.Preset, entry, line.Operation, data);
        Session.MarkDirty();
        row.Choice = TweakChoice.Apply;
        ResetCommand.NotifyCanExecuteChanged();
        RecommendedCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(Summary));
    }

    // ----- État dans l'image -----

    private void ReadImage()
    {
        _imageKeys = new(StringComparer.OrdinalIgnoreCase);
        Error = null;
        if (_isActive && Session.IsMounted)
        {
            _ = _reading.Start(ReadImageAsync);
        }
        else
        {
            StopReading();
            RefreshStates();
        }
    }

    private async Task ReadImageAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            var keys = _all.SelectMany(r => r.Entry?.AllOperations() ?? []).Where(RegistryComparison.CanCompare).Select(o => o.Key)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var read = await ReadKeysAsync(keys, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _imageKeys = read;
            RefreshStates();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Error = $"Registre de l'image illisible : {ex.Message}";
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                IsBusy = false;
            }
        }
    }

    private async Task<Dictionary<string, OfflineRegistryKey?>> ReadKeysAsync(IEnumerable<string> keys, CancellationToken cancellationToken)
    {
        var read = new Dictionary<string, OfflineRegistryKey?>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in keys)
        {
            read[key] = await _registry.ReadAsync(key, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        return read;
    }

    private void StopReading()
    {
        _reading.Cancel();
        IsBusy = false;
    }

    private void RefreshStates()
    {
        HasImageState = _imageKeys.Count > 0;
        foreach (var row in _all)
        {
            var operations = row.Operations.Where(o => _imageKeys.ContainsKey(o.Key)).ToList();
            row.ImageState = RegistryComparison.Compare(operations, k => _imageKeys[k]);
        }

        Refilter();
        ShowImageData();
    }

    private void ShowImageData()
    {
        foreach (var line in Details?.Lines ?? [])
        {
            if (_imageKeys.TryGetValue(line.Operation.Key, out var key))
            {
                line.SetImage(key);
            }
        }
    }
}
