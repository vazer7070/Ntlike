using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Source;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Downloads;
using Ntlike.Core.Imaging;

namespace Ntlike.App.ViewModels.Downloads;

/// <summary>
/// Choix d'une image : système, version, langue, architecture, éditions. Chaque liste dépend des précédentes ; ce que
/// l'utilisateur a choisi est gardé tant que la liste le contient.
/// </summary>
public sealed partial class DownloadChoiceViewModel : ObservableObject
{
    private static readonly StringComparer LabelOrder = StringComparer.Create(CultureInfo.GetCultureInfo("fr-FR"), ignoreCase: true);

    private readonly IDownloadCatalogs _source;
    private readonly DownloadQueue _queue;
    private readonly Dictionary<WindowsFamily, DownloadCatalog> _catalogs = new();
    private readonly List<string> _changedLists = new();
    private CancellationTokenSource? _loading;
    private bool _isRebuilding;

    private Choice<WindowsFamily> _family;
    private Choice<DownloadVersion>? _version;
    private Choice<string>? _language;
    private Choice<ImageArchitecture>? _architecture;
    private Choice<DownloadableImage>? _edition;

    private string? _wantedVersion;
    private string? _wantedLanguage;
    private ImageArchitecture _wantedArchitecture = ImageArchitecture.Amd64;
    private DownloadEditionFamily? _wantedEdition;

    /// <summary>Lecture des catalogues en cours.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Notice))]
    private bool _isLoading;

    /// <summary>Échec imprévu de la dernière lecture.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Notice))]
    private string? _error;

    public DownloadChoiceViewModel(IDownloadCatalogs source, DownloadQueue queue)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _family = Families[0];
    }

    /// <summary>Langue proposée au départ : celle de Windows.</summary>
    public string PreferredLanguage { get; set; } = CultureInfo.InstalledUICulture.Name;

    public IReadOnlyList<Choice<WindowsFamily>> Families { get; } =
    [
        new(WindowsFamily.Windows11, "Windows 11"),
        new(WindowsFamily.Windows10, "Windows 10"),
        new(WindowsFamily.Server, "Windows Server"),
    ];

    public IReadOnlyList<Choice<DownloadVersion>> Versions { get; private set; } = [];

    public IReadOnlyList<Choice<string>> Languages { get; private set; } = [];

    public IReadOnlyList<Choice<ImageArchitecture>> Architectures { get; private set; } = [];

    public IReadOnlyList<Choice<DownloadableImage>> Editions { get; private set; } = [];

    // Une liste déroulante propose null quand son contenu change : ce n'est pas un choix.

    public Choice<WindowsFamily>? SelectedFamily
    {
        get => _family;
        set
        {
            if (value is null || value == _family)
            {
                return;
            }

            _family = value;
            _wantedVersion = null;
            _wantedEdition = null;
            Error = null;
            Rebuild();
            _ = EnsureLoadedAsync();
        }
    }

    public Choice<DownloadVersion>? SelectedVersion
    {
        get => _version;
        set => Choose(value, _version, v => _wantedVersion = v.Version);
    }

    public Choice<string>? SelectedLanguage
    {
        get => _language;
        set => Choose(value, _language, v => _wantedLanguage = v);
    }

    public Choice<ImageArchitecture>? SelectedArchitecture
    {
        get => _architecture;
        set => Choose(value, _architecture, v => _wantedArchitecture = v);
    }

    public Choice<DownloadableImage>? SelectedEdition
    {
        get => _edition;
        set
        {
            if (value is null || _isRebuilding || value == _edition)
            {
                return;
            }

            _edition = value;
            _wantedEdition = value.Value.EditionFamily;
            NotifySelection();
        }
    }

    /// <summary>Image choisie ; null si la version n'a aucun fichier connu.</summary>
    public DownloadableImage? Image => _edition?.Value;

    /// <summary>L'image se télécharge directement ; sinon le bouton ouvre la page Microsoft.</summary>
    public bool CanDownload => Image is { IsDownloadable: true };

    public string ActionText => CanDownload || (Image is null && !HasVersions) ? "Télécharger" : "Ouvrir la page Microsoft";

    /// <summary>Le lien « Page Microsoft » complète le bouton « Télécharger ».</summary>
    public bool ShowsPageLink => ActionText == "Télécharger";

    /// <summary>Taille du téléchargement, si elle est connue.</summary>
    public string? SizeText => Image?.Size is { } size ? DownloadText.Size(size) : null;

    /// <summary>Page officielle correspondant au choix : celle du catalogue manquant passe avant celle d'une image déjà téléchargeable.</summary>
    public string? PageAddress =>
        (CanDownload ? null : Image?.PageAddress) ?? MissingCatalog?.PageAddress ?? Image?.PageAddress ?? _version?.Value.PageAddress ?? _source.PageOf(_family.Value);

    public bool HasVersions => Versions.Count > 0;

    /// <summary>Ce qui demande une action, en une phrase ; null si tout va bien.</summary>
    public string? Notice
    {
        get
        {
            var current = Catalog?.Catalogs.FirstOrDefault(s => s.Version is null && s.Error is not null)?.Error;
            return IsLoading ? null
                : Error is not null ? Error
                : _version is { Value.IsAvailable: false } ? MissingCatalog?.Error ?? "Aucun fichier connu pour cette version."
                : Image is { IsEncrypted: true } ? "Fichier chiffré par Microsoft : inutilisable."
                : Image is { Address: null } ? "Collez ci-dessous l'adresse obtenue sur la page Microsoft."
                : MissingCatalog is { } missing ? "Autres éditions : " + missing.Error
                : current is not null ? current
                : Image is { Format: DownloadFormat.Esd } ? _queue.PreparationBlocker
                : null;
        }
    }

    /// <summary>Date des catalogues affichés.</summary>
    public string? DateText => Catalog?.Date is { } date ? "Catalogue du " + date.ToLocalTime().ToString("d", CultureInfo.GetCultureInfo("fr-FR")) : null;

    /// <summary>Catalogue de la version choisie, s'il n'a pas pu être lu et que l'utilisateur ne l'a pas importé.</summary>
    private MediaCatalogState? MissingCatalog => _version?.Value.Version is { } version && Catalog is { } catalog
        && !catalog.Images.Any(i => i.Format == DownloadFormat.Esd && i.Version.Equals(version, StringComparison.OrdinalIgnoreCase))
            ? catalog.Catalogs.FirstOrDefault(s => !s.IsAvailable && s.Error is not null && version.Equals(s.Version, StringComparison.OrdinalIgnoreCase))
            : null;

    private DownloadCatalog? Catalog => _catalogs.GetValueOrDefault(_family.Value);

    /// <summary>Lit les catalogues du système choisi s'ils ne l'ont pas encore été, ou si aucun n'a répondu.</summary>
    public Task EnsureLoadedAsync() =>
        Catalog is { } catalog && (catalog.Catalogs.Count == 0 || catalog.Catalogs.Any(c => c.IsAvailable)) ? Task.CompletedTask : LoadAsync(refresh: false);

    /// <summary>Affiche les images d'un catalogue que l'utilisateur vient d'ajouter.</summary>
    public async Task ShowAsync(DownloadableImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        _family = Families.First(f => f.Value == image.Family);
        _wantedVersion = image.Version;
        _wantedEdition = null;
        _catalogs.Clear();
        await LoadAsync(refresh: false).ConfigureAwait(true);
    }

    /// <summary>Relit les catalogues chez Microsoft.</summary>
    [RelayCommand]
    private Task RefreshAsync() => LoadAsync(refresh: true);

    private async Task LoadAsync(bool refresh)
    {
        // Pas de Dispose : la lecture remplacée peut encore s'en servir, et la source n'a pas de minuterie.
        _loading?.Cancel();
        var loading = _loading = new CancellationTokenSource();
        var family = _family.Value;
        Error = null;
        IsLoading = true;
        try
        {
            var catalog = await _source.LoadAsync(family, refresh, loading.Token).ConfigureAwait(true);
            if (loading == _loading)
            {
                _catalogs[family] = catalog;
            }
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is DownloadException || SourceErrors.IsExpected(ex))
        {
            if (loading == _loading)
            {
                Error = ex.Message;
            }
        }
        finally
        {
            if (loading == _loading)
            {
                IsLoading = false;
                Rebuild();
            }
        }
    }

    private void Choose<T>(Choice<T>? value, Choice<T>? current, Action<T> remember)
    {
        if (value is null || _isRebuilding || value == current)
        {
            return;
        }

        remember(value.Value);
        Rebuild();
    }

    private void Rebuild()
    {
        _isRebuilding = true;
        try
        {
            Versions = Replace(Versions, (Catalog?.Versions ?? []).Select(v => new Choice<DownloadVersion>(v, v.IsAvailable ? v.Version : v.Version + " (indisponible)")), nameof(Versions));
            _version = Versions.FirstOrDefault(v => v.Value.Version == _wantedVersion) ?? Versions.FirstOrDefault(v => v.Value.IsAvailable) ?? Versions.FirstOrDefault();

            var images = Catalog?.Find(new DownloadQuery { Version = _version?.Value.Version ?? "-" }) ?? [];
            Languages = Replace(
                Languages,
                images.Select(i => i.Language).Distinct(StringComparer.OrdinalIgnoreCase).Select(l => new Choice<string>(l, DownloadLabels.Language(l))).OrderBy(l => l.Label, LabelOrder),
                nameof(Languages));
            _language = PickLanguage();

            images = images.Where(i => _language is not null && i.Language.Equals(_language.Value, StringComparison.OrdinalIgnoreCase)).ToList();
            Architectures = Replace(
                Architectures,
                images.Select(i => i.Architecture).Distinct().Order().Select(a => new Choice<ImageArchitecture>(a, SourceDiagnostics.ArchitectureText(a))),
                nameof(Architectures));
            _architecture = Architectures.FirstOrDefault(a => a.Value == _wantedArchitecture)
                ?? Architectures.FirstOrDefault(a => a.Value == ImageArchitecture.Amd64)
                ?? Architectures.FirstOrDefault();

            images = images.Where(i => i.Architecture == _architecture?.Value).ToList();
            var repeated = images.GroupBy(i => i.EditionText).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
            Editions = Replace(
                Editions,
                images.OrderBy(i => i.EditionFamily).Select(i => new Choice<DownloadableImage>(i, repeated.Contains(i.EditionText) && i.Build is not null ? $"{i.EditionText} · {i.Build}" : i.EditionText)),
                nameof(Editions));
            _edition = Editions.FirstOrDefault(e => e.Value.EditionFamily == _wantedEdition)
                ?? Editions.FirstOrDefault(e => !e.Value.IsEncrypted)
                ?? Editions.FirstOrDefault();

            foreach (var list in _changedLists)
            {
                OnPropertyChanged(list);
            }
        }
        finally
        {
            _changedLists.Clear();
            _isRebuilding = false;
        }

        OnPropertyChanged(nameof(SelectedFamily));
        OnPropertyChanged(nameof(SelectedVersion));
        OnPropertyChanged(nameof(SelectedLanguage));
        OnPropertyChanged(nameof(SelectedArchitecture));
        OnPropertyChanged(nameof(DateText));
        OnPropertyChanged(nameof(HasVersions));
        NotifySelection();
    }

    private Choice<string>? PickLanguage()
    {
        return Find(_wantedLanguage) ?? Find(PreferredLanguage) ?? Near(PreferredLanguage) ?? Find("fr-FR") ?? Find("en-US") ?? Languages.FirstOrDefault();

        Choice<string>? Find(string? tag) => Languages.FirstOrDefault(l => l.Value.Equals(tag, StringComparison.OrdinalIgnoreCase));

        Choice<string>? Near(string tag) => tag.Split('-')[0] is { Length: > 0 } language
            ? Languages.Where(l => l.Value.StartsWith(language + "-", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(l => l.Value.Equals($"{language}-{language}", StringComparison.OrdinalIgnoreCase) || l.Value.Equals("en-US", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault()
            : null;
    }

    /// <summary>Garde la liste affichée si son contenu n'a pas changé : une liste déroulante ouverte n'est pas perturbée.</summary>
    private IReadOnlyList<Choice<T>> Replace<T>(IReadOnlyList<Choice<T>> current, IEnumerable<Choice<T>> items, string property)
    {
        var list = items.ToList();
        if (list.SequenceEqual(current))
        {
            return current;
        }

        _changedLists.Add(property);
        return list;
    }

    private void NotifySelection()
    {
        OnPropertyChanged(nameof(SelectedEdition));
        OnPropertyChanged(nameof(Image));
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(ActionText));
        OnPropertyChanged(nameof(ShowsPageLink));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(PageAddress));
        OnPropertyChanged(nameof(Notice));
    }
}
