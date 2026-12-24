using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;

namespace Ntlike.App.ViewModels.Linux.Packages;

/// <summary>Groupe du catalogue à ajouter.</summary>
public sealed partial class LinuxInstallGroupRow : ObservableObject
{
    private const string Full = ":full";
    private readonly Func<List<string>> _ids;
    private readonly Action _changed;
    private readonly string _search;

    internal LinuxInstallGroupRow(LinuxInstallGroup group, Func<List<string>> ids, Action changed)
    {
        Group = group;
        _ids = ids;
        _changed = changed;
        _search = ChecklistViewModel.Fold($"{group.Id} {group.Name} {group.Category} {group.Notes}");
    }

    public LinuxInstallGroup Group { get; }

    public string Name => Group.Name;

    public string Category => Group.Category ?? string.Empty;

    public string? Notes => Group.Notes;

    /// <summary>Paquets ajoutés pour cette distribution.</summary>
    [ObservableProperty]
    private string? _packages;

    /// <summary>Une version complète existe pour cette distribution.</summary>
    [ObservableProperty]
    private bool _hasFull;

    [ObservableProperty]
    private bool _appliesToImage = true;

    /// <summary>Tous ses paquets sont dans l'image.</summary>
    [ObservableProperty]
    private bool _isInImage;

    public bool IsAdded
    {
        get => _ids().Exists(IsMine);
        set => Write(value, value && IsFull);
    }

    public bool IsFull
    {
        get => _ids().Contains(Group.Id + Full);
        set => Write(value || IsAdded, value);
    }

    internal bool Matches(string foldedSearch) => _search.Contains(foldedSearch, StringComparison.Ordinal);

    internal void Reload()
    {
        OnPropertyChanged(nameof(IsAdded));
        OnPropertyChanged(nameof(IsFull));
    }

    private bool IsMine(string id) => id == Group.Id || id == Group.Id + Full;

    private void Write(bool isAdded, bool isFull)
    {
        if ((isAdded, isFull) != (IsAdded, IsFull))
        {
            var ids = _ids();
            var index = ids.FindIndex(IsMine);
            ids.RemoveAll(IsMine);
            if (isAdded)
            {
                ids.Insert(index < 0 ? ids.Count : index, isFull ? Group.Id + Full : Group.Id);
            }

            _changed();
        }
    }
}

/// <summary>Paquets recommandés ajoutés avec les autres.</summary>
public enum LinuxRecommendedChoice
{
    Distribution,
    Yes,
    No,
}

/// <summary>Groupes, paquets, fichiers et langues ajoutés ; mises à jour.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Packages.LinuxPackageAdditionsView</c>.</remarks>
public sealed partial class LinuxPackageAdditionsViewModel : ObservableObject
{
    private readonly LinuxPackageChoices _choices;
    private readonly LinuxLines _packages;
    private readonly LinuxLines _languages;
    private List<LinuxInstallGroupRow> _allRows = [];

    public LinuxPackageAdditionsViewModel(LinuxPackageChoices choices, AdditionServices services, LinuxSectionChecker checker, LinuxAvailablePackages available)
    {
        _choices = choices ?? throw new ArgumentNullException(nameof(choices));
        ArgumentNullException.ThrowIfNull(services);
        _packages = new LinuxLines(choices, "Paquets", "Aucun paquet", o => o.Packages.Install);
        Search = new LinuxPackageSearchViewModel(choices.Session, available);
        Names = new LinuxPackageNamesViewModel(_packages.Editor, choices, checker, available, Search);
        _languages = new LinuxLines(choices, "Langues", "Aucune langue", o => o.Packages.Languages);
        Files = new PathListEditorViewModel(
            () => Options.Files, choices.Changed, services.Dialogs, () => services.Paths.PresetDirectory, value => choices.Problem(p => p.Linux.Packages.Files.Add(value)))
        {
            Header = "Fichiers",
            EmptyText = "Aucun fichier",
            DialogTitle = "Ajouter des paquets",
            FileFilter = "Paquets (*.deb;*.rpm;*.pkg.tar.*)|*.deb;*.rpm;*.pkg.tar.*|" + AdditionServices.AllFiles,
        };
        choices.OptionsChanged += (_, _) => Load();
        choices.Loaded += (_, _) => ShowImage();
        choices.Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(choices.Session.LinuxImage))
            {
                ShowImage();
            }
        };
        Load();
        ShowImage();
    }

    [ObservableProperty]
    private string _searchText = string.Empty;

    public BulkCollection<LinuxInstallGroupRow> Rows { get; } = [];

    public StringListEditorViewModel Packages => _packages.Editor;

    /// <summary>Lignes de <see cref="Packages"/>, avec leurs remarques.</summary>
    public LinuxPackageNamesViewModel Names { get; }

    /// <summary>Recherche dans les dépôts, par-dessus l'onglet.</summary>
    public LinuxPackageSearchViewModel Search { get; }

    public StringListEditorViewModel Languages => _languages.Editor;

    public PathListEditorViewModel Files { get; }

    public IReadOnlyList<Choice<LinuxRecommendedChoice>> RecommendedChoices { get; } =
        [new(LinuxRecommendedChoice.Distribution, "Choix de la distribution"), new(LinuxRecommendedChoice.Yes, "Ajoutés"), new(LinuxRecommendedChoice.No, "Non ajoutés")];

    public LinuxRecommendedChoice Recommended
    {
        get => Options.Recommended switch { true => LinuxRecommendedChoice.Yes, false => LinuxRecommendedChoice.No, null => LinuxRecommendedChoice.Distribution };
        set => Set(Recommended, value, v => Options.Recommended = v switch { LinuxRecommendedChoice.Yes => true, LinuxRecommendedChoice.No => false, _ => null });
    }

    public IReadOnlyList<Choice<LinuxUpgrade>> Upgrades { get; } =
        Choices.ForEnum<LinuxUpgrade>(u => u switch { LinuxUpgrade.None => "Aucune", LinuxUpgrade.Security => "Correctifs de sécurité", _ => "Toutes" });

    public LinuxUpgrade Upgrade
    {
        get => Options.Upgrade;
        set => Set(Options.Upgrade, value, v => Options.Upgrade = v);
    }

    public IReadOnlyList<Choice<LinuxAutomaticUpdates>> AutomaticChoices { get; } = Choices.ForEnum<LinuxAutomaticUpdates>(a => a switch
    {
        LinuxAutomaticUpdates.Unchanged => "Choix de la distribution",
        LinuxAutomaticUpdates.None => "Aucune",
        LinuxAutomaticUpdates.Security => "Correctifs de sécurité",
        _ => "Toutes",
    });

    public LinuxAutomaticUpdates AutomaticUpdates
    {
        get => Options.AutomaticUpdates;
        set => Set(Options.AutomaticUpdates, value, v => Options.AutomaticUpdates = v);
    }

    internal IReadOnlyList<LinuxInstallGroupRow> AllRows => _allRows;

    private LinuxPackageOptions Options => _choices.Session.Preset.Linux.Packages;

    private void Set<T>(T current, T value, Action<T> write)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            write(value);
            _choices.Changed();
        }
    }

    private void Load()
    {
        var known = LinuxPackageCatalog.Default.InstallGroups;
        var unknown = Options.InstallGroups.Where(id => LinuxPackageCatalog.Default.InstallGroup(id).Group is null).Distinct(StringComparer.Ordinal).ToList();
        if (_allRows.Count != known.Count + unknown.Count || !_allRows.Skip(known.Count).Select(r => r.Group.Id).SequenceEqual(unknown))
        {
            _allRows = [.. _allRows.Count == 0 ? known.OrderBy(g => g.Category, StringComparer.CurrentCultureIgnoreCase).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).Select(Create) : _allRows.Take(known.Count), .. unknown.Select(id => Create(new LinuxInstallGroup { Id = id, Name = id }))];
        }

        _allRows.ForEach(r => r.Reload());
        _packages.Reload(_choices);
        _languages.Reload(_choices);
        if (!Files.Items.SequenceEqual(Options.Files))
        {
            Files.Reload();
        }

        foreach (var property in new[] { nameof(Recommended), nameof(Upgrade), nameof(AutomaticUpdates) })
        {
            OnPropertyChanged(property);
        }

        ShowRows();

        LinuxInstallGroupRow Create(LinuxInstallGroup group) => new(group, () => Options.InstallGroups, _choices.Changed);
    }

    /// <summary>Contenu des groupes pour la distribution de l'image ouverte, Ubuntu par défaut.</summary>
    private void ShowImage()
    {
        var image = _choices.Session.LinuxImage;
        var (family, distribution) = (image?.Family ?? LinuxFamily.Debian, image is null ? "ubuntu" : image.Distribution);
        var installed = _choices.Inventory?.Packages.Select(p => p.Name).ToHashSet(StringComparer.Ordinal) ?? [];
        foreach (var row in _allRows)
        {
            var packages = row.Group.Packages.For(family, distribution);
            row.Packages = packages.Count == 0 ? null : string.Join(", ", packages);
            row.HasFull = row.Group.Full.For(family, distribution).Count > 0;
            row.AppliesToImage = image is null || packages.Count > 0;
            row.IsInImage = packages.Count > 0 && packages.All(installed.Contains);
        }

        ShowRows();
    }

    private void ShowRows()
    {
        var search = ChecklistViewModel.Fold(SearchText.Trim());
        Rows.ReplaceAll(_allRows.Where(r => (r.AppliesToImage || r.IsAdded) && (search.Length == 0 || r.Matches(search))));
    }

    partial void OnSearchTextChanged(string value) => ShowRows();
}
