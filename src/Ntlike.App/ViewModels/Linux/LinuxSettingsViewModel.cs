using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux.Tuning;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Registry;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Services;
using Ntlike.Core.Linux.Settings;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Réglages montrés.</summary>
public enum LinuxSettingFilter
{
    /// <summary>Ceux qui ont un effet dans l'image ; une recherche les parcourt tous.</summary>
    Main,

    All,

    Recommended,
    Modified,
    Favorites,

    /// <summary>Choix que l'image n'a pas encore.</summary>
    Different,
}

/// <summary>Réglages du catalogue et valeurs libres (<c>linux.settings</c>).</summary>
public sealed partial class LinuxSettingsViewModel : AdditionPageViewModel
{
    public const string AllCategories = "Toutes les catégories";

    private const string Section = "linux.settings";

    private readonly LinuxContents _contents;
    private readonly LinuxFieldIssues _issues;
    private readonly LatestTask _checking = new();
    private readonly List<LinuxSettingRow> _catalog;
    private List<LinuxSettingRow> _all;
    private IReadOnlyList<string> _families = [];

    public LinuxSettingsViewModel(AdditionServices services, LinuxContents contents, ActivityLog log)
        : base(services.Session)
    {
        _contents = contents;
        _issues = new LinuxFieldIssues(services.Session, Section);
        _catalog = [.. LinuxSettingCatalog.Default.Settings.Select(s => new LinuxSettingRow(s.Id, s, Write))];
        _all = _catalog;
        Categories = [AllCategories, .. LinuxSettingCatalog.Default.Categories.Order(StringComparer.Create(CultureInfo.GetCultureInfo("fr-FR"), ignoreCase: true))];
        Reading = new LinuxImageReadingViewModel(contents, log, ReadAsync, () => ShowImage([]));
        Reading.PropertyChanged += (_, e) => IsBusy = e.PropertyName == nameof(LinuxImageReadingViewModel.IsBusy) ? Reading.IsBusy : IsBusy;
        Values = new AdditionListViewModel("Valeurs", "Aucune valeur", AdditionSource.Of(() => Model.Values, v => new LinuxConfigValueViewModel(v, services, contents)), OnChanged)
        {
            NameHeader = "Fichier",
            KindHeader = "Clé",
            ExtraHeader = "Valeur",
            Actions = [new("Ajouter", new RelayCommand(() => Values!.Add([NewValue()])))],
        };
        Sysctl = new AdditionListViewModel("Noyau", "Aucun paramètre", AdditionSource.Of(() => Model.Sysctl, s => new LinuxSysctlViewModel(s, services)), OnChanged)
        {
            KindHeader = "Valeur",
            Actions = [new("Ajouter", new RelayCommand(() => Sysctl!.Add([new LinuxSysctl()])))],
            Templates = LinuxSysctlViewModel.Templates,
            TemplatesText = "Paramètre courant…",
        };
        Variables = new AdditionListViewModel("Variables", "Aucune variable", AdditionSource.Of(() => Model.Environment, v => new LinuxVariableViewModel(v, services)), OnChanged)
        {
            KindHeader = "Valeur",
            Actions = [new("Ajouter", new RelayCommand(() => Variables!.Add([new LinuxVariable()])))],
        };
        Limits = new AdditionListViewModel("Limites", "Aucune limite", AdditionSource.Of(() => Model.Limits, l => new LinuxLimitViewModel(l, services)), OnChanged)
        {
            NameHeader = "Pour",
            KindHeader = "Ressource",
            ExtraHeader = "Valeur",
            Actions = [new("Ajouter", new RelayCommand(() => Limits!.Add([new LinuxLimit { Item = "nofile" }])))],
        };
        Lists = [Values, Sysctl, Variables, Limits];
        TemporaryFiles = _issues.Track("temporaryFiles", new TextFieldViewModel(
            "Une règle tmpfiles.d par ligne",
            () => string.Join('\n', Model.TemporaryFiles),
            TextFieldViewModel.Free(v => LinuxText.Replace(Model.TemporaryFiles, LinuxText.Lines(v))),
            OnChanged)
        {
            Placeholder = "d /srv/echange 1777 root root 7d",
        });
        Load();
    }

    public override string Title => "Réglages";

    public override string Glyph => "\uE9E9";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 20;

    public override PageSystems Systems => PageSystems.Linux;

    public LinuxImageReadingViewModel Reading { get; }

    public AdditionListViewModel Values { get; }

    public AdditionListViewModel Sysctl { get; }

    public AdditionListViewModel Variables { get; }

    public AdditionListViewModel Limits { get; }

    public TextFieldViewModel TemporaryFiles { get; }

    public string TemporaryFilesHeader => Model.TemporaryFiles.Count == 0 ? "Fichiers temporaires" : $"Fichiers temporaires ({Model.TemporaryFiles.Count})";

    [ObservableProperty]
    private int _selectedTab;

    /// <summary>Réglages affichés.</summary>
    public RowList<LinuxSettingRow> Rows { get; } = [];

    public IReadOnlyList<string> Categories { get; }

    [ObservableProperty]
    private string? _selectedCategory = AllCategories;

    public IReadOnlyList<Choice<LinuxSettingFilter>> Filters { get; } = ListFilters.With(
    [
        new(LinuxSettingFilter.Main, "Pour cette image"),
        new(LinuxSettingFilter.All, "Tous"),
        new(LinuxSettingFilter.Recommended, "Recommandés"),
    ], LinuxSettingFilter.Modified, LinuxSettingFilter.Favorites, LinuxSettingFilter.Different);

    public FavoriteList Favorites => Session.Favorites["linux-settings"];

    [ObservableProperty]
    private LinuxSettingFilter _filter;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsHeader))]
    private LinuxSettingRow? _selectedRow;

    [ObservableProperty]
    private LinuxSettingDetails? _details;

    public string DetailsHeader => SelectedRow?.Name ?? "Détail";

    /// <summary>Lignes sélectionnées, fournies par la vue.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand), nameof(ResetCommand), nameof(ToggleSelectionCommand))]
    private IReadOnlyList<LinuxSettingRow> _selection = [];

    /// <summary>L'image est lue : l'état des réglages est affiché.</summary>
    [ObservableProperty]
    private bool _hasImage;

    public string Summary => $"{DesktopText.Count(Rows.Count, "réglage", "réglages")}, {DesktopText.Count(_all.Count(r => r.IsChosen), "choisi", "choisis")}";

    internal override Task Inspection => Task.WhenAll([base.Inspection, Reading.Completion, _checking.Completion, .. Values.Items.OfType<LinuxConfigValueViewModel>().Select(v => v.Reading)]);

    protected override IReadOnlyList<AdditionListViewModel> Lists { get; }

    private LinuxSettingOptions Model => Session.Preset.Linux.Settings;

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
        ShowChoices();
    }

    protected override void OnChanged()
    {
        base.OnChanged();
        OnPropertyChanged(nameof(TemporaryFilesHeader));
        _ = _checking.Start(async token =>
        {
            await Task.Delay(EditDelay, token);
            ShowWarnings();

            // Un doublon concerne aussi les autres éléments.
            foreach (var list in Lists)
            {
                list.InspectAll();
            }
        });
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Apply() => Choose(Selection, true);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Reset() => Choose(Selection, false);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ToggleSelection() => Choose(Selection, !Selection.All(r => r.IsChosen));

    /// <summary>Applique les réglages recommandés qui concernent l'image.</summary>
    [RelayCommand]
    private void Recommended() => Choose(_catalog.Where(r => r.Entry!.Recommended && r.IsRelevant).ToList(), true);

    /// <summary>Remplace le réglage sélectionné par les valeurs qu'il écrit, modifiables une par une.</summary>
    [RelayCommand]
    private void Expand()
    {
        if (SelectedRow is not { Entry: { } setting } row || !LinuxSettingPreview.TryExpand(setting, row.Value, _families, out var expanded))
        {
            return;
        }

        Set(row.Id, null);
        Model.Values.AddRange(expanded.Values);
        Model.Sysctl.AddRange(expanded.Sysctl);
        Session.MarkDirty();
        Load();
        foreach (var list in Lists)
        {
            list.InspectAll();
        }

        (SelectedTab, var added) = expanded.Values.Count > 0 ? (1, Values) : (2, Sysctl);
        added.Selected = added.Rows[^(expanded.Values.Count > 0 ? expanded.Values.Count : expanded.Sysctl.Count)];
    }

    /// <summary>Nouvelle valeur, dans le fichier de la précédente.</summary>
    private LinuxConfigValue NewValue() => Values.Selected?.Model is LinuxConfigValue last
        ? new LinuxConfigValue { File = last.File, Section = last.Section, Separator = last.Separator, Value = string.Empty }
        : new LinuxConfigValue { Value = string.Empty };

    private void Choose(IReadOnlyList<LinuxSettingRow> rows, bool isApplied)
    {
        foreach (var row in rows.Where(r => r.IsChosen != isApplied))
        {
            Set(row.Id, isApplied ? new LinuxSettingChoiceText(row.Id, null) : null);
        }

        Session.MarkDirty();
        ShowChoices();
        foreach (var row in rows)
        {
            row.RaiseChoice();
        }
    }

    private void Write(LinuxSettingRow row, bool isApplied, string? value)
    {
        Set(row.Id, isApplied ? new LinuxSettingChoiceText(row.Id, value) : null);
        Session.MarkDirty();
        ShowChoices();
        row.RaiseChoice();
    }

    /// <summary>Écrit un réglage à sa place dans le preset ; null le retire.</summary>
    private void Set(string id, LinuxSettingChoiceText? choice)
    {
        var index = Model.Apply.FindIndex(a => LinuxSettingChoiceText.Parse(a).Id == id);
        Model.Apply.RemoveAll(a => LinuxSettingChoiceText.Parse(a).Id == id);
        if (choice is { } written)
        {
            Model.Apply.Insert(index < 0 ? Model.Apply.Count : index, written.ToString());
        }
    }

    private async Task ReadAsync(CancellationToken cancellationToken)
    {
        var services = await _contents.ReadAsync("services", LinuxServiceInventory.Read, cancellationToken);
        var states = services is null ? null : await _contents.ReadAsync("settings", (root, token) =>
        {
            var reader = new LinuxSettingReader(root, services);
            var read = new Dictionary<string, LinuxSettingReading>(StringComparer.Ordinal);
            foreach (var setting in LinuxSettingCatalog.Default.Settings)
            {
                token.ThrowIfCancellationRequested();
                read.Add(setting.Id, reader.Read(setting));
            }

            return read;
        }, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        ShowImage(states ?? []);
    }

    private void ShowImage(Dictionary<string, LinuxSettingReading> states)
    {
        _families = LinuxSettingCatalog.FamiliesOf(Session.LinuxImage);
        HasImage = states.Count > 0;
        foreach (var row in _catalog)
        {
            row.Concerns = row.Entry!.Concerns(_families);
            row.Image = states.GetValueOrDefault(row.Id);
        }

        ShowDetails();
        Refilter();
    }

    private void ShowChoices()
    {
        var chosen = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var text in Model.Apply)
        {
            var (id, value) = LinuxSettingChoiceText.Parse(text);
            chosen[id] = value is { Length: > 0 } ? value : null;
        }

        // Identifiants que le catalogue ne connaît pas : affichés pour pouvoir les retirer.
        var unknown = chosen.Keys.Where(id => LinuxSettingCatalog.Default.Find(id) is null).ToList();
        _all = [.. unknown.Select(id => _all.Find(r => r.Id == id) ?? new LinuxSettingRow(id, null, Write)), .. _catalog];
        foreach (var row in _all)
        {
            row.IsChosen = chosen.TryGetValue(row.Id, out var value);
            row.Value = value;
        }

        ShowWarnings();
        ShowDetails();
        Refilter();
    }

    private void ShowWarnings()
    {
        var start = Section + ".apply[";
        var issues = _issues.Show()
            .Where(i => i.Path!.StartsWith(start, StringComparison.Ordinal))
            .ToLookup(i => LinuxSettingChoiceText.Parse(Model.Apply[int.Parse(i.Path![start.Length..].Split(']')[0], CultureInfo.InvariantCulture)]).Id, IssueNote.Of, StringComparer.Ordinal);
        foreach (var row in _all)
        {
            row.Warning = string.Join(Environment.NewLine, issues[row.Id].Select(i => i.FullText)) is { Length: > 0 } text ? text : null;
        }
    }

    private void ShowDetails() => Details = SelectedRow is not { } row ? null
        : row.Entry is not { } setting ? new LinuxSettingDetails(row, [], false)
        : new LinuxSettingDetails(row, LinuxSettingPreview.Of(setting, row.Value, _families), LinuxSettingPreview.TryExpand(setting, row.Value, _families, out _));

    private void Refilter()
    {
        var terms = ChecklistViewModel.Fold(SearchText).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Rows.ReplaceAll(_all.Where(r =>
            (SelectedCategory is null or AllCategories || r.Category == SelectedCategory)
            && Filter switch
            {
                LinuxSettingFilter.All => true,
                LinuxSettingFilter.Recommended => r.Entry?.Recommended == true,
                LinuxSettingFilter.Modified => r.IsChosen,
                LinuxSettingFilter.Favorites => Favorites.Contains(r.Id),
                LinuxSettingFilter.Different => r.ChangesImage,
                _ => r.IsRelevant || r.IsChosen || terms.Length > 0,
            }
            && terms.All(t => r.SearchKey.Contains(t, StringComparison.Ordinal))).ToList());
        OnPropertyChanged(nameof(Summary));
    }

    public override bool ShowItem(string path, string text)
    {
        (SelectedTab, Filter, SelectedCategory, SearchText) = (0, LinuxSettingFilter.All, AllCategories, text);
        return true;
    }

    partial void OnSearchTextChanged(string value) => Refilter();

    partial void OnSelectedCategoryChanged(string? value) => Refilter();

    partial void OnFilterChanged(LinuxSettingFilter value) => Refilter();

    partial void OnSelectedRowChanged(LinuxSettingRow? value) => ShowDetails();
}
