using Ntlike.Core.Execution;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Downloads.Drivers;

/// <summary>Catalogues des constructeurs, gardés un jour.</summary>
/// <param name="http">Client HTTP.</param>
/// <param name="runner">Lance <c>expand.exe</c> pour un catalogue <c>.cab</c>.</param>
/// <param name="cacheFolder">Dossier des copies.</param>
/// <param name="tools">Outils.</param>
/// <param name="time">Horloge.</param>
/// <param name="sources">Constructeurs ; null = ceux livrés.</param>
public sealed class DriverPackCatalogClient(
    HttpClient http, IProcessRunner runner, string cacheFolder, IToolLocator? tools = null, TimeProvider? time = null, DriverPackSources? sources = null) : IDriverPackCatalog
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly IToolLocator _tools = tools ?? DefaultToolLocator.Instance;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly Dictionary<string, Copy> _copies = new(StringComparer.Ordinal);

    /// <summary>Dossier des copies dans le profil de l'utilisateur.</summary>
    public static string DefaultCacheFolder => Path.Combine(DownloadCatalogService.DefaultCacheFolder, "Pilotes");

    /// <inheritdoc />
    public async Task<DriverPackCatalog> LoadAsync(DriverPackRead read = DriverPackRead.Normal, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var all = (sources ?? DriverPackSources.Default).Sources;
            var results = await Task.WhenAll(all.Select(s => LoadAsync(s, read, cancellationToken))).ConfigureAwait(false);
            foreach (var (source, result) in all.Zip(results))
            {
                if (result.Copy is not null)
                {
                    _copies[source.Name] = result.Copy;
                }
            }

            return new DriverPackCatalog(
                results.SelectMany(r => r.Copy?.Packs ?? []).ToList(),
                all.Zip(results, (s, r) => new DriverPackSourceState(s.Name, r.Copy?.ReadAt, r.Error)).ToList());
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<(Copy? Copy, string? Error)> LoadAsync(DriverPackSource source, DriverPackRead read, CancellationToken cancellationToken)
    {
        var copy = await Task.Run(() => ReadCopy(source), cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        if (read == DriverPackRead.CacheOnly || (read == DriverPackRead.Normal && copy is not null && now - copy.ReadAt < MaxAge && copy.ReadAt <= now.AddMinutes(5)))
        {
            return (copy, null);
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, source.Address);
            var data = await DownloadHttp.GetBytesAsync(http, request, MediaCatalogParser.MaxXmlSize, cancellationToken).ConfigureAwait(false);
            var xml = await ExtractAsync(source, data, cancellationToken).ConfigureAwait(false);
            var packs = await Task.Run(() => DriverCatalogParser.Parse(source, xml), cancellationToken).ConfigureAwait(false);
            Store(source, xml, now);
            return (new Copy(packs, now), null);
        }
        catch (DownloadException ex)
        {
            return (copy, $"{source.Name} : {ex.Message}");
        }
    }

    private async Task<byte[]> ExtractAsync(DriverPackSource source, byte[] data, CancellationToken cancellationToken)
    {
        try
        {
            return await CatalogCabinet.ReadXmlAsync(data, runner, _tools, cancellationToken).ConfigureAwait(false);
        }
        catch (DownloadException ex)
        {
            throw DriverCatalogParser.Unreadable(source, ex);
        }
    }

    /// <summary>Copie en mémoire, sinon celle du disque ; une copie illisible est ignorée.</summary>
    private Copy? ReadCopy(DriverPackSource source)
    {
        if (_copies.TryGetValue(source.Name, out var known))
        {
            return known;
        }

        try
        {
            var path = PathOf(source);
            return File.Exists(path) ? new Copy(DriverCatalogParser.Parse(source, File.ReadAllBytes(path)), new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero)) : null;
        }
        catch (Exception ex) when (ex is DownloadException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Store(DriverPackSource source, byte[] xml, DateTimeOffset now)
    {
        try
        {
            Directory.CreateDirectory(cacheFolder);
            AtomicFile.Write(PathOf(source), xml);
            File.SetLastWriteTimeUtc(PathOf(source), now.UtcDateTime);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sans copie, le catalogue sera relu à la prochaine session.
        }
    }

    private string PathOf(DriverPackSource source) => Path.Combine(cacheFolder, source.Name + ".xml");

    private sealed record Copy(IReadOnlyList<DriverPack> Packs, DateTimeOffset ReadAt);
}
