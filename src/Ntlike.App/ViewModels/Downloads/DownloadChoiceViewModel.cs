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
/// l'utilisateur a choisi est gardé tant que la liste le contient. « Versions plus anciennes… » et « Évaluations… » lisent une
/// source de plus, puis laissent la place à ce qu'elle contient.
/// </summary>
public sealed partial class DownloadChoiceViewModel : ObservableObject
{
    private static readonly StringComparer LabelOrder = StringComparer.Create(CultureInfo.GetCultureInfo("fr-FR"), ignoreCase: true);

    private static readonly Choice<DownloadVersion> OlderVersions = new(new DownloadVersion(string.Empty, false), "Versions plus anciennes…");

    private static readonly Choice<DownloadableImage> Evaluations = new(
        new DownloadableImage { Id = string.Empty, Family = WindowsFamily.Windows11, Version = string.Empty, Language = string.Empty, EditionLabel = string.Empty },
        "Évaluations…");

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
    private string? _wantedImage;
    private bool _lacksEvaluation;

    /// <summary>Lecture d'une source en cours ; ce qui est déjà connu reste utilisable.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Notice), nameof(ActionText), nameof(ShowsPageLink), nameof(CanStart), nameof(IsLoadingVersions))]
    private bool _isLoading;

    /// <summary>La lecture en cours remplit la liste des éditions, et non celle des versions.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoadingVersions))]
    private bool _isLoadingEvaluations;

    /// <summary>Liste des versions dépliée : elle se rouvre quand les versions anciennes sont connues.</summary>
    [ObservableProperty]
    private bool _isVersionListOpen;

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
            _lacksEvaluation = false;
            Error = null;
            Rebuild();
            _ = EnsureLoadedAsync();
        }
    }

    public Choice<DownloadVersion>? SelectedVersion
    {
        get => _version;
        set
        {
            if (value == OlderVersions && !_isRebuilding)
            {
                _ = LoadOlderAsync();
                return;
            }

            Choose(value, _version, v => _wantedVersion = v.Version);
            if (NeedsDetails)
            {
                _ = ReadAsync(null);
            }
        }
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

            if (value == Evaluations)
            {
                _ = LoadEvaluationsAsync();
                return;
            }

            _edition = value;
            _wantedEdition = value.Value.EditionFamily;
            _wantedImage = value.Value.Id;
            _lacksEvaluation = false;
            NotifySelection();
        }
    }

    /// <summary>Image choisie ; null si la version n'a aucun fichier connu.</summary>
    public DownloadableImage? Image => _edition?.Value;

    /// <summary>L'image se télécharge directement ; sinon le bouton ouvre la page Microsoft.</summary>
    public bool CanDownload => Image is { IsDownloadable: true };

    /// <summary>La lecture en cours remplit la liste des versions ou celles qui en dépendent.</summary>
    public bool IsLoadingVersions => IsLoading && !IsLoadingEvaluations;

    /// <summary>Le bouton principal a un effet : télécharger, ou ouvrir la page Microsoft.</summary>
    public bool CanStart => CanDownload || (HasVersions && PageAddress is not null && !(IsLoading && Image is null));

    public string ActionText => CanDownload || (Image is null && (IsLoading || !HasVersions)) ? "Télécharger" : "Ouvrir la page Microsoft";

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
                : _version is { Value: { IsAvailable: false, IsAnnounced: false } } ? MissingCatalog?.Error ?? EvaluationError ?? "Aucun fichier connu pour cette version."
                : Image is { IsEncrypted: true } ? "Fichier chiffré par Microsoft : inutilisable."
                : Image is { Address: null } ? "Collez ci-dessous l'adresse obtenue sur la page Microsoft."
                : _lacksEvaluation ? EvaluationError ?? "Aucune évaluation dans cette langue."
                : MissingCatalog is { } missing ? "Autres éditions : " + missing.Error
                : _family.Value == WindowsFamily.Server && EvaluationError is { } error ? "Autres langues : " + error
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

    /// <summary>Raison de l'échec d'une page d'évaluation de la version choisie.</summary>
    private string? EvaluationError =>
        Catalog?.Evaluations.FirstOrDefault(s => s.Error is not null && s.Version == _version?.Value.Version)?.Error;

    /// <summary>La version choisie est connue de nom seulement, ou ses langues restent à lire sur la page du Centre d'évaluation.</summary>
    private bool NeedsDetails => _version is { Value: { } version } && (version.IsAnnounced || version.HasUnreadEvaluation || (_family.Value == WindowsFamily.Server && HasUnreadEvaluation));

    private bool HasUnreadEvaluation => _version is { Value.Version: { } version } && Catalog?.UnreadEvaluations.Contains(version) == true;

    private DownloadCatalog? Catalog => _catalogs.GetValueOrDefault(_family.Value);

    /// <summary>Lit les catalogues du système choisi s'ils ne l'ont pas encore été, ou si aucun n'a répondu.</summary>
    public Task EnsureLoadedAsync() =>
        Catalog is not { } catalog || (catalog.Catalogs.Count > 0 && !catalog.Catalogs.Any(c => c.IsAvailable)) ? LoadAsync(refresh: false)
        : NeedsDetails && !IsLoading ? ReadAsync(null)
        : Task.CompletedTask;

    /// <summary>Catalogue d'une famille : celui de ces listes s'il est lu, sinon une lecture qui n'y change rien.</summary>
    public async Task<DownloadCatalog?> FindCatalogAsync(WindowsFamily family) =>
        _catalogs.GetValueOrDefault(family) ?? await _source.LoadAsync(family, refresh: false, CancellationToken.None).ConfigureAwait(true);

    /// <summary>Affiche les images d'un catalogue que l'utilisateur vient d'ajouter.</summary>
    public async Task ShowAsync(DownloadableImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        _family = Families.First(f => f.Value == image.Family);
        _wantedVersion = image.Version;
        _wantedEdition = null;
        _wantedImage = null;
        _catalogs.Clear();
        await LoadAsync(refresh: false).ConfigureAwait(true);
    }

    /// <summary>Relit les catalogues chez Microsoft.</summary>
    [RelayCommand]
    private Task RefreshAsync() => LoadAsync(refresh: true);

    private Task LoadAsync(bool refresh)
    {
        var family = _family.Value;
        return ReadAsync(token => _source.LoadAsync(family, refresh, token), refresh);
    }

    /// <summary>Ajoute les versions anciennes et rouvre la liste ; le choix ne change pas.</summary>
    private async Task LoadOlderAsync()
    {
        // La liste déroulante vient d'afficher « Versions plus anciennes… » : elle revient à la version choisie.
        OnPropertyChanged(nameof(SelectedVersion));
        var family = _family.Value;
        var count = Versions.Count;
        var isRead = await ReadAsync(token => _source.LoadOlderAsync(family, token)).ConfigureAwait(true);
        IsVersionListOpen = isRead && _family.Value == family && Catalog is { HasOlderVersions: false } && Versions.Count >= count;
    }

    /// <summary>Lit les pages d'évaluation de la version choisie, puis choisit la première évaluation trouvée.</summary>
    private async Task LoadEvaluationsAsync()
    {
        OnPropertyChanged(nameof(SelectedEdition));
        if (_version?.Value.Version is not { } version)
        {
            return;
        }

        var family = _family.Value;
        var isRead = await ReadAsync(token => _source.LoadEvaluationsAsync(family, version, refresh: false, token), isEditionList: true).ConfigureAwait(true);
        if (!isRead || _family.Value != family || _version?.Value.Version != version)
        {
            return;
        }

        if (Editions.FirstOrDefault(e => e.Value.EvaluationDays is not null) is { } evaluation)
        {
            SelectedEdition = evaluation;
        }
        else
        {
            _lacksEvaluation = true;
            NotifySelection();
        }
    }

    /// <summary>Lit une source, puis ce qui manque à la version choisie ; une nouvelle lecture remplace la précédente.</summary>
    /// <param name="read">Lecture ; null pour ne compléter que la version choisie.</param>
    /// <param name="refresh">Relit aussi la page d'évaluation affichée.</param>
    /// <param name="isEditionList">La lecture remplit la liste des éditions.</param>
    /// <returns>Vrai si la lecture est allée à son terme.</returns>
    private async Task<bool> ReadAsync(Func<CancellationToken, Task<DownloadCatalog>>? read, bool refresh = false, bool isEditionList = false)
    {
        // Pas de Dispose : la lecture remplacée peut encore s'en servir, et la source n'a pas de minuterie.
        _loading?.Cancel();
        var loading = _loading = new CancellationTokenSource();
        var family = _family.Value;
        var isEvaluation = refresh && (family == WindowsFamily.Server || Image?.EvaluationDays is not null);
        Error = null;
        IsLoadingEvaluations = isEditionList;
        IsLoading = true;
        try
        {
            if (read is not null)
            {
                var catalog = await read(loading.Token).ConfigureAwait(true);
                if (loading != _loading)
                {
                    return false;
                }

                _catalogs[family] = catalog;
                Rebuild();
            }

            if (_version is { Value: { } version } && (NeedsDetails || isEvaluation))
            {
                var catalog = version.IsAnnounced && !isEvaluation
                    ? await _source.LoadVersionAsync(family, version.Version, loading.Token).ConfigureAwait(true)
                    : await _source.LoadEvaluationsAsync(family, version.Version, refresh, loading.Token).ConfigureAwait(true);
                if (loading != _loading)
                {
                    return false;
                }

                _catalogs[family] = catalog;
            }

            return true;
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex) when (ex is DownloadException || SourceErrors.IsExpected(ex))
        {
            if (loading == _loading)
            {
                Error = ex.Message;
            }

            return false;
        }
        finally
        {
            if (loading == _loading)
            {
                IsLoading = false;
                IsLoadingEvaluations = false;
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
        _lacksEvaluation = false;
        Error = null;
        Rebuild();
    }

    private void Rebuild()
    {
        _isRebuilding = true;
        try
        {
            Versions = Replace(Versions, (Catalog?.Versions ?? []).Select(v => new Choice<DownloadVersion>(v, v.IsAvailable || v.IsAnnounced || v.HasUnreadEvaluation ? v.Version : v.Version + " (indisponible)"))
                .Concat(Catalog is { HasOlderVersions: true } ? [OlderVersions] : []), nameof(Versions));
            _version = Versions.FirstOrDefault(v => v.Value.Version == _wantedVersion) ?? Versions.FirstOrDefault(v => v.Value.IsAvailable) ?? Versions.FirstOrDefault(v => v != OlderVersions);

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
            var repeated = images.GroupBy(i => i.EditionText).Where(g => g.Count() > 1).ToDictionary(g => g.Key, g => g.Select(i => i.Format).Distinct().Count() > 1);
            Editions = Replace(
                Editions,
                images.OrderBy(i => i.EditionFamily).Select(i => new Choice<DownloadableImage>(i, Label(i)))
                    .Concat(images.Count > 0 && _family.Value != WindowsFamily.Server && HasUnreadEvaluation ? [Evaluations] : []),
                nameof(Editions));
            _edition = Editions.FirstOrDefault(e => e.Value.Id == _wantedImage)
                ?? Editions.FirstOrDefault(e => e.Value.EditionFamily == _wantedEdition)
                ?? Editions.FirstOrDefault(e => !e.Value.IsEncrypted && e != Evaluations)
                ?? Editions.FirstOrDefault(e => e != Evaluations);

            foreach (var list in _changedLists)
            {
                OnPropertyChanged(list);
            }

            // Un même texte est complété par ce qui distingue les fichiers.
            string Label(DownloadableImage image) => !repeated.TryGetValue(image.EditionText, out var differs) ? image.EditionText
                : string.Join(" · ", new[] { image.EditionText, image.Build, differs ? image.Format.ToString().ToUpperInvariant() : null }.Where(t => t is not null));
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
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(ActionText));
        OnPropertyChanged(nameof(ShowsPageLink));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(PageAddress));
        OnPropertyChanged(nameof(Notice));
    }
}
