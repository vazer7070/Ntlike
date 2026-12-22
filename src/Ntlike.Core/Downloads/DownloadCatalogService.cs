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
public sealed record DownloadVersion(string Version, bool IsAvailable, string? PageAddress = null);

/// <summary>Images proposées pour une famille.</summary>
public sealed class DownloadCatalog(WindowsFamily family, IReadOnlyList<DownloadableImage> images, IReadOnlyList<MediaCatalogState> catalogs)
{
    public WindowsFamily Family { get; } = family;

    /// <summary>Images, de la plus récente à la plus ancienne.</summary>
    public IReadOnlyList<DownloadableImage> Images { get; } = images;

    /// <summary>État de chaque catalogue.</summary>
    public IReadOnlyList<MediaCatalogState> Catalogs { get; } = catalogs;

    /// <summary>Date de lecture la plus récente.</summary>
    public DateTimeOffset? Date => Catalogs.Max(c => c.Date);

    /// <summary>Versions, de la plus récente à la plus ancienne ; une version au catalogue injoignable reste listée.</summary>
    public IReadOnlyList<DownloadVersion> Versions { get; } = images
        .Select(i => i.Version)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Select(v => new DownloadVersion(v, true))
        .Concat(catalogs
            .Where(c => c.Version is not null && !images.Any(i => string.Equals(i.Version, c.Version, StringComparison.OrdinalIgnoreCase)))
            .Select(c => new DownloadVersion(c.Version!, false, c.PageAddress)))
        .DistinctBy(v => v.Version, StringComparer.OrdinalIgnoreCase)
        .OrderByDescending(v => ReleaseOrder(family, v.Version))
        .ToList();

    /// <summary>Images répondant à une demande, la meilleure d'abord.</summary>
    public IReadOnlyList<DownloadableImage> Find(DownloadQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Images.Where(query.Matches).ToList();
    }

    private static int ReleaseOrder(WindowsFamily family, string version)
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
    private const long MaxDownloadSize = 32L * 1024 * 1024;
    private const int ParallelReads = 4;

    private static readonly TimeSpan CurrentCatalogLifetime = TimeSpan.FromDays(1);
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(45);

    private readonly HttpClient _http;
    private readonly IProcessRunner _runner;
    private readonly string _cacheFolder;
    private readonly DownloadSources _sources;
    private readonly IToolLocator _tools;
    private readonly TimeProvider _time;

    /// <param name="http">Client créé par <see cref="DownloadHttp.CreateClient"/>.</param>
    /// <param name="runner">Extraction des CAB.</param>
    /// <param name="cacheFolder">Dossier du cache.</param>
    /// <param name="sources">Sources ; null = <see cref="DownloadSources.Default"/>.</param>
    /// <param name="tools">Emplacement de <c>expand.exe</c>.</param>
    /// <param name="time">Horloge.</param>
    public DownloadCatalogService(
        HttpClient http,
        IProcessRunner runner,
        string cacheFolder,
        DownloadSources? sources = null,
        IToolLocator? tools = null,
        TimeProvider? time = null)
    {
        _http = http;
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
        var imports = ReadImports();
        var images = results.SelectMany(r => r.Images)
            .Concat(imports)
            .Concat(_sources.IsoImagesOf(family))
            .Where(i => i.Family == family);
        return new DownloadCatalog(family, MediaCatalogParser.Distinct(images), results.Select(r => r.State).ToList());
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

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            data = await DownloadHttp.GetBytesAsync(_http, request, MaxDownloadSize, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            data = await ReadLocalAsync(location, cancellationToken).ConfigureAwait(false);
        }

        var xml = await CatalogCabinet.ReadXmlAsync(data, _runner, _tools, cancellationToken).ConfigureAwait(false);
        var id = ImportPrefix + Convert.ToHexStringLower(SHA256.HashData(xml))[..12];
        var images = Parse(xml, id);
        Store(id, xml, new CacheInfo { Address = uri is null ? location : uri.GetLeftPart(UriPartial.Path), Date = _time.GetUtcNow() });
        return images;
    }

    /// <summary>Indique si une adresse ou un fichier désigne un catalogue plutôt qu'une image.</summary>
    public static bool LooksLikeCatalog(string addressOrFile)
    {
        var path = DownloadHttp.ParseAddress(addressOrFile)?.AbsolutePath ?? addressOrFile?.Trim().Trim('"') ?? string.Empty;
        return path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".cab", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<(MediaCatalogState State, IReadOnlyList<DownloadableImage> Images)> ReadAsync(
        MediaCatalogSource source,
        bool refresh,
        CancellationToken cancellationToken)
    {
        var info = ReadInfo(source.Id);
        if (source.Address is null)
        {
            return (new MediaCatalogState(source.Id, source.Version, null, "Catalogue à récupérer sur la page Microsoft, puis à importer.", source.Page), []);
        }

        var cached = info is not null && info.Address == source.Address ? ReadCache(source.Id) : null;
        var isFresh = cached is not null && (source.Version is not null || _time.GetUtcNow() - info!.Date < CurrentCatalogLifetime);
        if (isFresh && !refresh)
        {
            return (new MediaCatalogState(source.Id, source.Version, info!.Date, null, source.Page), cached!);
        }

        try
        {
            using var timeout = new CancellationTokenSource(ReadTimeout, _time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            byte[] data;
            try
            {
                data = await FetchAsync(source, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new DownloadException(DownloadErrorKind.Network, "Le serveur de catalogues ne répond pas.", ex);
            }

            var xml = await CatalogCabinet.ReadXmlAsync(data, _runner, _tools, cancellationToken).ConfigureAwait(false);
            var images = Parse(xml, source.Id);
            var date = _time.GetUtcNow();
            Store(source.Id, xml, new CacheInfo { Address = source.Address, Date = date });
            return (new MediaCatalogState(source.Id, source.Version, date, null, source.Page), images);
        }
        catch (DownloadException ex)
        {
            return cached is null
                ? (new MediaCatalogState(source.Id, source.Version, null, ex.Message, source.Page), [])
                : (new MediaCatalogState(source.Id, source.Version, info!.Date, ex.Message, source.Page), cached);
        }
    }

    private async Task<byte[]> FetchAsync(MediaCatalogSource source, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, source.Address);
        return await DownloadHttp.GetBytesAsync(_http, request, MaxDownloadSize, cancellationToken).ConfigureAwait(false);
    }

    private IReadOnlyList<DownloadableImage> Parse(byte[] xml, string id)
    {
        using var stream = new MemoryStream(xml, writable: false);
        var images = MediaCatalogParser.Parse(stream, id).Where(i => IsTrustedHost(i.Address!)).ToList();
        return images.Count > 0
            ? images
            : throw new DownloadException(DownloadErrorKind.InvalidCatalog, "Le catalogue Microsoft ne contient aucun fichier.");
    }

    private List<DownloadableImage> ReadImports()
    {
        try
        {
            return Directory.Exists(_cacheFolder)
                ? Directory.EnumerateFiles(_cacheFolder, ImportPrefix + "*.xml")
                    .Select(Path.GetFileNameWithoutExtension)
                    .Order(StringComparer.Ordinal)
                    .SelectMany(id => ReadCache(id!) ?? [])
                    .ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private IReadOnlyList<DownloadableImage>? ReadCache(string id)
    {
        try
        {
            var path = PathOf(id, ".xml");
            return File.Exists(path) ? Parse(File.ReadAllBytes(path), id) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DownloadException)
        {
            return null;
        }
    }

    private CacheInfo? ReadInfo(string id)
    {
        try
        {
            var path = PathOf(id, ".json");
            return File.Exists(path) ? NtlikeJson.Deserialize<CacheInfo>(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void Store(string id, byte[] xml, CacheInfo info)
    {
        try
        {
            Directory.CreateDirectory(_cacheFolder);
            AtomicFile.Write(PathOf(id, ".xml"), xml);
            AtomicFile.Write(PathOf(id, ".json"), Encoding.UTF8.GetBytes(NtlikeJson.Serialize(info)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sans cache, le catalogue sera relu la prochaine fois.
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

    private sealed class CacheInfo
    {
        public string? Address { get; set; }

        public DateTimeOffset Date { get; set; }
    }
}
