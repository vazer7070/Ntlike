using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Downloads;

/// <summary>État d'un catalogue après lecture.</summary>
/// <param name="Id">Identifiant (<c>downloads.json</c>, ou <c>import-…</c>).</param>
/// <param name="Version">Version couverte ; null pour un catalogue courant.</param>
/// <param name="Date">Date de lecture chez Microsoft ; null s'il n'a jamais été lu.</param>
/// <param name="Error">Raison de l'échec de la dernière lecture ; null si elle a réussi.</param>
/// <param name="PageAddress">Page officielle où se trouve le catalogue.</param>
public sealed record MediaCatalogState(string Id, string? Version, DateTimeOffset? Date, string? Error, string? PageAddress = null)
{
    /// <summary>Le contenu, même ancien, est utilisable.</summary>
    public bool IsAvailable => Date is not null;
}

/// <summary>Version proposée pour une famille.</summary>
/// <param name="Version">Nom de la version.</param>
/// <param name="IsAvailable">Au moins une image est connue.</param>
/// <param name="PageAddress">Page officielle à ouvrir quand rien n'est connu.</param>
public sealed record DownloadVersion(string Version, bool IsAvailable, string? PageAddress = null)
{
    /// <summary>Annoncée par l'index des versions anciennes ; ses images se lisent par <see cref="DownloadCatalogService.LoadVersionAsync"/>.</summary>
    public bool IsAnnounced { get; init; }

    /// <summary>Aucune image connue, mais une page d'évaluation reste à lire (<see cref="DownloadCatalogService.LoadEvaluationsAsync"/>).</summary>
    public bool HasUnreadEvaluation { get; init; }
}

/// <summary>Images proposées pour une famille.</summary>
/// <param name="family">Famille.</param>
/// <param name="images">Images, de la plus récente à la plus ancienne.</param>
/// <param name="catalogs">État de chaque catalogue.</param>
/// <param name="announced">Versions citées par l'index des versions anciennes.</param>
/// <param name="evaluated">Versions couvertes par une page d'évaluation, avec cette page.</param>
/// <param name="unreadEvaluations">Versions dont une page d'évaluation reste à lire.</param>
public sealed class DownloadCatalog(
    WindowsFamily family,
    IReadOnlyList<DownloadableImage> images,
    IReadOnlyList<MediaCatalogState> catalogs,
    IReadOnlyList<string>? announced = null,
    IReadOnlyList<(string Version, string? Page)>? evaluated = null,
    IReadOnlyList<string>? unreadEvaluations = null)
{
    public WindowsFamily Family { get; } = family;

    /// <summary>Images, de la plus récente à la plus ancienne.</summary>
    public IReadOnlyList<DownloadableImage> Images { get; } = images.OrderByDescending(i => ReleaseOrder(family, i.Version)).ToList();

    /// <summary>État de chaque catalogue.</summary>
    public IReadOnlyList<MediaCatalogState> Catalogs { get; } = catalogs;

    /// <summary>Date de lecture la plus récente.</summary>
    public DateTimeOffset? Date => Catalogs.Max(c => c.Date);

    /// <summary>L'index des versions anciennes n'a pas encore été lu (<see cref="DownloadCatalogService.LoadOlderAsync"/>).</summary>
    public bool HasOlderVersions { get; init; }

    /// <summary>Versions dont une page d'évaluation reste à lire (<see cref="DownloadCatalogService.LoadEvaluationsAsync"/>).</summary>
    public IReadOnlyList<string> UnreadEvaluations { get; } = unreadEvaluations ?? [];

    /// <summary>État des pages d'évaluation déjà demandées, par version.</summary>
    public IReadOnlyList<MediaCatalogState> Evaluations { get; init; } = [];

    /// <summary>Versions, de la plus récente à la plus ancienne ; une version au catalogue injoignable reste listée.</summary>
    public IReadOnlyList<DownloadVersion> Versions { get; } = ListVersions(family, images, catalogs, announced ?? [], evaluated ?? [], unreadEvaluations ?? []);

    /// <summary>Images répondant à une demande, la meilleure d'abord.</summary>
    public IReadOnlyList<DownloadableImage> Find(DownloadQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Images.Where(query.Matches).ToList();
    }

    /// <summary>Images de la version la plus récente de chaque famille, dans son dernier build.</summary>
    public static IReadOnlyList<DownloadableImage> Newest(IEnumerable<DownloadableImage> images)
    {
        ArgumentNullException.ThrowIfNull(images);
        return images
            .GroupBy(i => i.Family)
            .SelectMany(f => f.GroupBy(i => (Release: ReleaseOrder(f.Key, i.Version), MediaCatalogParser.BuildKey(i.Build))).MaxBy(g => g.Key)!)
            .ToList();
    }

    /// <summary>Un catalogue de l'outil de création de support couvre cette version.</summary>
    internal bool HasMediaCatalog(string version) => HasMediaCatalog(Images, version);

    private static bool HasMediaCatalog(IReadOnlyList<DownloadableImage> images, string version) =>
        images.Any(i => i.Format == DownloadFormat.Esd && Same(i.Version, version));

    private static List<DownloadVersion> ListVersions(
        WindowsFamily family,
        IReadOnlyList<DownloadableImage> images,
        IReadOnlyList<MediaCatalogState> catalogs,
        IReadOnlyList<string> announced,
        IReadOnlyList<(string Version, string? Page)> evaluated,
        IReadOnlyList<string> unreadEvaluations)
    {
        var missing = catalogs.Where(c => c is { Version: not null, IsAvailable: false }).ToList();
        return images.Select(i => i.Version)
            .Concat(catalogs.Select(c => c.Version).OfType<string>())
            .Concat(announced)
            .Concat(evaluated.Select(e => e.Version))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(v => new DownloadVersion(
                v,
                images.Any(i => Same(i.Version, v)),
                images.Any(i => Same(i.Version, v)) ? null : missing.Find(c => Same(c.Version, v))?.PageAddress ?? evaluated.FirstOrDefault(e => Same(e.Version, v)).Page)
            {
                HasUnreadEvaluation = !images.Any(i => Same(i.Version, v)) && unreadEvaluations.Contains(v, StringComparer.OrdinalIgnoreCase),
                IsAnnounced = announced.Contains(v, StringComparer.OrdinalIgnoreCase) && !HasMediaCatalog(images, v),
            })
            .OrderByDescending(v => ReleaseOrder(family, v.Version))
            .ToList();
    }

    private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    /// <summary>Rang d'une version : la plus récente a le plus grand.</summary>
    internal static int ReleaseOrder(WindowsFamily family, string version)
    {
        var releases = WindowsReleases.All;
        for (var i = 0; i < releases.Count; i++)
        {
            if (releases[i].Family == family && releases[i].Label.Equals(version, StringComparison.OrdinalIgnoreCase))
            {
                return releases.Count - i;
            }
        }

        // Build inconnu : plus récent que tout ce qui est répertorié.
        return int.TryParse(version, out var build) ? releases.Count + build : 0;
    }
}

/// <summary>Critères de choix ; un critère null accepte tout.</summary>
public sealed record DownloadQuery
{
    public string? Version { get; init; }

    /// <summary>Langue (ex. <c>fr-FR</c>).</summary>
    public string? Language { get; init; }

    public ImageArchitecture? Architecture { get; init; }

    public DownloadEditionFamily? EditionFamily { get; init; }

    /// <summary>Édition contenue (ex. <c>Professional</c>).</summary>
    public string? Edition { get; init; }

    /// <summary>Vrai : évaluations seulement ; faux : sans évaluation.</summary>
    public bool? Evaluation { get; init; }

    public bool Matches(DownloadableImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return Same(Version, image.Version)
            && Same(Language, image.Language)
            && (Architecture is null || Architecture == image.Architecture)
            && (EditionFamily is null || EditionFamily == image.EditionFamily)
            && (Edition is null || image.Editions.Contains(Edition, StringComparer.OrdinalIgnoreCase))
            && (Evaluation is null || Evaluation == image.EvaluationDays is not null);

        static bool Same(string? wanted, string actual) => string.IsNullOrWhiteSpace(wanted) || wanted.Trim().Equals(actual, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Lecture des catalogues de Microsoft, avec un cache daté sur le disque.</summary>
public sealed class DownloadCatalogService
{
    private const string ImportPrefix = "import-";
    private const string OlderPrefix = "older-";
    private const string IndexName = "older";
    private const string EvaluationPrefix = "evaluation-";

    /// <summary>Nombre maximal de catalogues lus pour trouver une version ancienne.</summary>
    private const int MaxOlderReads = 5;

    private const long MaxDownloadSize = 32L * 1024 * 1024;
    private const int ParallelReads = 4;

    private static readonly TimeSpan CurrentCatalogLifetime = TimeSpan.FromDays(1);
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(45);
    private static readonly Lazy<HttpClient> SharedDirectClient = new(static () => DownloadHttp.CreateClient(followRedirects: false));

    private readonly HttpClient _http;
    private readonly IProcessRunner _runner;
    private readonly string _cacheFolder;
    private readonly DownloadSources _sources;
    private readonly IToolLocator _tools;
    private readonly TimeProvider _time;
    private readonly HttpClient? _direct;
    private readonly ConcurrentDictionary<WindowsFamily, FamilyState> _families = new();
    private readonly ConcurrentDictionary<string, EvaluationInfo?> _evaluations = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IReadOnlyList<DownloadableImage>> _kept = new(StringComparer.Ordinal);
    private IndexCopy? _index;

    /// <param name="http">Client créé par <see cref="DownloadHttp.CreateClient"/>.</param>
    /// <param name="runner">Extraction des CAB.</param>
    /// <param name="cacheFolder">Dossier du cache.</param>
    /// <param name="sources">Sources ; null = <see cref="DownloadSources.Default"/>.</param>
    /// <param name="tools">Emplacement de <c>expand.exe</c>.</param>
    /// <param name="time">Horloge.</param>
    /// <param name="direct">Client qui ne suit pas les redirections, pour les pages d'évaluation ; null = client commun.</param>
    public DownloadCatalogService(
        HttpClient http,
        IProcessRunner runner,
        string cacheFolder,
        DownloadSources? sources = null,
        IToolLocator? tools = null,
        TimeProvider? time = null,
        HttpClient? direct = null)
    {
        _http = http;
        _direct = direct;
        _runner = runner;
        _cacheFolder = cacheFolder;
        _sources = sources ?? DownloadSources.Default;
        _tools = tools ?? DefaultToolLocator.Instance;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Dossier du cache par défaut (<c>%LOCALAPPDATA%\NTLike\Catalogues</c>).</summary>
    public static string DefaultCacheFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "NTLike", "Catalogues");

    /// <summary>Hôtes acceptés pour les fichiers d'un catalogue : ceux de Microsoft.</summary>
    internal Func<string, bool> IsTrustedHost { get; init; } = static address =>
        DownloadHttp.ParseAddress(address)?.IdnHost.ToLowerInvariant() is { } host
        && (host.EndsWith(".microsoft.com", StringComparison.Ordinal) || host.EndsWith(".windowsupdate.com", StringComparison.Ordinal));

    private bool IsTrustedSource(string address) => address.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && IsTrustedHost(address);

    /// <summary>Page publique de téléchargement d'une famille.</summary>
    public string? PageOf(WindowsFamily family) => _sources.PageOf(family);

    /// <summary>Images d'une famille. Un catalogue injoignable n'empêche pas de lire les autres.</summary>
    /// <param name="family">Famille.</param>
    /// <param name="refresh">Relit les catalogues chez Microsoft même si le cache est récent.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task<DownloadCatalog> LoadAsync(WindowsFamily family, bool refresh = false, CancellationToken cancellationToken = default)
    {
        using var slots = new SemaphoreSlim(ParallelReads);
        var reads = _sources.Catalogs.Where(c => c.Family == family).Select(async source =>
        {
            await slots.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await ReadAsync(source, refresh, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                slots.Release();
            }
        }).ToList();
        var results = await Task.WhenAll(reads).ConfigureAwait(false);
        var state = _families.GetOrAdd(family, static _ => new FamilyState());
        state.Current = results;
        if (refresh)
        {
            state.Missing.Clear();
            state.Evaluations.Clear();
            if (state.Announced is not null)
            {
                try
                {
                    state.Announced = CatalogSearch.Announce(await ReadIndexAsync(refresh, cancellationToken).ConfigureAwait(false), family, _sources.Releases);
                }
                catch (DownloadException)
                {
                    // Les versions déjà annoncées restent.
                }
            }
        }

        return Compose(family, state);
    }

    /// <summary>
    /// Images répondant à une demande : lit aussi, si la demande en a besoin, l'index des versions anciennes et le catalogue de la version,
    /// ou la page d'évaluation du produit. Une source injoignable est dite dans <see cref="DownloadCatalog.Catalogs"/> ou
    /// <see cref="DownloadCatalog.Evaluations"/>.
    /// </summary>
    /// <param name="family">Famille.</param>
    /// <param name="wanted">Demande.</param>
    /// <param name="refresh">Relit les sources même si le cache est récent.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <returns>Toutes les images connues de la famille, à filtrer par <see cref="DownloadCatalog.Find"/>.</returns>
    public async Task<DownloadCatalog> LoadAsync(WindowsFamily family, DownloadQuery wanted, bool refresh = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        var catalog = await LoadAsync(family, refresh, cancellationToken).ConfigureAwait(false);
        var isEvaluation = wanted.Evaluation == true || family == WindowsFamily.Server
            || wanted.EditionFamily is DownloadEditionFamily.Enterprise or DownloadEditionFamily.Ltsc or DownloadEditionFamily.IotLtsc;
        var version = string.IsNullOrWhiteSpace(wanted.Version) ? null : wanted.Version.Trim();
        if (version is not null && !isEvaluation)
        {
            return await LoadVersionAsync(family, version, refresh, cancellationToken).ConfigureAwait(false);
        }

        if (!isEvaluation)
        {
            return catalog;
        }

        // Sans version, toutes les pages de la famille sont lues.
        var versions = version is not null ? [version] : _sources.EvaluationsOf(family).SelectMany(e => e.Versions).Distinct(StringComparer.OrdinalIgnoreCase);
        var pages = versions.Where(v => refresh || !IsKnown(v)).SelectMany(v => EvaluationsOf(family, v)).DistinctBy(s => s.Id).ToList();
        if (pages.Count == 0)
        {
            return catalog;
        }

        var state = await GetStateAsync(family, cancellationToken).ConfigureAwait(false);
        await ReadEvaluationsAsync(pages, state, refresh, cancellationToken).ConfigureAwait(false);
        return Compose(family, state);

        bool IsKnown(string v) => !string.IsNullOrWhiteSpace(wanted.Language) && catalog.Find(wanted with { Version = v }).Any(i => i is { IsDownloadable: true, HasChecksum: true });
    }

    /// <summary>Ajoute aux versions d'une famille cliente celles de l'index public des versions anciennes, sans lire leurs catalogues.</summary>
    /// <exception cref="DownloadException">Index injoignable ou illisible, et jamais lu auparavant.</exception>
    public async Task<DownloadCatalog> LoadOlderAsync(WindowsFamily family, bool refresh = false, CancellationToken cancellationToken = default)
    {
        var state = await GetStateAsync(family, cancellationToken).ConfigureAwait(false);
        if (family != WindowsFamily.Server)
        {
            state.Announced = CatalogSearch.Announce(await ReadIndexAsync(refresh, cancellationToken).ConfigureAwait(false), family, _sources.Releases);
        }

        return Compose(family, state);
    }

    /// <summary>
    /// Lit le catalogue d'une version ancienne, trouvé par l'index. Un échec est dit dans <see cref="DownloadCatalog.Catalogs"/> ; la version
    /// y garde sa ligne, avec la page de Microsoft.
    /// </summary>
    public async Task<DownloadCatalog> LoadVersionAsync(WindowsFamily family, string version, bool refresh = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        var state = await GetStateAsync(family, cancellationToken).ConfigureAwait(false);
        var catalog = Compose(family, state);
        if (family == WindowsFamily.Server || catalog.HasMediaCatalog(version))
        {
            return catalog;
        }

        // Le nom exact, s'il est connu : « 21h2 » et « 21H2 » désignent la même version.
        version = WindowsReleases.All.FirstOrDefault(r => r.Family == family && r.Label.Equals(version.Trim(), StringComparison.OrdinalIgnoreCase))?.Label ?? version.Trim();
        try
        {
            var index = await ReadIndexAsync(refresh, cancellationToken).ConfigureAwait(false);
            state.Announced = CatalogSearch.Announce(index, family, _sources.Releases);
            await FindOlderAsync(new CatalogSearch(index, family, version, _sources.Releases), family, version, cancellationToken).ConfigureAwait(false);
            state.Missing.TryRemove(version, out _);
        }
        catch (DownloadException ex)
        {
            state.Missing[version] = new MediaCatalogState(OlderPrefix + version, version, null, ex.Message, _sources.PageOf(family));
        }

        return Compose(family, state);
    }

    /// <summary>
    /// Lit les pages d'évaluation qui couvrent une version : une image ISO par langue. Un échec est dit dans
    /// <see cref="DownloadCatalog.Evaluations"/> ; les adresses déjà connues restent.
    /// </summary>
    public async Task<DownloadCatalog> LoadEvaluationsAsync(WindowsFamily family, string version, bool refresh = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        var state = await GetStateAsync(family, cancellationToken).ConfigureAwait(false);
        await ReadEvaluationsAsync(EvaluationsOf(family, version).ToList(), state, refresh, cancellationToken).ConfigureAwait(false);
        return Compose(family, state);
    }

    /// <summary>Lit des pages d'évaluation, quelques-unes à la fois ; celles du jour ne sont pas relues.</summary>
    private async Task ReadEvaluationsAsync(IReadOnlyList<EvaluationSource> sources, FamilyState state, bool refresh, CancellationToken cancellationToken)
    {
        using var slots = new SemaphoreSlim(ParallelReads);
        await Task.WhenAll(sources.Where(s => refresh || !IsFresh(ReadEvaluation(s))).Select(ReadPageAsync).ToList()).ConfigureAwait(false);

        async Task ReadPageAsync(EvaluationSource source)
        {
            await slots.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                using var timeout = new CancellationTokenSource(ReadTimeout, _time);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
                var reader = new EvaluationReader(_http, _direct ?? SharedDirectClient.Value, IsTrustedHost);
                var files = await reader.ReadAsync(source, linked.Token).ConfigureAwait(false);
                var info = new EvaluationInfo { Date = _time.GetUtcNow(), IsComplete = files.IsComplete, Files = files.Files.ToList() };
                _evaluations[source.Id] = info;
                Write(EvaluationPrefix + source.Id, ".json", Encoding.UTF8.GetBytes(NtlikeJson.Serialize(info)));
                state.Evaluations[source.Id] = null;
            }
            catch (DownloadException ex)
            {
                state.Evaluations[source.Id] = ex.Message;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                state.Evaluations[source.Id] = "Le Centre d'évaluation ne répond pas.";
            }
            finally
            {
                slots.Release();
            }
        }
    }

    /// <summary>Image d'un identifiant, y compris parmi les versions anciennes et les évaluations ; null si elle est introuvable.</summary>
    public async Task<DownloadableImage?> FindAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        id = id.Trim();
        var parts = id.ToLowerInvariant().Split('-');
        WindowsFamily? family = parts[0] switch
        {
            "windows11" => WindowsFamily.Windows11,
            "windows10" => WindowsFamily.Windows10,
            "server" or "windowsserver" => WindowsFamily.Server,
            _ => null,
        };
        if (family is not { } known || parts.Length < 2)
        {
            return null;
        }

        var catalog = await LoadAsync(known, refresh: false, cancellationToken).ConfigureAwait(false);
        if (Find() is { } image)
        {
            return image;
        }

        var version = WindowsReleases.All
            .FirstOrDefault(r => r.Family == known && r.Label.Replace(" ", string.Empty, StringComparison.Ordinal).Equals(parts[1], StringComparison.OrdinalIgnoreCase))?.Label ?? parts[1];
        if (!char.IsAsciiDigit(version[0]))
        {
            // Partie d'identifiant (« windows11-enterprise ») : aucune version à chercher.
            return null;
        }

        if (EvaluationsOf(known, version).Any())
        {
            catalog = await LoadEvaluationsAsync(known, version, refresh: false, cancellationToken).ConfigureAwait(false);
        }

        if (Find() is null)
        {
            catalog = await LoadVersionAsync(known, version, refresh: false, cancellationToken).ConfigureAwait(false);
        }

        return Find();

        DownloadableImage? Find() => catalog.Images.FirstOrDefault(i => i.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Ajoute un catalogue récupéré par l'utilisateur sur une page de Microsoft (<c>products.xml</c> ou <c>.cab</c>), par adresse
    /// https ou par chemin de fichier. Il reste disponible ensuite.
    /// </summary>
    /// <returns>Images du catalogue.</returns>
    public async Task<IReadOnlyList<DownloadableImage>> ImportAsync(string addressOrFile, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(addressOrFile);
        var location = addressOrFile.Trim().Trim('"');
        byte[] data;
        var uri = DownloadHttp.ParseAddress(location);
        if (uri is not null)
        {
            if (uri.Scheme != Uri.UriSchemeHttps || !IsTrustedHost(location))
            {
                throw new DownloadException(DownloadErrorKind.InvalidAddress, "Un catalogue doit venir d'une adresse https de Microsoft.");
            }

            data = await FetchAsync(uri.AbsoluteUri, "Le serveur de catalogues ne répond pas.", cancellationToken).ConfigureAwait(false);
        }
        else
        {
            data = await ReadLocalAsync(location, cancellationToken).ConfigureAwait(false);
        }

        var xml = await CatalogCabinet.ReadXmlAsync(data, _runner, _tools, cancellationToken).ConfigureAwait(false);
        var id = ImportPrefix + Convert.ToHexStringLower(SHA256.HashData(xml))[..12];
        var images = Parse(xml, id);
        _kept[id] = images;
        Store(id, xml, new CacheInfo { Address = uri is null ? location : uri.GetLeftPart(UriPartial.Path), Date = _time.GetUtcNow() });
        return images;
    }

    private async Task<FamilyState> GetStateAsync(WindowsFamily family, CancellationToken cancellationToken)
    {
        if (!_families.ContainsKey(family))
        {
            await LoadAsync(family, refresh: false, cancellationToken).ConfigureAwait(false);
        }

        return _families[family];
    }

    /// <summary>Assemble ce qui est connu d'une famille, sans rien demander au réseau.</summary>
    private DownloadCatalog Compose(WindowsFamily family, FamilyState state)
    {
        var known = _sources.IsoImagesOf(family);
        var sources = _sources.EvaluationsOf(family);
        var images = MediaCatalogParser.Distinct(state.Current.SelectMany(r => r.Images)
            .Concat(ReadKept())
            .Concat(sources.SelectMany(s => ReadEvaluation(s)?.Files.Select(f => EvaluationReader.ToImage(f, s, known)) ?? []))
            .Concat(known)
            .Where(i => i.Family == family));
        var catalogs = state.Current.Select(r => r.State).ToList();
        catalogs.AddRange(state.Missing.Values
            .Where(m => !catalogs.Exists(c => string.Equals(c.Version, m.Version, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(m => m.Version, StringComparer.Ordinal)
            .ToList());
        var announced = state.Announced?.Where(v => !state.Missing.ContainsKey(v)).ToList();
        var evaluated = sources.SelectMany(s => s.Versions.Select(v => (Version: v, s.Page))).ToList();
        var versions = images.Select(i => i.Version).Concat(catalogs.Select(c => c.Version).OfType<string>()).Concat(evaluated.Select(e => e.Version))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(v => DownloadCatalog.ReleaseOrder(family, v))
            .ToList();
        var unread = versions
            .Where(v => EvaluationsOf(family, v).Any(s => !state.Evaluations.ContainsKey(s.Id) && !IsFresh(ReadEvaluation(s))))
            .ToList();
        return new DownloadCatalog(family, images, catalogs, announced, evaluated, unread)
        {
            HasOlderVersions = state.Announced is null && _sources.Index is not null && family != WindowsFamily.Server,
            Evaluations = versions
                .SelectMany(v => EvaluationsOf(family, v)
                    .Where(s => state.Evaluations.ContainsKey(s.Id))
                    .Select(s => new MediaCatalogState(s.Id, v, ReadEvaluation(s)?.Date, state.Evaluations[s.Id], s.Page)))
                .ToList(),
        };
    }

    /// <summary>Pages qui couvrent une version : celles qui l'annoncent, celles où elle a été trouvée, et celle de la version courante.</summary>
    private IEnumerable<EvaluationSource> EvaluationsOf(WindowsFamily family, string version)
    {
        var known = _sources.IsoImagesOf(family);
        return _sources.EvaluationsOf(family).Where(s =>
            s.Versions.Contains(version, StringComparer.OrdinalIgnoreCase)
            || (s.IsCurrent && DateOf(version) is { } date && date > DateOf(s.Versions[0]))
            || ReadEvaluation(s)?.Files.Exists(f => EvaluationReader.ToImage(f, s, known).Version.Equals(version, StringComparison.OrdinalIgnoreCase)) == true);

        DateOnly? DateOf(string label) => _sources.Releases.Find(r => r.Family == family && r.Version.Equals(label, StringComparison.OrdinalIgnoreCase))?.Date;
    }

    private bool IsFresh(EvaluationInfo? info) => info is { IsComplete: true } && _time.GetUtcNow() - info.Date < CurrentCatalogLifetime;

    private EvaluationInfo? ReadEvaluation(EvaluationSource source)
    {
        if (_evaluations.TryGetValue(source.Id, out var info))
        {
            return info;
        }

        info = ReadJson<EvaluationInfo>(EvaluationPrefix + source.Id);
        info?.Files.RemoveAll(f => f.Language.Length == 0 || DownloadHttp.ParseAddress(f.Address) is not { } uri || uri.Scheme != Uri.UriSchemeHttps || !IsTrustedHost(f.Address));
        return _evaluations[source.Id] = info;
    }

    /// <summary>Index des versions anciennes : lu une fois par jour au plus ; injoignable, sa dernière copie sert encore.</summary>
    private async Task<IReadOnlyList<CatalogIndexEntry>> ReadIndexAsync(bool refresh, CancellationToken cancellationToken)
    {
        if (_sources.Index is not { } address)
        {
            throw new DownloadException(DownloadErrorKind.NotFound, "Aucune liste des versions anciennes n'est connue.");
        }

        if (_index is null && ReadInfo(IndexName) is { } info && info.Address == address && ReadBytes(IndexName) is { } stored)
        {
            try
            {
                _index = new IndexCopy(CatalogIndex.Parse(stored, IsTrustedSource), info.Date);
            }
            catch (DownloadException)
            {
                // Copie abîmée : l'index est relu.
            }
        }

        if (!refresh && _index is { } known && _time.GetUtcNow() - known.Date < CurrentCatalogLifetime)
        {
            return known.Entries;
        }

        try
        {
            var data = await FetchAsync(address, "Le serveur des versions anciennes ne répond pas.", cancellationToken).ConfigureAwait(false);
            var entries = CatalogIndex.Parse(data, IsTrustedSource);
            var date = _time.GetUtcNow();
            _index = new IndexCopy(entries, date);
            Store(IndexName, data, new CacheInfo { Address = address, Date = date });
            return entries;
        }
        catch (DownloadException) when (_index is not null)
        {
            return _index!.Entries;
        }
    }

    private async Task FindOlderAsync(CatalogSearch search, WindowsFamily family, string version, CancellationToken cancellationToken)
    {
        for (var reads = 0; search.Next() is { } entry;)
        {
            var address = entry.Address.AbsoluteUri;
            var id = OlderPrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(address)))[..12];
            IReadOnlyList<DownloadableImage> images = _kept.GetValueOrDefault(id) ?? ReadCache(id) ?? [];
            if (images.Count == 0)
            {
                if (reads++ == MaxOlderReads)
                {
                    break;
                }

                try
                {
                    var data = await FetchAsync(address, "Le serveur de catalogues ne répond pas.", cancellationToken).ConfigureAwait(false);
                    var xml = await CatalogCabinet.ReadXmlAsync(data, _runner, _tools, cancellationToken).ConfigureAwait(false);
                    images = Parse(xml, id);
                    _kept[id] = images;
                    Store(id, xml, new CacheInfo { Address = address, Date = _time.GetUtcNow() });
                }
                catch (DownloadException ex) when (ex.Kind is DownloadErrorKind.NotFound or DownloadErrorKind.InvalidCatalog or DownloadErrorKind.Forbidden)
                {
                    // Catalogue retiré par Microsoft : un autre peut couvrir la même version.
                }
            }

            var versions = images.Where(i => i.Family == family).Select(i => i.Version).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (versions.Contains(version, StringComparer.OrdinalIgnoreCase))
            {
                return;
            }

            search.Exclude(entry, versions);
        }

        throw new DownloadException(DownloadErrorKind.NotFound, "Microsoft ne propose plus le catalogue de cette version.");
    }

    /// <summary>Indique si une adresse ou un fichier désigne un catalogue plutôt qu'une image.</summary>
    public static bool LooksLikeCatalog(string addressOrFile)
    {
        var path = DownloadHttp.ParseAddress(addressOrFile)?.AbsolutePath ?? addressOrFile?.Trim().Trim('"') ?? string.Empty;
        return path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".cab", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<CatalogReading> ReadAsync(MediaCatalogSource source, bool refresh, CancellationToken cancellationToken)
    {
        var info = ReadInfo(source.Id);
        var cached = info is not null && info.Page == source.Page && (source.Address is null || info.Address == source.Address) ? ReadCache(source.Id) : null;

        // Une version figée n'est lue qu'une fois ; une page peut proposer un catalogue plus récent.
        var isFinal = source is { Version: not null, Address: not null };
        var isFresh = cached is not null && (isFinal || _time.GetUtcNow() - info!.Date < CurrentCatalogLifetime);
        if (isFresh && !refresh)
        {
            return new CatalogReading(new MediaCatalogState(source.Id, source.Version, info!.Date, null, source.Page), cached!);
        }

        try
        {
            var address = source.Address ?? await FindCatalogAsync(source, cancellationToken).ConfigureAwait(false);
            var date = _time.GetUtcNow();
            if (cached is not null && source.Address is null && address == info!.Address && !refresh)
            {
                Write(source.Id, ".json", ToJson(new CacheInfo { Address = address, Page = source.Page, Date = date }));
                return new CatalogReading(new MediaCatalogState(source.Id, source.Version, date, null, source.Page), cached);
            }

            var data = await FetchAsync(address, "Le serveur de catalogues ne répond pas.", cancellationToken).ConfigureAwait(false);
            var xml = await CatalogCabinet.ReadXmlAsync(data, _runner, _tools, cancellationToken).ConfigureAwait(false);
            var images = Parse(xml, source.Id);
            Store(source.Id, xml, new CacheInfo { Address = address, Page = source.Page, Date = date });
            return new CatalogReading(new MediaCatalogState(source.Id, source.Version, date, null, source.Page), images);
        }
        catch (DownloadException ex)
        {
            return cached is null
                ? new CatalogReading(new MediaCatalogState(source.Id, source.Version, null, ex.Message, source.Page), [])
                : new CatalogReading(new MediaCatalogState(source.Id, source.Version, info!.Date, ex.Message, source.Page), cached);
        }
    }

    /// <summary>Adresse du catalogue proposé par une page du Centre de téléchargement.</summary>
    private async Task<string> FindCatalogAsync(MediaCatalogSource source, CancellationToken cancellationToken)
    {
        if (source.Page is not { } page)
        {
            throw new DownloadException(DownloadErrorKind.NotFound, "Adresse du catalogue inconnue.");
        }

        var html = await FetchAsync(page, "La page Microsoft ne répond pas.", cancellationToken).ConfigureAwait(false);
        return DownloadLinks.FindCatalog(Encoding.UTF8.GetString(html), source.Version, IsTrustedSource)?.AbsoluteUri
            ?? throw new DownloadException(DownloadErrorKind.InvalidCatalog, "La page Microsoft ne propose plus de catalogue.");
    }

    private async Task<byte[]> FetchAsync(string address, string noAnswer, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(ReadTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        try
        {
            return await DownloadHttp.GetBytesAsync(_http, request, MaxDownloadSize, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DownloadException(DownloadErrorKind.Network, noAnswer, ex);
        }
    }

    private IReadOnlyList<DownloadableImage> Parse(byte[] xml, string id)
    {
        using var stream = new MemoryStream(xml, writable: false);
        var images = MediaCatalogParser.Parse(stream, id).Where(i => IsTrustedHost(i.Address!)).ToList();
        return images.Count > 0
            ? images
            : throw new DownloadException(DownloadErrorKind.InvalidCatalog, "Le catalogue Microsoft ne contient aucun fichier.");
    }

    /// <summary>Catalogues importés et catalogues anciens déjà lus : leur contenu ne change pas.</summary>
    private List<DownloadableImage> ReadKept()
    {
        try
        {
            if (Directory.Exists(_cacheFolder))
            {
                foreach (var id in new[] { ImportPrefix, OlderPrefix }
                    .SelectMany(p => Directory.EnumerateFiles(_cacheFolder, p + "*.xml"))
                    .Select(p => Path.GetFileNameWithoutExtension(p)!))
                {
                    if (!_kept.ContainsKey(id) && ReadCache(id) is { } images)
                    {
                        _kept[id] = images;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Dossier illisible : seul ce qui est en mémoire sert.
        }

        return _kept.OrderBy(k => k.Key, StringComparer.Ordinal).SelectMany(k => k.Value).ToList();
    }

    private IReadOnlyList<DownloadableImage>? ReadCache(string id)
    {
        try
        {
            return ReadBytes(id) is { } xml ? Parse(xml, id) : null;
        }
        catch (DownloadException)
        {
            return null;
        }
    }

    private byte[]? ReadBytes(string id)
    {
        try
        {
            var path = PathOf(id, ".xml");
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private CacheInfo? ReadInfo(string id) => ReadJson<CacheInfo>(id);

    private T? ReadJson<T>(string id)
        where T : class
    {
        try
        {
            var path = PathOf(id, ".json");
            return File.Exists(path) ? NtlikeJson.Deserialize<T>(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void Store(string id, byte[] xml, CacheInfo info)
    {
        if (Write(id, ".xml", xml))
        {
            Write(id, ".json", ToJson(info));
        }
    }

    private static byte[] ToJson(CacheInfo info) => Encoding.UTF8.GetBytes(NtlikeJson.Serialize(info));

    private bool Write(string id, string extension, byte[] data)
    {
        try
        {
            Directory.CreateDirectory(_cacheFolder);
            AtomicFile.Write(PathOf(id, extension), data);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sans cache, la source sera relue la prochaine fois.
            return false;
        }
    }

    private string PathOf(string id, string extension) => Path.Combine(_cacheFolder, id + extension);

    private static async Task<byte[]> ReadLocalAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            return new FileInfo(path).Length <= MediaCatalogParser.MaxXmlSize
                ? await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false)
                : throw new DownloadException(DownloadErrorKind.InvalidCatalog, "Fichier trop volumineux pour un catalogue Microsoft.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new DownloadException(DownloadErrorKind.NotFound, "Catalogue introuvable.", ex);
        }
    }

    /// <summary>Catalogue courant après lecture.</summary>
    private sealed record CatalogReading(MediaCatalogState State, IReadOnlyList<DownloadableImage> Images);

    /// <summary>Index des versions anciennes et date de sa lecture.</summary>
    private sealed record IndexCopy(IReadOnlyList<CatalogIndexEntry> Entries, DateTimeOffset Date);

    /// <summary>Ce que cette session sait d'une famille.</summary>
    private sealed class FamilyState
    {
        public IReadOnlyList<CatalogReading> Current { get; set; } = [];

        /// <summary>Versions de l'index ; null s'il n'a pas été demandé.</summary>
        public IReadOnlyList<string>? Announced { get; set; }

        /// <summary>Versions anciennes cherchées sans succès.</summary>
        public ConcurrentDictionary<string, MediaCatalogState> Missing { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Pages d'évaluation demandées, avec la raison d'un échec.</summary>
        public ConcurrentDictionary<string, string?> Evaluations { get; } = new(StringComparer.Ordinal);
    }

    private sealed class EvaluationInfo
    {
        public DateTimeOffset Date { get; set; }

        public bool IsComplete { get; set; }

        public List<EvaluationFile> Files { get; set; } = [];
    }

    private sealed class CacheInfo
    {
        public string? Address { get; set; }

        /// <summary>Page où l'adresse a été trouvée.</summary>
        public string? Page { get; set; }

        public DateTimeOffset Date { get; set; }
    }
}
