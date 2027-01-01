using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Registry;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels.Registry;
using Ntlike.App.ViewModels.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Components.Dependencies;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Services montrés par la page « Services ».</summary>
public enum ServiceFilter
{
    /// <summary>Services, sans les pilotes ni ceux que l'image n'a pas.</summary>
    Services,
    Drivers,
    Suggested,

    /// <summary>Services du catalogue que l'image n'a pas.</summary>
    Missing,
    All,
    Modified,
    Favorites,

    /// <summary>Choix que l'image n'a pas encore.</summary>
    Different,
}

/// <summary>
/// Page « Services » : services de l'image, du catalogue et du preset, à changer de mode ou à supprimer, et services à créer. Écrit
/// <c>services.changes</c>, <c>services.remove</c> et <c>additions.services</c>.
/// </summary>
public sealed partial class ServicesViewModel : PageViewModel
{
    public const string AllCategories = "Toutes les catégories";

    /// <summary>Étiquette du catalogue pour une désactivation à n'envisager que sur demande : jamais proposée en lot.</summary>
    private const string OptInTag = "opt-in";

    private readonly IDialogService _dialogs;
    private readonly PresetSectionValidator _validator;
    private readonly RemovalCatalogs _removals;
    private readonly ServiceCatalog _catalog = ServiceCatalog.Default;
    private readonly LatestTask _reading = new();
    private readonly LatestTask _linking = new();
    private readonly List<ServiceRow> _all = [];
    private readonly List<string> _added = [];
    private IReadOnlyList<ImageServiceInfo> _image = [];
    private IReadOnlyList<string> _bundled = [];
    private bool _isActive;
    private RemovalOutcome _outcome;
    private ServiceNeeds? _needs;
    private ImageDependencies _dependencies = ImageDependencies.Catalog;
    private IReadOnlyList<ServiceRow> _subject = [];

    public ServicesViewModel(ProjectSession session, IDialogService dialogs, IMessenger messenger, PresetSectionValidator validator, RemovalCatalogs removals)
        : base(session)
    {
        _dialogs = dialogs;
        _validator = validator;
        _removals = removals;
        _outcome = new RemovalOutcome(Session.Preset, removals.Bundles);
        Links = new DependencyPanelViewModel(RemoveToo, KeepCauses, Cut);
        ImageStatus = new ImageStatusViewModel(session, messenger);
        Patterns = new StringListEditorViewModel(() => Session.Preset.Services.Remove, OnPatternsChanged) { EmptyText = "Aucun motif" };
        ReloadWithPreset(Reload);
        session.PropertyChanged += OnSessionPropertyChanged;
        session.Contents.Invalidated += (_, _) => ReadImage();
        Reload();
    }

    public override string Title => "Services";

    public override string Glyph => "\uE9F5";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 20;

    public static IReadOnlyList<Choice<ServiceFilter>> FilterChoices { get; } = ListFilters.With(
    [
        new(ServiceFilter.Services, "Services"),
        new(ServiceFilter.Drivers, "Pilotes"),
        new(ServiceFilter.Suggested, "Conseillés"),
        new(ServiceFilter.Missing, "Absents de l'image"),
        new(ServiceFilter.All, "Tous"),
    ], ServiceFilter.Modified, ServiceFilter.Favorites, ServiceFilter.Different);

    public IReadOnlyList<Choice<ServiceFilter>> Filters => FilterChoices;

    public FavoriteList Favorites => Session.Favorites["services"];

    public ImageStatusViewModel ImageStatus { get; }

    [ObservableProperty]
    private int _selectedTab;

    /// <summary>Services affichés.</summary>
    public RowList<ServiceRow> Rows { get; } = [];

    /// <summary>Tous les services.</summary>
    public IReadOnlyList<ServiceRow> AllRows => _all;

    public ObservableCollection<string> Categories { get; } = [AllCategories];

    /// <summary>Recherche ; aussi le nom court d'un service à ajouter à la liste.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddServiceCommand))]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string? _selectedCategory = AllCategories;

    [ObservableProperty]
    private ServiceFilter _filter = ServiceFilter.Services;

    [ObservableProperty]
    private ServiceRow? _selectedRow;

    /// <summary>Lignes sélectionnées, fournies par la vue.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand), nameof(DisableCommand), nameof(KeepCommand), nameof(ResetCommand))]
    private IReadOnlyList<ServiceRow> _selection = [];

    /// <summary>Services de l'image illisibles, ou null.</summary>
    [ObservableProperty]
    private string? _error;

    /// <summary>Liens du service choisi, et ce que son retrait empêche de fonctionner.</summary>
    public DependencyPanelViewModel Links { get; }

    /// <summary>Faux si le niveau de retrait exclut la suppression d'un service.</summary>
    public bool AllowsRemoval => EffectiveRemovals.Allows(Session.Preset.Components.Level, RemovalList.Services);

    /// <summary>Motifs de <c>services.remove</c>.</summary>
    public StringListEditorViewModel Patterns { get; }

    /// <summary>Services à créer.</summary>
    public ObservableCollection<ServiceAdditionRow> Additions { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveAdditionCommand), nameof(DuplicateAdditionCommand))]
    private ServiceAdditionRow? _selectedAddition;

    public string Summary
    {
        get
        {
            var changed = _all.Count(r => r.Mode is not null || r.DisablingBundle is not null);
            var removed = _all.Count(r => r.IsRemoved);
            return $"{Rows.Count} affichés, {changed} modifiés, {removed} supprimés";
        }
    }

    /// <summary>Fin de la lecture de l'image en cours.</summary>
    internal Task Reading => Task.WhenAll(_reading.Completion, _linking.Completion);

    /// <summary>La validation et les ensembles dépendent d'autres pages : ils sont relus à l'affichage.</summary>
    public override Task OnActivatedAsync()
    {
        _isActive = true;
        if (_bundled.SequenceEqual(BundledNames()))
        {
            RefreshChoices();
        }
        else
        {
            BuildRows();
        }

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
        StatusMessage = null;
        _added.Clear();
        Patterns.NewItem = string.Empty;
        Patterns.Reload();
        BuildRows();
        Additions.Clear();
        foreach (var addition in PresetAdditions)
        {
            Additions.Add(new ServiceAdditionRow(addition, OnAdditionEdited));
        }

        SelectedAddition = Additions.FirstOrDefault();
        ValidateAdditions();
    }

    // ----- Services existants -----

    /// <summary>Applique les modes conseillés des services sans risque qui ne sont pas encore modifiés.</summary>
    [RelayCommand(CanExecute = nameof(CanApplySuggestions))]
    private void ApplySuggestions()
    {
        foreach (var row in Suggestions().ToList())
        {
            WriteMode(row.Name, row.Entry!.SuggestedStartMode);
        }

        AfterChange();
    }

    private bool CanApplySuggestions() => Suggestions().Any();

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Disable() => ChangeModes(Selection, ServiceStartMode.Disabled);

    /// <summary>Supprime la sélection de l'image.</summary>
    [RelayCommand(CanExecute = nameof(CanRemove))]
    private void Remove() => ChangeRemovals(Selection, true);

    /// <summary>Protège la sélection de tout motif et de tout ensemble.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Keep()
    {
        EditRemovals(Selection, RemovalListEditor.KeepAll);
        AfterChange();
    }

    /// <summary>Retire du preset les choix faits sur la sélection.</summary>
    [RelayCommand(CanExecute = nameof(CanReset))]
    private void Reset()
    {
        foreach (var row in Selection)
        {
            WriteMode(row.Name, null);
            ServiceDependencies.Restore(Session.Preset, row.Name);
        }

        EditRemovals(Selection, RemovalListEditor.Restore);
        AfterChange();
    }

    /// <summary>Ajoute à la liste un service que ni l'image ni le catalogue ne connaissent, désactivé.</summary>
    [RelayCommand(CanExecute = nameof(CanAddService))]
    private void AddService()
    {
        var name = SearchText.Trim();
        _added.Add(name);
        WriteMode(name, ServiceStartMode.Disabled);
        SearchText = string.Empty;
        SelectedCategory = AllCategories;
        BuildRows();
        SelectedRow = Rows.FirstOrDefault(r => SameName(r.Name, name));
    }

    private bool CanAddService() => ServiceCatalog.IsValidServiceName(SearchText.Trim()) && !Wildcard.HasWildcards(SearchText) && !_all.Any(r => SameName(r.Name, SearchText));

    private bool HasSelection() => Selection.Count > 0;

    private bool CanRemove() => HasSelection() && AllowsRemoval;

    private bool CanReset() => Selection.Any(r => r.IsChosen || r.IsKept);

    private List<ServiceChange> Changes => Session.Preset.Services.Changes;

    private static bool SameName(string? a, string? b) => string.Equals((a ?? string.Empty).Trim(), (b ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);

    private IEnumerable<ServiceRow> Suggestions() =>
        _all.Where(r => !r.IsChosen && !r.IsKept && r is { Entry: { SuggestedStartMode: { } mode, Risk: RiskLevel.Safe } entry } && r.CurrentMode != mode
            && !entry.Tags.Contains(OptInTag) && (_image.Count == 0 || r.Image is not null));

    private void ChangeModes(IReadOnlyList<ServiceRow> rows, ServiceStartMode? mode)
    {
        _subject = rows;
        if (mode == ServiceStartMode.Disabled && !Confirm(rows, "Les désactiver ?"))
        {
            return;
        }

        foreach (var row in rows)
        {
            WriteMode(row.Name, mode);
        }

        AfterChange();
    }

    private void ChangeRemovals(IReadOnlyList<ServiceRow> rows, bool remove)
    {
        _subject = rows;
        if (remove && !Confirm(rows, "Les supprimer ?"))
        {
            return;
        }

        EditRemovals(rows, remove ? RemovalListEditor.Remove : RemovalListEditor.Restore);
        AfterChange();
    }

    /// <summary>Modifie <c>services.remove</c> avec les règles des pages « Alléger ».</summary>
    private void EditRemovals(
        IReadOnlyList<ServiceRow> rows,
        Func<List<string>, IReadOnlyList<RemovalTarget>, IReadOnlyList<RemovalUnit>, IReadOnlyList<BundlePatterns>, bool> edit)
    {
        var universe = _all.Select(r => r.Target.Units[0]).ToList();
        var bundles = RemovalCatalogs.PatternsOf(_removals.Active(Session.Preset), b => b.RemoveServices);
        foreach (var row in rows)
        {
            edit(Session.Preset.Services.Remove, [row.Target], universe, IsStarted(row.Name) ? [] : bundles);
        }
    }

    /// <summary>Le preset règle le démarrage du service : les ensembles ne le suppriment pas.</summary>
    private bool IsStarted(string name) => Changes.LastOrDefault(c => SameName(c?.Name, name)) is { StartMode: not ServiceStartMode.Disabled };

    /// <summary>Confirmation des services risqués, si l'utilisateur l'a demandée dans les réglages de NTLike.</summary>
    private bool Confirm(IReadOnlyList<ServiceRow> rows, string question)
    {
        var risky = rows.Where(r => r.Risk >= RiskLevel.Risky).ToList();
        if (risky.Count == 0 || !Session.Settings.ConfirmRiskyRemovals
            || _dialogs.Confirm("Services sensibles", string.Join('\n', risky.Select(r => $"{r.DisplayName} ({r.Name})")) + "\n\n" + question, isDanger: true))
        {
            return true;
        }

        foreach (var row in rows)
        {
            row.RaiseChoice();
        }

        return false;
    }

    /// <summary>La dernière modification d'un même service l'emporte, comme à la planification.</summary>
    private void WriteMode(string name, ServiceStartMode? mode)
    {
        var index = Changes.FindIndex(c => c is not null && SameName(c.Name, name));
        Changes.RemoveAll(c => c is not null && SameName(c.Name, name));
        if (mode is { } value)
        {
            Changes.Insert(index < 0 ? Changes.Count : Math.Min(index, Changes.Count), new ServiceChange { Name = name.Trim(), StartMode = value });
        }
    }

    private void AfterChange()
    {
        Session.MarkDirty();
        Patterns.Reload();
        RefreshChoices();
    }

    private void OnPatternsChanged()
    {
        Session.MarkDirty();
        BuildRows();
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProjectSession.SelectedEdition) or nameof(ProjectSession.Mounted))
        {
            RefreshDefaults();
            RefreshChoices();
        }
    }

    /// <summary>Réunit les services de l'image, du catalogue et du preset.</summary>
    private void BuildRows()
    {
        var selected = SelectedRow?.Name;
        var image = _image.DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        var dependents = _image.SelectMany(s => s.Dependencies.Select(d => (Required: d, s.Name)))
            .ToLookup(p => p.Required, p => p.Name, StringComparer.OrdinalIgnoreCase);
        _bundled = BundledNames();
        _subject = [];
        var names = _image.Select(s => s.Name)
            .Concat(_catalog.Entries.Select(e => e.ServiceName))
            .Concat(Changes.Where(c => c is not null).Select(c => (c.Name ?? string.Empty).Trim()))
            .Concat(Session.Preset.Services.Remove.Where(p => !string.IsNullOrWhiteSpace(p) && !RemovalPatterns.IsKeep(p) && !Wildcard.HasWildcards(p)).Select(RemovalPatterns.Bare))
            .Concat(ServiceDependencies.Of(Session.Preset).Select(r => r.Service))
            .Concat(_added)
            .Concat(_image.Count == 0 ? _bundled : [])
            .Distinct(StringComparer.OrdinalIgnoreCase);
        _needs = _image.Count == 0 ? null : new ServiceNeeds(_image);
        _all.Clear();
        _all.AddRange(names
            .Select(n => new ServiceRow(n, _catalog.FindByServiceName(n), image.GetValueOrDefault(n), (r, m) => ChangeModes([r], m), (r, v) => ChangeRemovals([r], v))
            {
                Dependents = dependents[n].Order(StringComparer.OrdinalIgnoreCase).ToList(),
            })
            .OrderBy(r => r.DisplayName, StringComparer.CurrentCultureIgnoreCase));
        RefreshDefaults();
        RefreshCategories();
        RefreshChoices();
        SelectedRow = Rows.FirstOrDefault(r => selected is not null && SameName(r.Name, selected)) ?? Rows.FirstOrDefault();
    }

    /// <summary>Services nommés par les ensembles cochés.</summary>
    private List<string> BundledNames() =>
        _removals.Active(Session.Preset).SelectMany(b => b.RemoveServices.Concat(b.DisableServices)).Where(n => !Wildcard.HasWildcards(n)).ToList();

    private void RefreshDefaults()
    {
        var isServer = TargetEdition.Of(Session)?.IsServer == true;
        foreach (var row in _all)
        {
            row.DefaultMode = row.Entry?.DefaultStartMode(isServer);
        }
    }

    private RemovalOutcome OutcomeOf(Preset preset) => new(preset, _removals.Bundles, _needs);

    /// <summary>Aligne les lignes sur le preset.</summary>
    private void RefreshChoices()
    {
        var modes = new Dictionary<string, ServiceStartMode>(StringComparer.OrdinalIgnoreCase);
        foreach (var change in Changes.Where(c => c is not null))
        {
            modes[(change.Name ?? string.Empty).Trim()] = change.StartMode;
        }

        var active = _removals.Active(Session.Preset);
        _outcome = OutcomeOf(Session.Preset);
        OnPropertyChanged(nameof(AllowsRemoval));
        RemoveCommand.NotifyCanExecuteChanged();
        var own = new RemovalRules(Session.Preset.Services.Remove, []);
        var all = new RemovalRules(Session.Preset.Services.Remove, RemovalCatalogs.PatternsOf(active, b => b.RemoveServices));
        var cut = ServiceDependencies.Of(Session.Preset).ToDictionary(r => r.Service, r => r.Dependencies, StringComparer.OrdinalIgnoreCase);
        foreach (var row in _all)
        {
            row.RemovedDependencies = cut.GetValueOrDefault(row.Name.Trim()) ?? [];
            row.Mode = modes.TryGetValue(row.Name.Trim(), out var mode) ? mode : null;

            // Un ensemble ne touche ni un service que l'image n'a pas, ni un service dont le preset règle le démarrage.
            var isBundled = _image.Count == 0 || row.Image is not null;
            row.Removal = _outcome.Apply(
                RemovalListEditor.Evaluate(row.Target, isBundled && (row.Mode is null or ServiceStartMode.Disabled) ? all : own), row.Target, RemovalList.Services);
            var disabling = isBundled && row is { Mode: null, Removal.State: RemovalState.None }
                ? active.FirstOrDefault(b => b.DisableServices.Any(s => SameName(s, row.Name)))?.Name
                : null;
            row.KeptReason = disabling is null ? null : _outcome.KeptService(row.Name);
            row.DisablingBundle = row.KeptReason is null ? disabling : null;
        }

        var warnings = ReadWarnings();
        foreach (var row in _all)
        {
            var texts = warnings[row.Name.Trim()].Append(DependencyWarning(row)).OfType<string>().ToList();
            row.Warning = texts.Count == 0 ? null : string.Join(Environment.NewLine, texts);
        }

        Refilter();
        RefreshLinks();
        ApplySuggestionsCommand.NotifyCanExecuteChanged();
        ResetCommand.NotifyCanExecuteChanged();
        AddServiceCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Services encore présents qui ne démarreront plus.</summary>
    private string? DependencyWarning(ServiceRow row)
    {
        if (row.Dependents.Count == 0 || !(row.IsRemoved || row.PlannedMode == ServiceStartMode.Disabled))
        {
            return null;
        }

        var names = row.Dependents.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var broken = _all.Where(r => names.Contains(r.Name) && !r.IsRemoved && !r.RemovedDependencies.Contains(row.Name.Trim(), StringComparer.OrdinalIgnoreCase) && (r.PlannedMode ?? r.CurrentMode) != ServiceStartMode.Disabled).Select(r => r.Name).ToList();
        return broken.Count == 0 ? null
            : $"Ne démarreront plus : {string.Join(", ", broken.Take(4))}" + (broken.Count > 4 ? $"… ({broken.Count})" : string.Empty);
    }

    partial void OnSelectionChanged(IReadOnlyList<ServiceRow> value)
    {
        _subject = value;
        RefreshLinks();
    }

    private void RefreshLinks() =>
        Links.Show(_dependencies.Graph, _subject.SelectMany(ItemsOf).Distinct().ToList(), _outcome, showsLinks: _subject.Count == 1);

    private IReadOnlyList<DependencyItem> ItemsOf(ServiceRow row) => _dependencies.Graph.Find(DependencyKind.Service, row.Name.Trim());

    private void RemoveToo(IReadOnlyList<DependencyItem> items)
    {
        if (DependencyEdits.Remove(Session.Preset, items, _outcome.IsRemoved))
        {
            AfterChange();
        }
    }

    private void Cut(IReadOnlyList<DependencyLink> links)
    {
        if (DependencyEdits.Cut(Session.Preset, links))
        {
            AfterChange();
        }
    }

    private void KeepCauses(IReadOnlyList<DependencyItem> causes)
    {
        DependencyEdits.Keep(Session.Preset, causes, p => OutcomeOf(p).IsRemoved);
        AfterChange();
    }

    private ILookup<string, string> ReadWarnings()
    {
        const string prefix = "services.changes[";
        return _validator.Validate(prefix)
            .Where(i => i.Severity >= IssueSeverity.Warning)
            .Select(i => (Index: int.TryParse(i.Path![prefix.Length..].Split(']')[0], out var index) ? index : -1, Text: IssueNote.Of(i).FullText))
            .Where(i => i.Index >= 0 && i.Index < Changes.Count)
            .ToLookup(i => (Changes[i.Index]?.Name ?? string.Empty).Trim(), i => i.Text, StringComparer.OrdinalIgnoreCase);
    }

    private void RefreshCategories()
    {
        var selected = SelectedCategory;
        var categories = _all.Select(r => r.Category).Distinct(StringComparer.CurrentCulture).Order(StringComparer.CurrentCultureIgnoreCase).Prepend(AllCategories).ToList();
        if (!categories.SequenceEqual(Categories))
        {
            Categories.Clear();
            foreach (var category in categories)
            {
                Categories.Add(category);
            }
        }

        SelectedCategory = selected is not null && Categories.Contains(selected) ? selected : AllCategories;
    }

    public override bool ShowItem(string path, string text)
    {
        (SelectedTab, Filter, SelectedCategory, SearchText) = (0, ServiceFilter.All, AllCategories, text);
        return true;
    }

    partial void OnSearchTextChanged(string value) => Refilter();

    partial void OnSelectedCategoryChanged(string? value) => Refilter();

    partial void OnFilterChanged(ServiceFilter value) => Refilter();

    private void Refilter()
    {
        var linked = _dependencies.Graph.Search(SearchText)?.ToHashSet();
        var terms = linked is null ? ChecklistViewModel.Fold(SearchText).Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
        var hasImage = _image.Count > 0;
        Rows.ReplaceAll(_all.Where(r =>
            (SelectedCategory is null or AllCategories || r.Category == SelectedCategory)
            && Filter switch
            {
                ServiceFilter.Services => !r.IsDriver && (!hasImage || r.Image is not null || r.IsChosen),
                ServiceFilter.Drivers => r.IsDriver && (!hasImage || r.Image is not null || r.IsChosen),
                ServiceFilter.Modified => r.IsChosen,
                ServiceFilter.Favorites => Favorites.Contains(r.Name),
                ServiceFilter.Different => r.Image is { } image && (r.IsRemoved || (r.PlannedMode is { } mode && mode != image.StartMode)),
                ServiceFilter.Suggested => r.Entry?.SuggestedStartMode is not null && (!hasImage || r.Image is not null),
                ServiceFilter.Missing => hasImage && r.Image is null,
                _ => true,
            }
            && (linked is null || ItemsOf(r).Any(linked.Contains))
            && terms.All(t => r.SearchKey.Contains(t, StringComparison.Ordinal))).ToList());
        OnPropertyChanged(nameof(Summary));
    }

    private void ReadImage()
    {
        Error = null;
        if (_isActive && Session.IsMounted)
        {
            _ = _reading.Start(ReadImageAsync);
            _ = _linking.Start(LinkAsync);
            return;
        }

        StopReading();
        if (!Session.IsMounted)
        {
            _dependencies = ImageDependencies.Catalog;
        }

        if (_image.Count > 0)
        {
            _image = [];
            BuildRows();
        }
    }

    private async Task ReadImageAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            var services = await Session.Contents.GetServicesAsync(Session.Mounted!, cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!services.SequenceEqual(_image))
            {
                _image = services;
                BuildRows();
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Error = $"Services de l'image illisibles : {ex.Message}";
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                IsBusy = false;
            }
        }
    }

    /// <summary>Liens entre les éléments de l'image : la liste n'attend pas leur lecture.</summary>
    private async Task LinkAsync(CancellationToken cancellationToken)
    {
        try
        {
            var dependencies = await Session.Contents.GetDependenciesAsync(Session.Mounted!, cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (ReferenceEquals(dependencies, _dependencies))
            {
                return;
            }

            _dependencies = dependencies;
            RefreshLinks();
            if (DependencyGraph.ParseSearch(SearchText) is not null)
            {
                Refilter();
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // Les services sont lus à part : seuls les liens du catalogue restent montrés.
            Error ??= $"Dépendances de l'image illisibles : {ex.Message}";
        }
    }

    private void StopReading()
    {
        _reading.Cancel();
        _linking.Cancel();
        IsBusy = false;
    }

    // ----- Services à créer -----

    [RelayCommand]
    private void AddAddition() => InsertAddition(new ServiceAddition());

    [RelayCommand(CanExecute = nameof(HasSelectedAddition))]
    private void DuplicateAddition()
    {
        if (SelectedAddition is { } row)
        {
            InsertAddition(row.Copy());
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedAddition))]
    private void RemoveAddition()
    {
        if (SelectedAddition is not { } row)
        {
            return;
        }

        var index = Additions.IndexOf(row);
        PresetAdditions.Remove(row.Model);
        Additions.Remove(row);
        SelectedAddition = Additions.Count == 0 ? null : Additions[Math.Min(index, Additions.Count - 1)];
        Session.MarkDirty();
        ValidateAdditions();
    }

    private bool HasSelectedAddition() => SelectedAddition is not null;

    private List<ServiceAddition> PresetAdditions => Session.Preset.Additions.Services;

    private void InsertAddition(ServiceAddition addition)
    {
        var row = new ServiceAdditionRow(addition, OnAdditionEdited);
        PresetAdditions.Add(addition);
        Additions.Add(row);
        SelectedAddition = row;
        Session.MarkDirty();
        ValidateAdditions();
    }

    private void OnAdditionEdited(ServiceAdditionRow row)
    {
        Session.MarkDirty();
        ValidateAdditions();
    }

    private void ValidateAdditions()
    {
        const string prefix = "additions.services[";
        var issues = _validator.Validate(prefix).ToLookup(i => i.Path![prefix.Length..].Split(']')[0], StringComparer.Ordinal);
        for (var i = 0; i < Additions.Count; i++)
        {
            var row = Additions[i];
            row.Issue = issues[i.ToString(System.Globalization.CultureInfo.InvariantCulture)].OrderByDescending(x => x.Severity).FirstOrDefault()
                ?? Missing(row);
        }
    }

    private static ValidationIssue? Missing(ServiceAdditionRow row) =>
        !ServiceCatalog.IsValidServiceName(row.Name.Trim()) ? new ValidationIssue(IssueSeverity.Error, string.Empty, "Nom court à indiquer, sans « \\ » ni « / ».")
        : string.IsNullOrWhiteSpace(row.CommandLine) ? new ValidationIssue(IssueSeverity.Error, string.Empty, "Commande à indiquer.")
        : null;
}
