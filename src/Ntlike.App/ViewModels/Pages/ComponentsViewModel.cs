using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Registry;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Components.Dependencies;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Onglet de la page « Composants ».</summary>
/// <param name="Group">Type affiché ; null = tous.</param>
/// <param name="IsPatterns">Liste des motifs du preset.</param>
/// <param name="IsProtections">Fonctions protégées.</param>
public sealed record ComponentTab(string Label, ComponentGroup? Group, bool IsPatterns = false, bool IsProtections = false)
{
    /// <summary>Vrai pour un onglet qui montre des éléments.</summary>
    public bool IsList => !IsPatterns && !IsProtections;

    public override string ToString() => Label;
}

/// <summary>Lignes affichées.</summary>
public enum ComponentFilter
{
    InImage,
    All,
    Removed,
    Kept,
    Safe,
    Modified,
    Favorites,

    /// <summary>Retraits que l'image n'a pas encore.</summary>
    Different,
}

/// <summary>Retrait des ensembles, applications, capacités, fonctionnalités et paquets de l'image.</summary>
public sealed partial class ComponentsViewModel : PageViewModel, IComponentOwner
{
    private readonly RemovalCatalogs _catalogs;
    private readonly ComponentReader _reader;
    private readonly ImagePathMatcher _paths;
    private readonly ComponentRowFactory _factory;
    private readonly IReadOnlyList<ComponentTab> _allTabs;
    private readonly LatestTask _loading = new();
    private readonly Dictionary<string, long> _pathSizes = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<ComponentRow> _allRows = [];
    private BundleCatalog? _loadedBundles;
    private RemovalOutcome _outcome;
    private ImageDependencies _dependencies = ImageDependencies.Catalog;
    private Dictionary<ComponentRow, IReadOnlyList<DependencyItem>> _items = [];
    private IReadOnlyList<ComponentRow> _subject = [];
    private bool _isActive;
    private bool _isStale = true;

    public ComponentsViewModel(
        ProjectSession session,
        RemovalCatalogs catalogs,
        ComponentReader reader,
        ImagePathMatcher paths,
        PresetSectionValidator validator,
        IMessenger messenger)
        : base(session)
    {
        _catalogs = catalogs ?? throw new ArgumentNullException(nameof(catalogs));
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _factory = new ComponentRowFactory(this);
        _allTabs = [.. Tabs];
        _selectedTab = Tabs[0];
        _outcome = new RemovalOutcome(Session.Preset, _catalogs.Bundles);
        Protections = new ProtectionListViewModel(() => Session.Preset, Changed);
        Links = new DependencyPanelViewModel(RemoveToo, KeepCauses, Cut);
        ImageStatus = new ImageStatusViewModel(session, messenger);
        Patterns = new PatternListViewModel(
            ComponentGroups.All.Select(g => new PatternSource(
                ComponentGroups.Label(g),
                ComponentGroups.PropertyPath(g),
                () => ComponentGroups.ListOf(Session.Preset, g),
                Example(g),
                (pattern, _) => Task.FromResult(CountMatches(g, pattern)))).ToList(),
            validator,
            Changed);
        ReloadWithPreset(Refresh);
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ProjectSession.Mounted) or nameof(ProjectSession.SelectedEdition))
            {
                Invalidate();
            }
        };
        messenger.Register<ComponentsViewModel, ImageContentsChanged>(this, static (page, _) => page.Invalidate());
        BuildRows(null);
    }

    public override string Title => "Composants";

    public override string Glyph => "\uE74C";

    public override NavGroup Group => NavGroup.Remove;

    public override int Order => 10;

    public ImageStatusViewModel ImageStatus { get; }

    /// <summary>Onglets, sans ceux que le niveau exclut.</summary>
    public ObservableCollection<ComponentTab> Tabs { get; } =
    [
        new("Tout", null),
        new("Ensembles", ComponentGroup.Bundle),
        new("Applications", ComponentGroup.Appx),
        new("Système", ComponentGroup.SystemApp),
        new("Capacités", ComponentGroup.Capability),
        new("Fonctionnalités", ComponentGroup.Feature),
        new("Paquets", ComponentGroup.Package),
        new("Motifs", null, IsPatterns: true),
        new("Protections", null, IsProtections: true),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsType))]
    private ComponentTab _selectedTab;

    /// <summary>La colonne « Type » n'a d'intérêt que toutes listes confondues.</summary>
    public bool ShowsType => SelectedTab is { Group: null, IsList: true };

    public IReadOnlyList<Choice<ComponentFilter>> Filters { get; } = ListFilters.With(
    [
        new(ComponentFilter.InImage, "Dans l'image"),
        new(ComponentFilter.All, "Tout"),
        new(ComponentFilter.Removed, "Retirés"),
        new(ComponentFilter.Kept, "Conservés"),
        new(ComponentFilter.Safe, "Sans risque"),
    ], ComponentFilter.Modified, ComponentFilter.Favorites, ComponentFilter.Different);

    public FavoriteList Favorites => Session.Favorites["components"];

    [ObservableProperty]
    private ComponentFilter _filter = ComponentFilter.InImage;

    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>Lignes affichées (onglet, filtre et recherche).</summary>
    public BulkCollection<ComponentRow> Rows { get; } = [];

    /// <summary>Lignes sélectionnées, fournies par la vue.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    [NotifyCanExecuteChangedFor(nameof(KeepCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleSelectionCommand))]
    private IReadOnlyList<ComponentRow> _selection = [];

    /// <summary>« 3 ensembles, 34 éléments retirés, 1,2 Go ».</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>Taille connue de ce qui est retiré, ou null.</summary>
    [ObservableProperty]
    private long? _removedSize;

    /// <summary>« 3 sélectionnés, 240 Mo », dès deux lignes.</summary>
    [ObservableProperty]
    private string? _selectionSummary;

    /// <summary>Taille connue de la sélection, ou null.</summary>
    [ObservableProperty]
    private long? _selectionSize;

    /// <summary>Listes de l'image illisibles.</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _errors = [];

    /// <summary>Motifs écrits dans le preset.</summary>
    public PatternListViewModel Patterns { get; }

    /// <summary>Fonctions protégées.</summary>
    public ProtectionListViewModel Protections { get; }

    /// <summary>Liens de la ligne choisie, et ce que son retrait empêche de fonctionner.</summary>
    public DependencyPanelViewModel Links { get; }

    public IReadOnlyList<Choice<RemovalLevel>> Levels { get; } =
        new[] { RemovalLevel.Native, RemovalLevel.KeepUpdates, RemovalLevel.Unlimited }.Select(l => new Choice<RemovalLevel>(l, EffectiveRemovals.LabelOf(l))).ToList();

    /// <summary>Retraits proposés et faits.</summary>
    public RemovalLevel Level
    {
        get => Options.Level;
        set
        {
            if (Options.Level != value)
            {
                Options.Level = value;
                Changed();
                RefreshLevel();
                ApplyFilter();
            }
        }
    }

    /// <summary>« 12 retraits dépassent ce niveau : ils ne sont pas faits. », ou null.</summary>
    [ObservableProperty]
    private string? _levelNote;

    [ObservableProperty]
    private string? _levelDetail;

    /// <summary>Faux si le niveau garde le magasin de composants et ses paquets.</summary>
    public bool AllowsPackages => EffectiveRemovals.Allows(Level, RemovalList.Packages);

    /// <summary>Faux au niveau « Natif » : les anciennes versions d'applications ne sont pas retirées.</summary>
    public bool AllowsOldApps => EffectiveRemovals.AllowsOldApps(Level);

    private ComponentOptions Options => Session.Preset.Components;

    private int? Build => (Session.Mounted?.Info ?? Session.SelectedEdition)?.Build;

    /// <summary>Supprime les fichiers des fonctionnalités désactivées.</summary>
    public bool RemoveFeaturePayload
    {
        get => Options.RemoveFeaturePayload;
        set => SetOption(Options.RemoveFeaturePayload, value, v => Options.RemoveFeaturePayload = v, nameof(RemoveFeaturePayload));
    }

    /// <summary>Rend supprimables les paquets masqués ou permanents.</summary>
    public bool UnhidePackages
    {
        get => Options.UnhidePackages;
        set
        {
            SetOption(Options.UnhidePackages, value, v => Options.UnhidePackages = v, nameof(UnhidePackages));
            RefreshChoices();
        }
    }

    /// <summary>Réduit le magasin de composants.</summary>
    public bool TrimComponentStore
    {
        get => Options.TrimComponentStore;
        set
        {
            SetOption(Options.TrimComponentStore, value, v => Options.TrimComponentStore = v, nameof(TrimComponentStore));
            RefreshChoices();
        }
    }

    /// <summary>« Conservé pour … » d'une option qu'une fonction protégée écarte, ou null.</summary>
    [ObservableProperty]
    private string? _unhideNote;

    [ObservableProperty]
    private string? _trimNote;

    /// <summary>Une tâche de l'ordinateur refait les retraits après une mise à jour de Windows.</summary>
    public bool RemoveAgain
    {
        get => Options.RemoveAgain;
        set => SetOption(Options.RemoveAgain, value, v => Options.RemoveAgain = v, nameof(RemoveAgain));
    }

    /// <summary>Une stratégie empêche Windows et le Store de remettre les applications retirées.</summary>
    public bool BlockAppsReturn
    {
        get => Options.BlockAppsReturn;
        set => SetOption(Options.BlockAppsReturn, value, v => Options.BlockAppsReturn = v, nameof(BlockAppsReturn));
    }

    /// <summary>Retire les anciennes versions des applications et réunit leurs fichiers identiques.</summary>
    public bool CleanApps
    {
        get => Options.CleanApps;
        set => SetOption(Options.CleanApps, value, v => Options.CleanApps = v, nameof(CleanApps));
    }

    public RiskLevel PayloadRisk => RiskLevel.Caution;

    public RiskLevel UnhideRisk => RiskLevel.Risky;

    public RiskLevel TrimRisk => RiskLevel.Dangerous;

    /// <summary>Fin de la lecture et des mesures en cours.</summary>
    internal Task Loading => _loading.Completion;

    /// <summary>Toutes les lignes, sans filtre.</summary>
    internal IReadOnlyList<ComponentRow> AllRows => _allRows;

    public override async Task OnActivatedAsync()
    {
        _isActive = true;
        Refresh();
        if (_isStale || !ReferenceEquals(_loadedBundles, _catalogs.Bundles))
        {
            await _loading.Start(token => LoadAsync(refresh: false, token));
        }
    }

    public override void OnDeactivated()
    {
        _isActive = false;
        if (IsBusy)
        {
            _isStale = true;
        }

        _loading.Cancel();
    }

    [RelayCommand]
    private Task Reload() => _loading.Start(token => LoadAsync(refresh: true, token));

    private bool HasSelection() => Selection.Count > 0;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove() => Apply(Selection, RemovalListEditor.Remove, RemoveBundle);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Keep() => Apply(Selection, RemovalListEditor.KeepAll, KeepBundle);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Restore() => Apply(Selection, RemovalListEditor.Restore, RestoreBundle);

    /// <summary>Espace : retire la sélection, ou la rétablit si elle l'est déjà.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ToggleSelection() => ToggleRows(Selection, Selection[0]);

    void IComponentOwner.Toggle(ComponentRow row) => ToggleRows(Selection.Contains(row) ? Selection : [row], row);

    void IComponentOwner.Toggle(BundlePart part)
    {
        part.Toggle();
        Changed();
    }

    IReadOnlyList<BundlePart> IComponentOwner.DescribeBundle(RemovalBundle bundle) =>
        LinesOf(bundle).Where(l => IsAllowed(bundle, l)).Select(l => new BundlePart(this, l)).ToList();

    string? IComponentOwner.NoteOf(BundleLine line) =>
        _outcome.ReasonOf(line);

    partial void OnSelectedTabChanged(ComponentTab? oldValue, ComponentTab newValue)
    {
        // La saisie libre commence dans la liste qui était affichée.
        if (newValue is { IsPatterns: true })
        {
            Patterns.Source = Patterns.Sources[(int)(oldValue?.Group ?? ComponentGroup.Appx)];
        }

        Patterns.IsVisible = newValue is { IsPatterns: true };
        ApplyFilter();
    }

    partial void OnSelectionChanged(IReadOnlyList<ComponentRow> value)
    {
        _subject = value;
        RefreshLinks();
        RefreshSelection();
    }

    public override bool ShowItem(string path, string text)
    {
        if (path == "components.protect")
        {
            SelectedTab = _allTabs.First(t => t.IsProtections);
            Protections.SearchText = text;
            return true;
        }

        var group = ComponentGroups.All.FirstOrDefault(g => ComponentGroups.PropertyPath(g) == path, (ComponentGroup)(-1));
        if (_allTabs.FirstOrDefault(t => t.IsList && t.Group == group) is not { } tab)
        {
            return false;
        }

        (SelectedTab, Filter, SearchText) = (Tabs.Contains(tab) ? tab : Tabs[0], ComponentFilter.All, text);
        return true;
    }

    partial void OnFilterChanged(ComponentFilter value) => ApplyFilter();

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    private void ToggleRows(IReadOnlyList<ComponentRow> rows, ComponentRow origin)
    {
        if (origin.IsAsked)
        {
            Apply(rows, RemovalListEditor.Restore, RestoreBundle);
        }
        else
        {
            Apply(rows, RemovalListEditor.Remove, RemoveBundle);
        }
    }

    private void Apply(
        IReadOnlyList<ComponentRow> rows,
        Func<List<string>, IReadOnlyList<RemovalTarget>, IReadOnlyList<RemovalUnit>, IReadOnlyList<BundlePatterns>, bool> edit,
        Func<RemovalBundle, bool> editBundle)
    {
        _subject = rows;
        var changed = false;
        foreach (var bundle in rows.Select(r => r.Bundle).OfType<RemovalBundle>())
        {
            changed |= editBundle(bundle);
        }

        var active = _catalogs.Active(Session.Preset);
        foreach (var group in rows.Where(r => !r.IsBundle).GroupBy(r => r.Group))
        {
            var list = ComponentGroups.ListOf(Session.Preset, group.Key);
            var universe = _allRows.Where(r => r.Group == group.Key && r.IsInImage).SelectMany(r => r.Target.Units).ToList();
            var bundles = RemovalCatalogs.PatternsOf(active, b => ComponentGroups.ListOf(b, group.Key));
            changed |= edit(list, group.Select(r => r.Target).ToList(), universe, bundles);
        }

        if (changed)
        {
            Changed();
        }
    }

    private bool RemoveBundle(RemovalBundle bundle)
    {
        var changed = KeepLines(bundle, keep: false);
        if (!IsActive(bundle))
        {
            Options.RemoveBundles.Add(bundle.Id);
            changed = true;
        }

        return changed;
    }

    /// <summary>Décoche l'ensemble ; s'il est entraîné par un autre, son contenu est conservé.</summary>
    private bool RestoreBundle(RemovalBundle bundle)
    {
        var changed = Options.RemoveBundles.RemoveAll(id => IsId(bundle, id)) > 0;
        var keep = IsActive(bundle) && LinesOf(bundle).Any(l => l is { List: not null, IsKept: false });
        return KeepLines(bundle, keep) || changed;
    }

    private bool KeepBundle(RemovalBundle bundle)
    {
        var changed = Options.RemoveBundles.RemoveAll(id => IsId(bundle, id)) > 0;
        return KeepLines(bundle, IsActive(bundle)) || changed;
    }

    private bool KeepLines(RemovalBundle bundle, bool keep)
    {
        var changed = false;
        foreach (var line in LinesOf(bundle).Where(l => l.List is not null && l.IsKept != keep))
        {
            line.SetKept(keep);
            changed = true;
        }

        return changed;
    }

    private bool IsActive(RemovalBundle bundle) => _catalogs.Active(Session.Preset).Contains(bundle);

    private static bool IsId(RemovalBundle bundle, string? id) => string.Equals(id?.Trim(), bundle.Id, StringComparison.OrdinalIgnoreCase);

    private IReadOnlyList<BundleLine> LinesOf(RemovalBundle bundle) => BundleContents.Describe(bundle, () => Session.Preset, _catalogs.Bundles);

    private void SetOption(bool current, bool value, Action<bool> set, string property)
    {
        if (current != value)
        {
            set(value);
            Session.MarkDirty();
            OnPropertyChanged(property);
        }
    }

    private void Changed()
    {
        Session.MarkDirty();
        RefreshChoices();
    }

    /// <summary>Relit le preset.</summary>
    private void Refresh()
    {
        OnPropertyChanged(nameof(RemoveFeaturePayload));
        OnPropertyChanged(nameof(UnhidePackages));
        OnPropertyChanged(nameof(TrimComponentStore));
        OnPropertyChanged(nameof(CleanApps));
        OnPropertyChanged(nameof(RemoveAgain));
        OnPropertyChanged(nameof(BlockAppsReturn));
        OnPropertyChanged(nameof(Level));
        RefreshChoices();
        Protections.Arrange();
        RefreshLevel();
        ApplyFilter();
    }

    private void Invalidate()
    {
        _isStale = true;
        if (_isActive)
        {
            _ = _loading.Start(token => LoadAsync(refresh: false, token));
        }
    }

    private async Task LoadAsync(bool refresh, CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            var image = Session.Mounted;
            var contents = image is null ? null : await _reader.ReadAsync(image, refresh, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Errors = contents?.Errors ?? [];
            BuildRows(contents);
            _isStale = false;
            if (image is not null)
            {
                await Task.WhenAll(MeasureAsync(image, cancellationToken), LinkAsync(image, refresh, cancellationToken));
            }
        }
        finally
        {
            // Annulée par une lecture plus récente : c'est elle qui termine.
            if (!cancellationToken.IsCancellationRequested || !_isActive)
            {
                IsBusy = false;
            }
        }
    }

    private void BuildRows(ImageComponents? contents)
    {
        _loadedBundles = _catalogs.Bundles;
        _pathSizes.Clear();
        _dependencies = ImageDependencies.Catalog;
        _items = [];
        _subject = [];
        var expanded = _allRows.Where(r => r.IsExpanded).Select(r => (r.Group, r.Name)).ToHashSet();
        _allRows = _factory.Create(_catalogs.Bundles, contents, Build)
            .OrderBy(r => r.Group)
            .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        if (expanded.Count > 0)
        {
            foreach (var row in _allRows)
            {
                row.IsExpanded = expanded.Contains((row.Group, row.Name));
            }
        }

        RefreshChoices();
        ApplyFilter();
    }

    /// <summary>Tailles des applications provisionnées et des fichiers des ensembles.</summary>
    private async Task MeasureAsync(MountedImageState image, CancellationToken cancellationToken)
    {
        var folders = await _reader.ReadAppFoldersAsync(image, cancellationToken);
        foreach (var row in _allRows.Where(r => r is { Group: ComponentGroup.Appx, IsInImage: true, Identities.Count: 1 }))
        {
            long? total = null;
            foreach (var folder in folders[ComponentReader.AppFamily(row.Identities[0])])
            {
                total = (total ?? 0) + (await _paths.MeasureFolderAsync(image.MountDirectory, folder, cancellationToken) ?? 0);
            }

            cancellationToken.ThrowIfCancellationRequested();
            row.Size = total;
        }

        foreach (var bundle in _catalogs.Bundles.Entries)
        {
            foreach (var path in bundle.RemovePaths.Where(p => !RemovalPatterns.IsKeep(p)))
            {
                var size = await _paths.MeasureAsync(image.MountDirectory, path, cancellationToken) ?? 0;
                cancellationToken.ThrowIfCancellationRequested();
                _pathSizes[path.Trim()] = size;
            }
        }

        MeasureBundles();
        UpdateSummary();
    }

    /// <summary>Liens entre les éléments, et tailles que les manifestes annoncent.</summary>
    private async Task LinkAsync(MountedImageState image, bool refresh, CancellationToken cancellationToken)
    {
        try
        {
            var dependencies = await Session.Contents.GetDependenciesAsync(image, refresh, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _dependencies = dependencies;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Errors = [.. Errors, $"Dépendances de l'image illisibles : {ex.Message}"];
            return;
        }

        _items = [];
        foreach (var row in _allRows.Where(r => r is { IsInImage: true, Group: ComponentGroup.Capability or ComponentGroup.Package }))
        {
            row.Size = SumOf(row.Identities.Select(i => row.Group == ComponentGroup.Capability ? _dependencies.CapabilitySize(i) : _dependencies.PackageSize(i)));
        }

        MeasureBundles();
        RefreshChoices();
        if (DependencyGraph.ParseSearch(SearchText) is not null)
        {
            ApplyFilter();
        }
    }

    private static long? SumOf(IEnumerable<long?> sizes) => sizes.OfType<long>().ToList() is { Count: > 0 } known ? known.Sum() : null;

    /// <summary>Éléments du graphe que désigne une ligne.</summary>
    private IReadOnlyList<DependencyItem> ItemsOf(ComponentRow row)
    {
        if (!_items.TryGetValue(row, out var items))
        {
            if (row.Bundle is { } bundle)
            {
                var alone = new Preset();
                alone.Components.RemoveBundles.Add(bundle.Id);
                var isRemoved = DependencyGraph.RemovedBy(EffectiveRemovals.Of(alone, _catalogs.Bundles));
                items = _dependencies.Graph.Items.Where(isRemoved).ToList();
            }
            else
            {
                items = _dependencies.Graph.Find(KindOf(row.Group), [row.Identity, .. row.Identities, .. row.Target.Units.Select(u => u.Name)]);
            }

            _items.Add(row, items);
        }

        return items;
    }

    private static DependencyKind KindOf(ComponentGroup group) => group switch
    {
        ComponentGroup.Appx => DependencyKind.App,
        ComponentGroup.SystemApp => DependencyKind.SystemApp,
        ComponentGroup.Capability => DependencyKind.Capability,
        ComponentGroup.Feature => DependencyKind.Feature,
        ComponentGroup.Package => DependencyKind.Package,
        _ => throw new ArgumentOutOfRangeException(nameof(group), group, null),
    };

    private void RefreshLinks() =>
        Links.Show(_dependencies.Graph, _subject.SelectMany(ItemsOf).Distinct().ToList(), _outcome, showsLinks: _subject.Count == 1);

    private void RemoveToo(IReadOnlyList<DependencyItem> items)
    {
        if (DependencyEdits.Remove(Session.Preset, items, _outcome.IsRemoved))
        {
            Changed();
        }
    }

    private void Cut(IReadOnlyList<DependencyLink> links)
    {
        if (DependencyEdits.Cut(Session.Preset, links))
        {
            Changed();
        }
    }

    /// <summary>Annule le retrait des lignes en cause ; dans un ensemble, seul l'élément en cause est conservé.</summary>
    private void KeepCauses(IReadOnlyList<DependencyItem> causes)
    {
        var rows = _subject.Where(r => !r.IsBundle && ItemsOf(r).Any(causes.Contains)).ToList();
        var active = _catalogs.Active(Session.Preset);
        foreach (var group in rows.GroupBy(r => r.Group))
        {
            var universe = _allRows.Where(r => r.Group == group.Key && r.IsInImage).SelectMany(r => r.Target.Units).ToList();
            RemovalListEditor.Restore(
                ComponentGroups.ListOf(Session.Preset, group.Key), group.Select(r => r.Target).ToList(), universe, RemovalCatalogs.PatternsOf(active, b => ComponentGroups.ListOf(b, group.Key)));
        }

        DependencyEdits.Keep(Session.Preset, causes, p => OutcomeOf(p).IsRemoved);
        Changed();
    }

    private void MeasureBundles()
    {
        var measured = _allRows.Where(r => r is { IsBundle: false, Size: not null }).ToLookup(r => r.Group);
        foreach (var row in _allRows)
        {
            if (row.Bundle is not { } bundle)
            {
                continue;
            }

            var size = bundle.RemovePaths.Sum(p => _pathSizes.GetValueOrDefault(p.Trim()));
            foreach (var group in measured)
            {
                if (ComponentGroups.ListOf(bundle, group.Key) is { Count: > 0 } patterns)
                {
                    var rules = new RemovalRules([], [new BundlePatterns(bundle.Name, patterns)]);
                    size += group.Where(r => RemovalListEditor.Evaluate(r.Target, rules).State is RemovalState.Removed or RemovalState.Partial).Sum(r => r.Size!.Value);
                }
            }

            row.Size = size > 0 ? size : null;
        }
    }

    private RemovalOutcome OutcomeOf(Preset preset) => new(preset, _catalogs.Bundles, _dependencies.Services);

    private void RefreshChoices()
    {
        var active = _catalogs.Active(Session.Preset);
        _outcome = OutcomeOf(Session.Preset);
        foreach (var group in _allRows.GroupBy(r => r.Group))
        {
            if (group.Key == ComponentGroup.Bundle)
            {
                foreach (var row in group)
                {
                    row.SetVerdict(VerdictOf(row.Bundle!, active));
                }

                continue;
            }

            var rules = new RemovalRules(
                ComponentGroups.ListOf(Session.Preset, group.Key),
                RemovalCatalogs.PatternsOf(active, b => ComponentGroups.ListOf(b, group.Key)));
            foreach (var row in group)
            {
                row.SetVerdict(_outcome.Apply(RemovalListEditor.Evaluate(row.Target, rules), row.Target, ComponentGroups.RemovalListOf(group.Key)!.Value));
            }
        }

        foreach (var row in _allRows.Where(r => r.IsBundle))
        {
            row.RefreshParts();
        }

        UnhideNote = _outcome.KeptOption(EffectiveRemovals.UnhideOption);
        TrimNote = _outcome.KeptOption(EffectiveRemovals.TrimOption);
        var excluded = _outcome.Removals.Excluded;
        LevelNote = excluded.Count == 0 ? null
            : excluded.Count == 1 ? "1 retrait dépasse ce niveau : il n'est pas fait." : $"{excluded.Count} retraits dépassent ce niveau : ils ne sont pas faits.";
        LevelDetail = excluded.Count == 0 ? null
            : string.Join(Environment.NewLine, excluded.Take(25).Select(e => e.Name)) + (excluded.Count > 25 ? Environment.NewLine + "…" : string.Empty);
        UpdateSummary();
        RefreshLinks();
        Protections.Refresh(_outcome);
        Patterns.Refresh();
    }

    /// <summary>Le niveau masque les onglets et les options qu'il exclut.</summary>
    private void RefreshLevel()
    {
        OnPropertyChanged(nameof(AllowsPackages));
        OnPropertyChanged(nameof(AllowsOldApps));
        var visible = _allTabs.Where(t => t.Group is not { } group || IsAllowed(group)).ToList();
        if (SelectedTab is not null && !visible.Contains(SelectedTab))
        {
            SelectedTab = _allTabs[0];
        }

        for (var i = Tabs.Count - 1; i >= 0; i--)
        {
            if (!visible.Contains(Tabs[i]))
            {
                Tabs.RemoveAt(i);
            }
        }

        for (var i = 0; i < visible.Count; i++)
        {
            if (i >= Tabs.Count || Tabs[i] != visible[i])
            {
                Tabs.Insert(i, visible[i]);
            }
        }

        foreach (var row in _allRows.Where(r => r.IsBundle))
        {
            row.ResetParts();
        }
    }

    private bool IsAllowed(ComponentGroup group) => ComponentGroups.RemovalListOf(group) is not { } list || EffectiveRemovals.Allows(Level, list);

    /// <summary>Un ensemble dont tout le contenu est exclu est masqué comme ses éléments.</summary>
    private bool IsAllowed(ComponentRow row) => row.Bundle is { } bundle
        ? Level == RemovalLevel.Unlimited || LinesOf(bundle).Any(l => IsAllowed(bundle, l))
        : IsAllowed(row.Group);

    /// <summary>Les valeurs de registre et les services désactivés d'un ensemble que le niveau ampute sont exclus avec lui.</summary>
    private bool IsAllowed(RemovalBundle bundle, BundleLine line) =>
        line.Removal is { } list ? EffectiveRemovals.Allows(Level, list) : line.IsBundle || !BundleExpansion.IsCut(bundle, Level);

    private void RefreshSelection()
    {
        SelectionSummary = Selection.Count < 2 ? null : $"{Selection.Count} sélectionnés";
        SelectionSize = Selection.Count < 2 ? null : SumOf(Selection.Select(r => r.Size)) is > 0 and var size ? size : null;
    }

    private RemovalVerdict VerdictOf(RemovalBundle bundle, IReadOnlyList<RemovalBundle> active)
    {
        if (!active.Contains(bundle))
        {
            return default;
        }

        var all = LinesOf(bundle);
        var lines = all.Where(l => l.List is not null).ToList();
        var kept = lines.Count(l => l.IsKept);
        var isOwn = Options.RemoveBundles.Any(id => IsId(bundle, id));
        if (!isOwn && lines.Count > 0 && kept == lines.Count)
        {
            return new RemovalVerdict(RemovalState.Kept);
        }

        // Ce que le niveau ou une fonction protégée laisse en place n'est pas retiré.
        var parent = isOwn ? null : active.FirstOrDefault(b => b.Requires.Any(id => IsId(bundle, id)))?.Name;
        var changes = all.Where(l => l.IsChange && !l.IsKept).ToList();
        var reasons = changes.Select(_outcome.ReasonOf).OfType<string>().ToList();
        if (reasons.Count > 0 && changes.TrueForAll(_outcome.IsLeft))
        {
            return reasons.Find(r => r != _outcome.Excluded) is { } reason
                ? new RemovalVerdict(RemovalState.Kept, Bundle: parent, Reason: reason)
                : new RemovalVerdict(RemovalState.None, Bundle: parent, Reason: _outcome.Excluded);
        }

        return new RemovalVerdict(kept + reasons.Count > 0 ? RemovalState.Partial : RemovalState.Removed, Bundle: parent);
    }

    private void UpdateSummary()
    {
        var removed = _allRows.Where(r => r.IsInImage && r.State is RemovalState.Removed or RemovalState.Partial).ToList();
        var bundles = removed.Count(r => r.IsBundle);
        var items = removed.Count - bundles;
        Summary = bundles == 0
            ? RemoveText.Count(items, "élément retiré", "éléments retirés")
            : $"{RemoveText.Count(bundles, "ensemble", "ensembles")}, {RemoveText.Count(items, "élément retiré", "éléments retirés")}";
        var size = removed.Where(r => !r.IsBundle).Sum(r => r.Size ?? 0)
            + removed.Where(r => r.IsBundle && r.Bundle!.RemovePaths.Count > 0)
                .SelectMany(r => LinesOf(r.Bundle!)).Where(l => l.Removal == RemovalList.Paths && !l.IsKept && !_outcome.IsLeft(l))
                .Select(l => l.Text).Distinct(StringComparer.OrdinalIgnoreCase).Sum(p => _pathSizes.GetValueOrDefault(p));
        RemovedSize = size > 0 ? size : null;
        RefreshSelection();
    }

    private void ApplyFilter()
    {
        if (SelectedTab is null or { IsList: false })
        {
            return;
        }

        var linked = _dependencies.Graph.Search(SearchText)?.ToHashSet();
        var terms = linked is null ? ChecklistViewModel.Fold(SearchText).Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
        Rows.ReplaceAll(_allRows.Where(r => (SelectedTab.Group is null || r.Group == SelectedTab.Group)
            && IsAllowed(r)
            && Passes(r)
            && (linked is null || (!r.IsBundle && ItemsOf(r).Any(linked.Contains)))
            && terms.All(t => r.SearchKey.Contains(t, StringComparison.Ordinal))));
    }

    private bool Passes(ComponentRow row) => Filter switch
    {
        ComponentFilter.InImage => row.IsInImage,
        ComponentFilter.Removed => row.State is RemovalState.Removed or RemovalState.Partial,
        ComponentFilter.Kept => row.State == RemovalState.Kept,
        ComponentFilter.Modified => row.State != RemovalState.None,
        ComponentFilter.Favorites => Favorites.Contains(row.FavoriteId),
        ComponentFilter.Different => Session.IsMounted && row.IsInImage && row.State is RemovalState.Removed or RemovalState.Partial,
        ComponentFilter.Safe => row is { IsInImage: true, Risk: RiskLevel.Safe },
        _ => true,
    };

    /// <summary>Éléments de l'image désignés par un motif ; null sans image.</summary>
    private int? CountMatches(ComponentGroup group, string pattern)
    {
        if (group == ComponentGroup.Bundle)
        {
            return _catalogs.Bundles.Find(pattern) is null ? 0 : 1;
        }

        return Session.IsMounted && !_isStale
            ? _allRows.Where(r => r.Group == group && r.IsInImage).SelectMany(r => r.Target.Units).Count(u => u.Matches(pattern))
            : null;
    }

    private static string Example(ComponentGroup group) => group switch
    {
        ComponentGroup.Bundle => "edge",
        ComponentGroup.Appx => "Microsoft.Bing*",
        ComponentGroup.SystemApp => "Microsoft.Windows.ParentalControls*",
        ComponentGroup.Capability => "App.StepsRecorder~*",
        ComponentGroup.Feature => "SMB1Protocol*",
        _ => "Microsoft-Windows-TabletPCMath*",
    };
}
