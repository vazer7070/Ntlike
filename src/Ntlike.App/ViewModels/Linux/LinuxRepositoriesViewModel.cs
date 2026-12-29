using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux.Packages;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Security;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Dépôts de paquets, leurs clés et leurs miroirs (<c>linux.repositories</c>).</summary>
public sealed partial class LinuxRepositoriesViewModel : PageViewModel
{
    private const int RegistrationTab = 4;
    private readonly LinuxPackageChoices _choices;
    private readonly AdditionServices _services;
    private readonly LatestTask _loading = new();
    private readonly BulkCollection<Choice<Func<object>>> _vendors = [];
    private readonly LinuxLines[] _lines;
    private List<LinuxRepositoryRow> _allRows = [];
    private bool _isActive;
    private bool _isStale = true;
    private bool _isRead;

    /// <summary>Onglet : 0 dépôts de l'image, 1 ajouts, 2 miroir et suites, 3 noms et motifs, 4 abonnement.</summary>
    [ObservableProperty]
    private int _selectedTab;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    private bool _isBusy;

    [ObservableProperty]
    private string _searchText = string.Empty;

    public LinuxRepositoriesViewModel(LinuxPackageChoices choices, LinuxContents contents, AdditionServices services, LinuxSectionChecker checker, IEnumerable<ISecretProtector> protectors)
        : base(services.Session)
    {
        _choices = choices ?? throw new ArgumentNullException(nameof(choices));
        _services = services;
        Contents = contents ?? throw new ArgumentNullException(nameof(contents));
        Added = new AdditionListViewModel("Ajouts", "Aucun dépôt", AdditionSource.Of(() => Options.Add, r => new LinuxRepositoryViewModel(r, services)), choices.Changed)
        {
            KindHeader = "Adresse",
            Actions =
            [
                new("Ajouter", new RelayCommand(() => Added!.Add([new LinuxRepository()]))),
                new("Dossier…", new RelayCommand(AddFolder), "Dépôt de l'ordinateur, pour la construction seulement"),
            ],
            Templates = _vendors,
            TemplatesText = "Dépôts connus",
            AddPaths = paths => Added!.Add(paths.Select(services.Paths.ToPortablePath).Select(FromPath)),
        };
        Mirror = MirrorField("Miroir", o => o.Mirror, (o, v) => o.Mirror = v, "https://miroir.example/ubuntu");
        SecurityMirror = MirrorField("Miroir des correctifs de sécurité", o => o.SecurityMirror, (o, v) => o.SecurityMirror = v, null);
        Suites = new LinuxLines(choices, "Suites ajoutées", "Aucune suite", o => o.Repositories.Suites);
        Components = new LinuxLines(choices, "Sections ajoutées", "Aucune section", o => o.Repositories.Components);
        Removed = new LinuxLines(choices, "Retirer", "Aucun dépôt", o => o.Repositories.Remove);
        Disabled = new LinuxLines(choices, "Désactiver", "Aucun dépôt", o => o.Repositories.Disable);
        Enabled = new LinuxLines(choices, "Activer", "Aucun dépôt", o => o.Repositories.Enable);
        _lines = [Suites, Components, Removed, Disabled, Enabled];
        Registration = new LinuxRegistrationViewModel(services, checker, protectors);
        Registration.PropertyChanged += (_, _) =>
        {
            if (!Registration.IsVisible && SelectedTab == RegistrationTab)
            {
                SelectedTab = 0;
            }
        };
        choices.OptionsChanged += (_, _) => ShowOptions();
        services.Session.PresetReplaced += (_, _) => Reload();
        contents.Invalidated += (_, _) => Invalidate();
        contents.PropertyChanged += (_, e) =>
        {
            OnPropertyChanged(nameof(HasSeveralTargets));
            if (e.PropertyName == nameof(LinuxContents.Target))
            {
                Invalidate();
            }
        };
        ShowVendors();
        ShowOptions();
        Reload();
    }

    public override string Title => "Dépôts";

    public override string Glyph => "\uE8F1";

    public override NavGroup Group => NavGroup.Integrate;

    public override int Order => 10;

    public override PageSystems Systems => PageSystems.Linux;

    /// <summary>Systèmes de l'image.</summary>
    public LinuxContents Contents { get; }

    public bool HasSeveralTargets => Contents.Targets.Count > 1;

    /// <summary>Dépôts de l'image, ou ceux que la recherche désigne.</summary>
    public BulkCollection<LinuxRepositoryRow> Rows { get; } = [];

    internal IReadOnlyList<LinuxRepositoryRow> AllRows => _allRows;

    public string EmptyText => Session.LinuxImage is null ? "Aucune image" : IsBusy ? string.Empty : !_isRead ? "Dépôts non lus" : "Aucun dépôt";

    public AdditionListViewModel Added { get; }

    public TextFieldViewModel Mirror { get; }

    public TextFieldViewModel SecurityMirror { get; }

    /// <summary>Le poste garde les miroirs de la distribution.</summary>
    public bool MirrorBuildOnly
    {
        get => Options.MirrorBuildOnly;
        set
        {
            if (value != Options.MirrorBuildOnly)
            {
                Options.MirrorBuildOnly = value;
                _choices.Changed();
            }
        }
    }

    /// <summary>Abonnement à l'éditeur.</summary>
    public LinuxRegistrationViewModel Registration { get; }

    public LinuxLines Suites { get; }

    public LinuxLines Components { get; }

    public LinuxLines Removed { get; }

    public LinuxLines Disabled { get; }

    public LinuxLines Enabled { get; }

    /// <summary>Fin des lectures et des examens en cours.</summary>
    internal Task Completion => Task.WhenAll(_loading.Completion, Added.Inspection, Registration.Checking);

    private LinuxRepositoryOptions Options => Session.Preset.Linux.Repositories;

    public override Task OnActivatedAsync()
    {
        _isActive = true;
        Added.InspectAll();
        _ = Registration.ActivateAsync();
        return _isStale ? _loading.Start(LoadAsync) : Task.CompletedTask;
    }

    public override void OnDeactivated()
    {
        _isActive = false;
        Added.CancelInspection();
        Registration.Deactivate();
    }

    private TextFieldViewModel MirrorField(string label, Func<LinuxRepositoryOptions, string?> read, Action<LinuxRepositoryOptions, string?> write, string? placeholder) => new(
        label,
        () => read(Options),
        text =>
        {
            var value = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
            if (value is not null && _choices.Problem(p => write(p.Linux.Repositories, value)) is not null)
            {
                return "Adresse impossible.";
            }

            write(Options, value);
            return null;
        },
        _choices.Changed) { Placeholder = placeholder };

    private void AddFolder()
    {
        if (_services.OpenFolder("Dépôt de paquets") is { } folder)
        {
            Added.Add([FromPath(folder)]);
        }
    }

    /// <summary>Le nom vient de celui du fichier ou du dossier.</summary>
    private static LinuxRepository FromPath(string path)
    {
        var name = path.TrimEnd('\\', '/');
        name = name[(name.LastIndexOfAny(['\\', '/']) + 1)..];
        var extension = new[] { ".repo", ".deb", ".rpm" }.FirstOrDefault(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));
        name = string.Concat(name[..^(extension?.Length ?? 0)].Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '-')).TrimStart('.', '-', '_');
        return new LinuxRepository { Name = name.Length == 0 ? "depot" : name, Url = path };
    }

    private void Choose(LinuxRepositoryRow row, LinuxRepositoryState state)
    {
        LinuxRepositoryEdits.Set(Options, _allRows.ConvertAll(r => r.Repository), row.Repository, state);
        _choices.Changed();
    }

    /// <summary>Relit le preset.</summary>
    private void ShowOptions()
    {
        foreach (var lines in _lines)
        {
            lines.Reload(_choices);
        }

        foreach (var row in _allRows)
        {
            row.Show(LinuxRepositoryEdits.State(Options, row.Repository));
        }

        Registration.OnOptionsChanged();
        OnPropertyChanged(nameof(MirrorBuildOnly));
    }

    /// <summary>Un autre preset est ouvert.</summary>
    private void Reload()
    {
        Mirror.Reload();
        SecurityMirror.Reload();
        Added.Load();
        if (_isActive)
        {
            Added.InspectAll();
        }
    }

    private void Invalidate()
    {
        _isStale = true;
        ShowVendors();
        Added.OnSessionChanged();
        if (_isActive)
        {
            Added.InspectAll();
            _ = _loading.Start(LoadAsync);
        }
    }

    /// <summary>Dépôts d'éditeurs faits pour l'image ouverte ; tous ceux d'apt sans image.</summary>
    private void ShowVendors()
    {
        var image = Session.LinuxImage;
        var family = image is null or { Family: LinuxFamily.Unknown } ? LinuxFamily.Debian : image.Family;
        _vendors.ReplaceAll(LinuxPackageCatalog.Default.Repositories.Where(r => r.AppliesTo(family, image?.Distribution, image?.Version))
            .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).Select(r => new Choice<Func<object>>(() => r.Create(family, image?.Distribution, image?.Version)!, r.Name)));
    }

    private async Task LoadAsync(CancellationToken token)
    {
        IsBusy = true;
        try
        {
            var repositories = await _choices.ReadAsync("repositories", LinuxRepositoryInventory.Read, token);
            token.ThrowIfCancellationRequested();
            _isRead = repositories is not null;
            _allRows = (repositories ?? []).Select(r => new LinuxRepositoryRow(r, Choose)).ToList();
            _isStale = false;
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsBusy = false;
            }
        }

        foreach (var row in _allRows)
        {
            row.Show(LinuxRepositoryEdits.State(Options, row.Repository));
        }

        ShowRows();
    }

    private void ShowRows()
    {
        var search = SearchText.Trim();
        Rows.ReplaceAll(search.Length == 0 ? _allRows : _allRows.Where(r => r.Matches(search)));
        OnPropertyChanged(nameof(EmptyText));
    }

    /// <summary>Les dépôts connus se choisissent sur l'onglet des ajouts.</summary>
    public override bool ShowItem(string path, string text)
    {
        SelectedTab = 1;
        return true;
    }

    partial void OnSearchTextChanged(string value) => ShowRows();
}
