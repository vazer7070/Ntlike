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
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Onglet de la page « Composants ».</summary>
/// <param name="Group">Type affiché ; null = tous.</param>
/// <param name="IsPatterns">Liste des motifs du preset.</param>
public sealed record ComponentTab(string Label, ComponentGroup? Group, bool IsPatterns = false)
{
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
}

/// <summary>Retrait des ensembles, applications, capacités, fonctionnalités et paquets de l'image.</summary>
public sealed partial class ComponentsViewModel : PageViewModel, IComponentOwner
{
    private readonly RemovalCatalogs _catalogs;
    private readonly ComponentReader _reader;
    private readonly ImagePathMatcher _paths;
    private readonly ComponentRowFactory _factory;
    private readonly LatestTask _loading = new();
    private readonly Dictionary<string, long> _bundleFileSizes = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<ComponentRow> _allRows = [];
    private BundleCatalog? _loadedBundles;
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
        _selectedTab = Tabs[0];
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
        session.PresetReplaced += (_, _) => Refresh();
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

    public IReadOnlyList<ComponentTab> Tabs { get; } =
    [
        new("Tout", null),
        new("Ensembles", ComponentGroup.Bundle),
        new("Applications", ComponentGroup.Appx),
        new("Système", ComponentGroup.SystemApp),
        new("Capacités", ComponentGroup.Capability),
        new("Fonctionnalités", ComponentGroup.Feature),
        new("Paquets", ComponentGroup.Package),
        new("Motifs", null, IsPatterns: true),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsType))]
    private ComponentTab _selectedTab;

    /// <summary>La colonne « Type » n'a d'intérêt que toutes listes confondues.</summary>
    public bool ShowsType => SelectedTab is { Group: null, IsPatterns: false };

    public IReadOnlyList<Choice<ComponentFilter>> Filters { get; } =
    [
        new(ComponentFilter.InImage, "Dans l'image"),
        new(ComponentFilter.All, "Tout"),
        new(ComponentFilter.Removed, "Retirés"),
        new(ComponentFilter.Kept, "Conservés"),
        new(ComponentFilter.Safe, "Sans risque"),
    ];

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

    /// <summary>Listes de l'image illisibles.</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _errors = [];

    /// <summary>Motifs écrits dans le preset.</summary>
    public PatternListViewModel Patterns { get; }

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
        set => SetOption(Options.UnhidePackages, value, v => Options.UnhidePackages = v, nameof(UnhidePackages));
    }

    /// <summary>Réduit le magasin de composants.</summary>
    public bool TrimComponentStore
    {
        get => Options.TrimComponentStore;
        set => SetOption(Options.TrimComponentStore, value, v => Options.TrimComponentStore = v, nameof(TrimComponentStore));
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
        LinesOf(bundle).Select(l => new BundlePart(this, l)).ToList();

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

    partial void OnFilterChanged(ComponentFilter value) => ApplyFilter();

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    private void ToggleRows(IReadOnlyList<ComponentRow> rows, ComponentRow origin)
    {
        if (origin.State == RemovalState.Removed)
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
        RefreshChoices();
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
                await MeasureAsync(image, cancellationToken);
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
        _bundleFileSizes.Clear();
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
            long total = 0;
            foreach (var path in bundle.RemovePaths.Where(p => !RemovalPatterns.IsKeep(p)))
            {
                total += await _paths.MeasureAsync(image.MountDirectory, path, cancellationToken) ?? 0;
            }

            cancellationToken.ThrowIfCancellationRequested();
            _bundleFileSizes[bundle.Id] = total;
        }

        MeasureBundles();
        UpdateSummary();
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

            var size = _bundleFileSizes.GetValueOrDefault(bundle.Id);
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

    private void RefreshChoices()
    {
        var active = _catalogs.Active(Session.Preset);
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
                row.SetVerdict(RemovalListEditor.Evaluate(row.Target, rules));
            }
        }

        foreach (var row in _allRows.Where(r => r.IsBundle))
        {
            row.RefreshParts();
        }

        UpdateSummary();
        Patterns.Refresh();
    }

    private RemovalVerdict VerdictOf(RemovalBundle bundle, IReadOnlyList<RemovalBundle> active)
    {
        if (!active.Contains(bundle))
        {
            return default;
        }

        var lines = LinesOf(bundle).Where(l => l.List is not null).ToList();
        var kept = lines.Count(l => l.IsKept);
        var isOwn = Options.RemoveBundles.Any(id => IsId(bundle, id));
        if (!isOwn && lines.Count > 0 && kept == lines.Count)
        {
            return new RemovalVerdict(RemovalState.Kept);
        }

        var parent = isOwn ? null : active.FirstOrDefault(b => b.Requires.Any(id => IsId(bundle, id)))?.Name;
        return new RemovalVerdict(kept > 0 ? RemovalState.Partial : RemovalState.Removed, Bundle: parent);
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
            + removed.Where(r => r.IsBundle).Sum(r => _bundleFileSizes.GetValueOrDefault(r.Bundle!.Id));
        RemovedSize = size > 0 ? size : null;
    }

    private void ApplyFilter()
    {
        if (SelectedTab is null or { IsPatterns: true })
        {
            return;
        }

        var terms = ChecklistViewModel.Fold(SearchText).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Rows.ReplaceAll(_allRows.Where(r => (SelectedTab.Group is null || r.Group == SelectedTab.Group)
            && Passes(r)
            && terms.All(t => r.SearchKey.Contains(t, StringComparison.Ordinal))));
    }

    private bool Passes(ComponentRow row) => Filter switch
    {
        ComponentFilter.InImage => row.IsInImage,
        ComponentFilter.Removed => row.State is RemovalState.Removed or RemovalState.Partial,
        ComponentFilter.Kept => row.State == RemovalState.Kept,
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
