using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux.Units;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Registry;
using Ntlike.App.ViewModels.Shared;
using Ntlike.App.ViewModels.Unattend;
using Ntlike.Core.Linux.Services;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Unités montrées.</summary>
public enum LinuxUnitFilter
{
    /// <summary>Celles qu'il est utile de changer ; une recherche les parcourt toutes.</summary>
    Main,

    All,

    /// <summary>Activées dans l'image.</summary>
    Started,

    /// <summary>Le catalogue conseille de les arrêter.</summary>
    Unneeded,

    Modified,
    Favorites,

    /// <summary>Choix que l'image n'a pas encore.</summary>
    Different,
}

/// <summary>Unités systemd et tâches planifiées (<c>linux.services</c>).</summary>
public sealed partial class LinuxServicesViewModel : AdditionPageViewModel
{
    public const string AllCategories = "Toutes les catégories";

    private const string Section = "linux.services";

    private readonly LinuxContents _contents;
    private readonly LinuxFieldIssues _issues;
    private readonly LatestTask _checking = new();
    private LinuxServiceInventory? _inventory;
    private List<LinuxUnitRow> _all = [];

    public LinuxServicesViewModel(AdditionServices services, LinuxContents contents, ActivityLog log)
        : base(services.Session)
    {
        _contents = contents;
        _issues = new LinuxFieldIssues(services.Session, Section);
        Reading = new LinuxImageReadingViewModel(contents, log, ReadAsync, () => Show(null));
        Reading.PropertyChanged += (_, e) => IsBusy = e.PropertyName == nameof(LinuxImageReadingViewModel.IsBusy) ? Reading.IsBusy : IsBusy;
        DefaultTarget = new SuggestedFieldViewModel(
            _issues.Track("defaultTarget", new TextFieldViewModel("Démarrer sur", () => Model.DefaultTarget, TextFieldViewModel.Free(v => Model.DefaultTarget = v), OnChanged)),
            [new("graphical.target", "Bureau"), new("multi-user.target", "Console")],
            _ => null);
        Added = new AdditionListViewModel("Unités ajoutées", "Aucune unité", AdditionSource.Of(() => Model.Add, u => new LinuxUnitFileViewModel(u, services, isOverride: false)), OnChanged)
        {
            KindHeader = "Démarrage",
            Actions = [new("Ajouter", new RelayCommand(() => Added!.Add([new LinuxUnitFile()])))],
            Templates = LinuxUnitFileViewModel.Templates,
            TemplatesText = "Modèle…",
        };
        Overrides = new AdditionListViewModel("Unités complétées", "Aucune unité", AdditionSource.Of(() => Model.Override, u => new LinuxUnitFileViewModel(u, services, isOverride: true)), OnChanged)
        {
            KindHeader = "Contenu",
            Actions = [new("Ajouter", new RelayCommand(() => Overrides!.Add([new LinuxUnitFile { Name = SelectedRow is { Names.IsPattern: false } row ? row.Unit : string.Empty }])))],
        };
        Tasks = new AdditionListViewModel("Tâches planifiées", "Aucune tâche", AdditionSource.Of(() => Model.Tasks, t => new LinuxTaskViewModel(t, services)), OnChanged)
        {
            KindHeader = "Moment",
            ExtraHeader = "Compte",
            Actions = [new("Ajouter", new RelayCommand(() => Tasks!.Add([new LinuxTask()])))],
        };
        Lists = [Added, Overrides, Tasks];
        Show(null);
        Load();
    }

    public override string Title => "Services";

    public override string Glyph => "\uE9F5";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 30;

    public override PageSystems Systems => PageSystems.Linux;

    public LinuxImageReadingViewModel Reading { get; }

    /// <summary>Cible que le système démarre.</summary>
    public SuggestedFieldViewModel DefaultTarget { get; }

    public AdditionListViewModel Added { get; }

    public AdditionListViewModel Overrides { get; }

    public AdditionListViewModel Tasks { get; }

    [ObservableProperty]
    private int _selectedTab;

    /// <summary>Unités affichées.</summary>
    public RowList<LinuxUnitRow> Rows { get; } = [];

    [ObservableProperty]
    private IReadOnlyList<string> _categories = [AllCategories];

    [ObservableProperty]
    private string? _selectedCategory = AllCategories;

    public IReadOnlyList<Choice<LinuxUnitFilter>> Filters { get; } = ListFilters.With(
    [
        new(LinuxUnitFilter.Main, "Principales"),
        new(LinuxUnitFilter.All, "Toutes les unités"),
        new(LinuxUnitFilter.Started, "Activées"),
        new(LinuxUnitFilter.Unneeded, "À arrêter"),
    ], LinuxUnitFilter.Modified, LinuxUnitFilter.Favorites, LinuxUnitFilter.Different, isFeminine: true);

    public FavoriteList Favorites => Session.Favorites["linux-services"];

    [ObservableProperty]
    private LinuxUnitFilter _filter;

    /// <summary>Recherche, ou unité ou motif à ajouter.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddUnitCommand))]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private LinuxUnitRow? _selectedRow;

    /// <summary>Lignes sélectionnées, fournies par la vue.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EnableCommand), nameof(DisableCommand), nameof(MaskCommand), nameof(ResetCommand), nameof(DisableStartersCommand))]
    private IReadOnlyList<LinuxUnitRow> _selection = [];

    /// <summary>L'image est lue : ses unités et leur état sont affichés.</summary>
    [ObservableProperty]
    private bool _hasImage;

    public string Summary
    {
        get
        {
            var services = Model;
            var parts = new[]
            {
                DesktopText.Count(Rows.Count, "unité", "unités"),
                Part(services.Enable.Count, "activée", "activées"),
                Part(services.Disable.Count, "désactivée", "désactivées"),
                Part(services.Mask.Count, "bloquée", "bloquées"),
            };
            return string.Join(", ", parts.OfType<string>());

            static string? Part(int count, string one, string many) => count == 0 ? null : DesktopText.Count(count, one, many);
        }
    }

    /// <summary>Des unités sélectionnées et désactivées sont encore démarrées par d'autres.</summary>
    public bool HasStarters => Selection.Any(r => r.Starters.Count > 0);

    internal override Task Inspection => Task.WhenAll(base.Inspection, Reading.Completion, _checking.Completion);

    protected override IReadOnlyList<AdditionListViewModel> Lists { get; }

    private LinuxServiceOptions Model => Session.Preset.Linux.Services;

    private bool HasSelection => Selection.Count > 0;

    public override async Task OnActivatedAsync()
    {
        await base.OnActivatedAsync();
        await Reading.ActivateAsync();
    }

    public override void OnDeactivated()
    {
        base.OnDeactivated();
        _checking.Cancel();
        Reading.Deactivate();
    }

    protected override void Load()
    {
        base.Load();
        _issues.Reload();
        Compose();
    }

    protected override void OnChanged()
    {
        base.OnChanged();
        OnPropertyChanged(nameof(Summary));
        _ = _checking.Start(async token =>
        {
            await Task.Delay(EditDelay, token);
            ShowChoices();

            // Un doublon concerne aussi les autres éléments.
            foreach (var list in Lists)
            {
                list.InspectAll();
            }
        });
    }

    private bool CanAddUnit => LinuxUnitName.Problem(SearchText.Trim()) is null
        && LinuxUnitName.Full(SearchText) is var name && !_all.Exists(r => r.Names.IsNamedBy(name));

    /// <summary>Désactive l'unité ou le motif saisi, absent de la liste.</summary>
    [RelayCommand(CanExecute = nameof(CanAddUnit))]
    private void AddUnit()
    {
        var name = LinuxUnitName.Full(SearchText);
        Model.Disable.Add(name);
        Session.MarkDirty();
        Compose();
        (Filter, SelectedCategory) = (LinuxUnitFilter.Main, AllCategories);
        SearchText = string.Empty;
        SelectedRow = _all.Find(r => r.Unit == name);
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Enable() => ChooseSelection(LinuxUnitChoice.Enable);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Disable() => ChooseSelection(LinuxUnitChoice.Disable);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Mask() => ChooseSelection(LinuxUnitChoice.Mask);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Reset() => ChooseSelection(LinuxUnitChoice.None);

    [RelayCommand(CanExecute = nameof(HasStarters))]
    private void DisableStarters() => Choose(Selection.SelectMany(r => r.Starters).Distinct().ToList(), _ => LinuxUnitChoice.Disable);

    /// <summary>Arrête ce que le catalogue conseille d'arrêter ; bloque ce que d'autres démarreraient quand même.</summary>
    [RelayCommand]
    private void ApplyAdvice() => Choose(_all.Where(r => r is { IsUnneeded: true, IsChosen: false }).ToList(), r => r.Entry!.Mask ? LinuxUnitChoice.Mask : LinuxUnitChoice.Disable);

    private void ChooseSelection(LinuxUnitChoice choice) => Choose(Selection, _ => choice);

    private void Choose(IReadOnlyList<LinuxUnitRow> rows, Func<LinuxUnitRow, LinuxUnitChoice> choice)
    {
        var known = _all.Select(r => r.Names).ToList();
        foreach (var row in rows)
        {
            LinuxUnitChoices.Set(Model, row.Names, choice(row), known);
        }

        if (rows.Count > 0)
        {
            Session.MarkDirty();
        }

        // Un motif décomposé ou retiré change la liste des lignes.
        if (rows.Any(r => r.Names.IsPattern) || _all.Exists(r => r.Names.IsPattern))
        {
            Compose();
        }
        else
        {
            ShowChoices();
        }

        foreach (var row in rows)
        {
            row.RaiseChoice();
        }
    }

    private async Task ReadAsync(CancellationToken cancellationToken)
    {
        var inventory = await _contents.ReadAsync("services", LinuxServiceInventory.Read, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        Show(inventory);
    }

    private void Show(LinuxServiceInventory? inventory)
    {
        _inventory = inventory;
        HasImage = inventory is { Units.Count: > 0 };
        DefaultTarget.Field.Placeholder = inventory?.DefaultTarget ?? "Inchangé";
        Compose();
    }

    /// <summary>Lignes : unités de l'image, sinon du catalogue, puis celles que seul le preset nomme.</summary>
    private void Compose()
    {
        var catalog = LinuxServiceCatalog.Default;
        var old = _all.ToDictionary(r => r.Unit, StringComparer.Ordinal);
        var rows = new List<LinuxUnitRow>();
        void Add(string name, LinuxServiceInfo? entry, LinuxUnit? image) =>
            rows.Add(old.TryGetValue(name, out var row) && ReferenceEquals(row.Image, image) && ReferenceEquals(row.Entry, entry) ? row : new LinuxUnitRow(name, entry, image, (r, c) => Choose([r], _ => c)));

        if (HasImage)
        {
            foreach (var unit in _inventory!.Units)
            {
                Add(unit.Name, catalog.Find(unit.Name), unit);
            }
        }
        else
        {
            foreach (var (unit, entry) in catalog.Services.SelectMany(s => s.Units.Select(u => (Unit: u, Entry: s))).DistinctBy(u => u.Unit, StringComparer.Ordinal))
            {
                Add(unit, entry, null);
            }
        }

        foreach (var name in LinuxUnitChoices.Names(Model).Where(n => !rows.Exists(r => r.Names.IsNamedBy(n))).ToList())
        {
            Add(name, LinuxUnitName.IsPattern(name) ? null : catalog.Find(name), null);
        }

        var selected = SelectedRow?.Unit;
        _all = [.. rows.OrderBy(r => r.Name, StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("fr-FR"), ignoreCase: true)).ThenBy(r => r.Unit, StringComparer.Ordinal)];
        Categories = [AllCategories, .. _all.Select(r => r.Category).Distinct(StringComparer.Ordinal).Order(StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("fr-FR"), ignoreCase: true))];
        SelectedCategory = SelectedCategory is { } category && Categories.Contains(category) ? category : AllCategories;
        ShowChoices();
        SelectedRow = _all.Find(r => r.Unit == selected);
    }

    /// <summary>Choix du preset et remarques sur chaque ligne.</summary>
    private void ShowChoices()
    {
        var warnings = Warnings(_issues.Show());
        foreach (var row in _all)
        {
            var (choice, name) = LinuxUnitChoices.Get(Model, row.Names);
            row.Choice = choice;
            row.Pattern = name is not null && !row.Names.IsPattern && LinuxUnitName.IsPattern(name) ? name : null;
        }

        foreach (var row in _all)
        {
            row.Starters = row.Choice == LinuxUnitChoice.Disable ? StartersOf(row) : [];
            var bus = row is { Choice: LinuxUnitChoice.Disable, Image: { } image } && image.StartedBy.Any(s => s.StartsWith("dbus:", StringComparison.Ordinal));
            var starters = row.Starters.Select(s => s.Unit).Concat(bus ? ["D-Bus"] : []).ToList();
            var texts = row.IsChosen && row.Names.Name is var unit ? warnings.Where(w => row.Names.IsNamedBy(w.Name) && !(row.Image is not null && w.Issue.Code == "NTL-LSVC-110")).Select(w => IssueNote.Of(w.Issue).FullText).ToList() : [];
            if (starters.Count > 0)
            {
                texts.Add("Encore démarré par " + string.Join(", ", starters));
            }

            row.Warning = texts.Count == 0 ? null : string.Join(Environment.NewLine, texts);
        }

        Refilter();
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(HasStarters));
        DisableStartersCommand.NotifyCanExecuteChanged();
        AddUnitCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Sockets, minuteries et dossiers surveillés de l'image qui démarrent une unité, sauf ceux que le preset arrête.</summary>
    private List<LinuxUnitRow> StartersOf(LinuxUnitRow row)
    {
        if (row.Image is not { } image)
        {
            return [];
        }

        var prefix = image.IsUser ? LinuxUnitName.User : string.Empty;
        return image.StartedBy
            .Where(s => s.EndsWith(".socket", StringComparison.Ordinal) || s.EndsWith(".timer", StringComparison.Ordinal) || s.EndsWith(".path", StringComparison.Ordinal))
            .Select(s => _all.Find(r => r.Unit == prefix + s))
            .OfType<LinuxUnitRow>()
            .Where(r => r.Choice is not (LinuxUnitChoice.Disable or LinuxUnitChoice.Mask) && (r.Choice == LinuxUnitChoice.Enable || r.Image?.State is LinuxUnitState.Enabled or LinuxUnitState.Static))
            .ToList();
    }

    /// <summary>Remarques sur les noms des listes, avec le nom complet.</summary>
    private List<(string Name, ValidationIssue Issue)> Warnings(IReadOnlyList<ValidationIssue> issues)
    {
        var lists = new[] { ("enable", Model.Enable), ("disable", Model.Disable), ("mask", Model.Mask), ("unmask", Model.Unmask) };
        return
        [
            .. from issue in issues
               from list in lists
               let start = $"{Section}.{list.Item1}["
               where issue.Path!.StartsWith(start, StringComparison.Ordinal)
               let index = int.Parse(issue.Path![start.Length..].Split(']')[0], System.Globalization.CultureInfo.InvariantCulture)
               select (LinuxUnitName.Full(list.Item2[index]), issue),
        ];
    }

    private void Refilter()
    {
        var terms = ChecklistViewModel.Fold(SearchText).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Rows.ReplaceAll(_all.Where(r =>
            (SelectedCategory is null or AllCategories || r.Category == SelectedCategory)
            && Filter switch
            {
                LinuxUnitFilter.All => true,
                LinuxUnitFilter.Started => r.IsStarted,
                LinuxUnitFilter.Unneeded => r.IsUnneeded,
                LinuxUnitFilter.Modified => r.IsChosen,
                LinuxUnitFilter.Favorites => Favorites.Contains(r.Unit),
                LinuxUnitFilter.Different => r.ChangesImage,
                _ => r.IsMain || r.IsChosen || terms.Length > 0 || SelectedCategory is not (null or AllCategories),
            }
            && terms.All(t => r.SearchKey.Contains(t, StringComparison.Ordinal))).ToList());
        OnPropertyChanged(nameof(Summary));
    }

    public override bool ShowItem(string path, string text)
    {
        (SelectedTab, Filter, SelectedCategory, SearchText) = (0, LinuxUnitFilter.All, AllCategories, text);
        return true;
    }

    partial void OnSearchTextChanged(string value) => Refilter();

    partial void OnSelectedCategoryChanged(string? value) => Refilter();

    partial void OnFilterChanged(LinuxUnitFilter value) => Refilter();

    partial void OnSelectionChanged(IReadOnlyList<LinuxUnitRow> value) => OnPropertyChanged(nameof(HasStarters));
}
