using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ntlike.Core.Downloads.Updates;

/// <summary>Réglages du client du catalogue.</summary>
public sealed class UpdateCatalogOptions
{
    /// <summary>Adresse du catalogue, avec la barre finale.</summary>
    public Uri BaseAddress { get; init; } = new("https://www.catalog.update.microsoft.com/");

    /// <summary>Dossier des réponses gardées ; null = rien n'est gardé.</summary>
    public string? CacheFolder { get; init; } = DefaultCacheFolder;

    /// <summary>Durée de validité d'une recherche.</summary>
    public TimeSpan SearchLifetime { get; init; } = TimeSpan.FromHours(6);

    /// <summary>Durée de validité d'une liste de fichiers, qui ne change presque jamais.</summary>
    public TimeSpan FilesLifetime { get; init; } = TimeSpan.FromDays(3);

    /// <summary>Temps accordé à une réponse.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Attente avant chaque nouvel essai, quand le catalogue répond par une erreur.</summary>
    public IReadOnlyList<TimeSpan> RetryDelays { get; init; } = [TimeSpan.FromSeconds(3)];

    /// <summary>Domaines d'où un fichier peut venir ; tout autre domaine est refusé.</summary>
    public IReadOnlyList<string> FileHosts { get; init; } = ["microsoft.com", "windowsupdate.com"];

    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary><c>%LOCALAPPDATA%\NTLike\Catalogues\MicrosoftUpdate</c>.</summary>
    public static string DefaultCacheFolder => Path.Combine(DownloadCatalogService.DefaultCacheFolder, "MicrosoftUpdate");
}

/// <summary>
/// Lecture des pages publiques du catalogue Microsoft Update : une demande à la fois, réponses gardées quelques heures.
/// </summary>
public sealed class UpdateCatalogClient(HttpClient client, UpdateCatalogOptions? options = null) : IUpdateCatalog, IDisposable
{
    private const long MaxPageSize = 16 * 1024 * 1024;

    private static readonly JsonSerializerOptions CacheJson = new(JsonSerializerDefaults.Web);

    private readonly UpdateCatalogOptions _options = options ?? new UpdateCatalogOptions();
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <inheritdoc />
    public string SearchAddress(string query) => new Uri(_options.BaseAddress, "Search.aspx?q=" + Uri.EscapeDataString(Clean(query))).AbsoluteUri;

    /// <summary>Page d'une mise à jour, à ouvrir dans le navigateur.</summary>
    public string DetailsAddress(string updateId) => new Uri(_options.BaseAddress, "ScopedViewInline.aspx?updateid=" + Uri.EscapeDataString(updateId)).AbsoluteUri;

    /// <inheritdoc />
    public async Task<CatalogSearchPage> SearchAsync(string query, int page = 1, CatalogRead read = CatalogRead.Normal, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        query = Clean(query);
        var address = SearchAddress(query);
        var key = $"q\n{query.ToUpperInvariant()}\n{page}";
        var result = await ReadAsync<CatalogSearchPage>(key, address, _options.SearchLifetime, read, async token =>
        {
            var parsed = await FetchSearchAsync(address, page, token).ConfigureAwait(false);
            return new CatalogSearchPage
            {
                Query = query, Page = page, Updates = parsed.Updates, HasMore = parsed.HasMore, Address = address, ReadAt = _options.Time.GetUtcNow(),
            };
        }, cancellationToken).ConfigureAwait(false);
        return result with { Address = address };
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CatalogFile>> GetFilesAsync(string updateId, CatalogRead read = CatalogRead.Normal, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(updateId, out var id))
        {
            throw new ArgumentException("Identifiant de mise à jour invalide.", nameof(updateId));
        }

        var text = id.ToString("D");
        var address = DetailsAddress(text);
        var files = await ReadAsync<List<CatalogFile>>("f\n" + text, address, _options.FilesLifetime, read, async token =>
        {
            var html = await FetchAsync(() => FilesRequest(text), address, token).ConfigureAwait(false);
            var found = CatalogPageParser.ParseFiles(html);
            if (found.Count == 0)
            {
                throw NotUnderstood(address);
            }

            return found.ToList();
        }, cancellationToken).ConfigureAwait(false);

        // Contrôle à chaque lecture : le cache est un fichier que tout le monde peut modifier.
        return files.All(f => IsTrusted(f.Address))
            ? files
            : throw new UpdateCatalogException(CatalogErrorKind.NotUnderstood, "Le catalogue propose un fichier hors des serveurs de Microsoft.", address);
    }

    public void Dispose() => _gate.Dispose();

    private static string Clean(string query) => string.Join(' ', query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private bool IsTrusted(string address) => DownloadHttp.ParseAddress(address) is { } uri
        && _options.FileHosts.Any(h => uri.Host.Equals(h, StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));

    private async Task<ParsedSearch> FetchSearchAsync(string address, int page, CancellationToken cancellationToken)
    {
        // Le numéro de page de l'adresse part de zéro ou de un selon les sources : le numéro annoncé par la page tranche.
        var parameter = page - 1;
        for (var attempt = 0; ; attempt++)
        {
            var current = page == 1 ? address : address + "&p=" + parameter.ToString(CultureInfo.InvariantCulture);
            var html = await FetchAsync(() => new HttpRequestMessage(HttpMethod.Get, current), address, cancellationToken).ConfigureAwait(false);
            var parsed = CatalogPageParser.ParseSearch(html);
            if (!parsed.IsUnderstood)
            {
                throw NotUnderstood(address);
            }

            if (parsed.Page is not { } announced || announced == page)
            {
                return parsed;
            }

            if (attempt > 0 || page == 1)
            {
                // Page inexistante : le catalogue en montre une autre.
                return page == 1 ? parsed : new ParsedSearch { IsUnderstood = true };
            }

            parameter += page - announced;
        }
    }

    private HttpRequestMessage FilesRequest(string id) => new(HttpMethod.Post, new Uri(_options.BaseAddress, "DownloadDialog.aspx"))
    {
        Content = new FormUrlEncodedContent([new("updateIDs", $$"""[{"size":0,"languages":"","uidInfo":"{{id}}","updateID":"{{id}}"}]""")]),
    };

    private async Task<string> FetchAsync(Func<HttpRequestMessage> create, string page, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            UpdateCatalogException failure;
            try
            {
                using var request = create();
                request.Headers.AcceptLanguage.Add(new StringWithQualityHeaderValue("en-US"));
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                limit.CancelAfter(_options.Timeout);
                byte[] data;
                try
                {
                    data = await DownloadHttp.GetBytesAsync(client, request, MaxPageSize, limit.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new DownloadException(DownloadErrorKind.Network, "Le serveur ne répond pas.", ex);
                }

                var html = Encoding.UTF8.GetString(data);
                if (CatalogPageParser.ErrorNumber(html) is not { } number)
                {
                    return html;
                }

                failure = new UpdateCatalogException(
                    CatalogErrorKind.Server,
                    number.Length == 0 ? "Le catalogue Microsoft répond par une erreur." : $"Le catalogue Microsoft répond par l'erreur {number}.",
                    page);
            }
            catch (DownloadException ex) when (ex.Kind == DownloadErrorKind.Server)
            {
                failure = new UpdateCatalogException(CatalogErrorKind.Server, "Catalogue Microsoft : " + Lower(ex.Message), page, ex);
            }
            catch (DownloadException ex)
            {
                var kind = ex.Kind switch
                {
                    DownloadErrorKind.Network or DownloadErrorKind.ProxyAuthentication => CatalogErrorKind.Network,
                    DownloadErrorKind.InvalidCatalog => CatalogErrorKind.NotUnderstood,
                    _ => CatalogErrorKind.Server,
                };
                var message = ex.Kind == DownloadErrorKind.NotFound ? "page introuvable (404)." : Lower(ex.Message);
                throw new UpdateCatalogException(kind, "Catalogue Microsoft : " + message, page, ex);
            }

            if (attempt >= _options.RetryDelays.Count)
            {
                throw failure;
            }

            await Task.Delay(_options.RetryDelays[attempt], _options.Time, cancellationToken).ConfigureAwait(false);
        }
    }

    private static string Lower(string message) => char.ToLowerInvariant(message[0]) + message[1..];

    private static UpdateCatalogException NotUnderstood(string address) =>
        new(CatalogErrorKind.NotUnderstood, "Page du catalogue Microsoft non comprise : ouvrez-la dans le navigateur.", address);

    private async Task<T> ReadAsync<T>(string key, string address, TimeSpan lifetime, CatalogRead read, Func<CancellationToken, Task<T>> fetch, CancellationToken cancellationToken)
        where T : class
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var path = CachePath(key);
            if (read != CatalogRead.Refresh && ReadCache<T>(path, key) is { } entry)
            {
                var age = _options.Time.GetUtcNow() - entry.Date;
                if (read == CatalogRead.CacheOnly || (age >= TimeSpan.Zero && age < lifetime))
                {
                    return entry.Value;
                }
            }

            if (read == CatalogRead.CacheOnly)
            {
                throw new UpdateCatalogException(CatalogErrorKind.NotCached, "Recherche pas encore faite dans le catalogue Microsoft.", address);
            }

            var value = await fetch(cancellationToken).ConfigureAwait(false);
            WriteCache(path, new CacheEntry<T>(key, _options.Time.GetUtcNow(), value));
            return value;
        }
        finally
        {
            _gate.Release();
        }
    }

    private string? CachePath(string key) => _options.CacheFolder is { Length: > 0 } folder
        ? Path.Combine(folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32] + ".json")
        : null;

    private static CacheEntry<T>? ReadCache<T>(string? path, string key)
        where T : class
    {
        try
        {
            return path is not null && File.Exists(path)
                && JsonSerializer.Deserialize<CacheEntry<T>>(File.ReadAllBytes(path), CacheJson) is { Value: not null } entry && entry.Key == key
                ? entry
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static void WriteCache<T>(string? path, CacheEntry<T> entry)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(entry, CacheJson));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Cache facultatif : la réponse est là.
        }
    }

    private sealed record CacheEntry<T>(string Key, DateTimeOffset Date, T Value);
}
