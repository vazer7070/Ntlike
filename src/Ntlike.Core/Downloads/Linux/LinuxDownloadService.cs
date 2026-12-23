using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Downloads.Linux;

/// <summary>
/// Versions et fichiers des distributions Linux, lus à la demande sur les sites de leurs éditeurs. Aucune adresse de fichier n'est livrée avec
/// le programme, sauf celles d'un éditeur qui ne donne pas de liste lisible.
/// </summary>
public sealed class LinuxDownloadService
{
    /// <summary>Pages lues au plus pour une version : au-delà, un site a changé de forme.</summary>
    private const int MaxPages = 160;

    private const int MaxDepth = 5;

    /// <summary>Édition d'un fichier que rien ne décrit.</summary>
    private const string OtherEdition = "Autre";

    private static readonly TimeSpan CurrentLifetime = TimeSpan.FromDays(1);
    private static readonly TimeSpan ArchiveLifetime = TimeSpan.FromDays(30);
    private static readonly TimeSpan HeadTimeout = TimeSpan.FromSeconds(30);

    private static readonly Comparer<string> Names = Comparer<string>.Create(LinuxFileNames.Compare);

    private readonly HttpClient _http;
    private readonly LinuxDownloadSources _sources;
    private readonly TimeProvider _time;
    private readonly PageReader _pages;

    /// <param name="http">Client créé par <see cref="DownloadHttp.CreateClient"/>.</param>
    /// <param name="cacheFolder">Dossier du cache.</param>
    /// <param name="sources">Catalogue ; null = celui du programme.</param>
    /// <param name="time">Horloge.</param>
    public LinuxDownloadService(HttpClient http, string cacheFolder, LinuxDownloadSources? sources = null, TimeProvider? time = null)
        : this(http, cacheFolder, sources, time, TimeSpan.FromSeconds(1))
    {
    }

    internal LinuxDownloadService(HttpClient http, string cacheFolder, LinuxDownloadSources? sources, TimeProvider? time, TimeSpan retryDelay)
    {
        _http = http;
        _sources = sources ?? LinuxDownloadSources.Default;
        _time = time ?? TimeProvider.System;
        _pages = new PageReader(http, cacheFolder, _time) { RetryDelay = retryDelay };
    }

    /// <summary>Dossier du cache par défaut, à côté de celui des catalogues Windows.</summary>
    public static string DefaultCacheFolder => Path.Combine(DownloadCatalogService.DefaultCacheFolder, "Linux");

    /// <summary>Systèmes proposés.</summary>
    public IReadOnlyList<LinuxDownloadSystem> Systems => _sources.Systems.Select(s => s.ToSystem()).ToList();

    /// <summary>Système d'un identifiant ou d'un nom ; null s'il est inconnu.</summary>
    public LinuxDownloadSystem? FindSystem(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Systems.FirstOrDefault(s => s.Id.Equals(text.Trim(), StringComparison.OrdinalIgnoreCase) || s.Name.Equals(text.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Versions d'un système. Un site muet est dit dans la liste et n'empêche pas de lire les autres.</summary>
    /// <param name="system">Identifiant du système.</param>
    /// <param name="refresh">Relit les sites même si le cache est récent.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task<LinuxVersionList> GetVersionsAsync(string system, bool refresh = false, CancellationToken cancellationToken = default)
    {
        var source = Source(system);
        var report = new ReadReport();
        var found = await FindVersionsAsync(source, refresh, report, cancellationToken).ConfigureAwait(false);
        return new LinuxVersionList(source.ToSystem(), Sort(source, found.Select(f => f.Version).Distinct(StringComparer.OrdinalIgnoreCase)), report.Date, report.Errors);
    }

    /// <summary>Fichiers d'une version, avec les empreintes publiées.</summary>
    /// <param name="system">Identifiant du système.</param>
    /// <param name="version">Version rendue par <see cref="GetVersionsAsync"/>.</param>
    /// <param name="refresh">Relit les sites même si le cache est récent.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task<LinuxFileList> GetFilesAsync(string system, string version, bool refresh = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        var source = Source(system);
        var report = new ReadReport();
        var versions = await FindVersionsAsync(source, refresh: false, new ReadReport(), cancellationToken).ConfigureAwait(false);
        var described = Describe(source, version);
        var reads = SitesOf(source, version, versions)
            .Select(s => ReadSiteAsync(source, s.Site, version, s.Name, refresh, report, cancellationToken)).ToList();
        var listed = (await Task.WhenAll(reads).ConfigureAwait(false)).SelectMany(f => f);
        var files = listed
            .GroupBy(f => f.Name, StringComparer.Ordinal)
            .Select(g => ToDownload(source, described, g.FirstOrDefault(f => f.Checksum is not null) ?? g.FirstOrDefault(f => f.ChecksumAddress is not null) ?? g.First()))
            .OrderBy(f => EditionRank(source, f.Edition))
            .ThenBy(f => f.Edition, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(f => LinuxFileNames.IsPreviewName(f.FileName))
            .ThenByDescending(f => LinuxFileNames.NumbersOf(f.FileName), Names)
            .ThenBy(f => LinuxFileNames.RankOfFormat(f.FileName))
            .ThenBy(f => LinuxFileNames.RankOf(f.Architecture))
            .ThenBy(f => f.FileName, Names)
            .ThenBy(f => f.FileName, StringComparer.Ordinal)
            .ToList();
        return new LinuxFileList(described, files, report.Date, report.Errors) { Default = Choose(source, files) };
    }

    /// <summary>Fichier d'un texte <c>système</c>, <c>système/version</c> ou <c>système/version/fichier</c> ; null si rien ne correspond.</summary>
    /// <remarks>
    /// Sans version, celle proposée d'abord ; sans fichier, celui proposé d'abord. Une partie d'un nom ou une édition (<c>serveur-arm64</c>)
    /// désigne le fichier proposé d'abord parmi ceux qui y répondent.
    /// </remarks>
    /// <exception cref="DownloadException">Aucun site n'a répondu.</exception>
    public async Task<LinuxDownload?> FindAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var parts = id.Trim().Split('/', 3);
        if (FindSystem(parts[0]) is not { IsListed: true } system)
        {
            return null;
        }

        var versions = await GetVersionsAsync(system.Id, cancellationToken: cancellationToken).ConfigureAwait(false);
        var version = parts.Length > 1 && parts[1].Length > 0 ? versions.Versions.FirstOrDefault(v => IsNamed(v, parts[1])) : versions.Default;
        if (version is null)
        {
            return versions.Versions.Count == 0 && versions.Errors.Count > 0 ? throw new DownloadException(DownloadErrorKind.Network, versions.Errors[0]) : null;
        }

        var files = await GetFilesAsync(system.Id, version.Version, cancellationToken: cancellationToken).ConfigureAwait(false);
        var file = parts.Length <= 2 || parts[2].Length == 0 ? files.Default
            : files.Files.FirstOrDefault(f => f.FileName.Equals(parts[2], StringComparison.Ordinal)) ?? Choose(Source(system.Id), files.Files.Where(f => f.Matches(parts[2])).ToList());
        return file is null && files.Files.Count == 0 && files.Errors.Count > 0 ? throw new DownloadException(DownloadErrorKind.Network, files.Errors[0]) : file;
    }

    /// <summary>La version porte ce nom, ce numéro ou ce nom de code.</summary>
    public static bool IsNamed(LinuxDownloadVersion version, string text)
    {
        ArgumentNullException.ThrowIfNull(version);
        return new[] { version.Version, version.Name, version.Codename }.Any(n => string.Equals(n, text?.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Complète un fichier avant de le télécharger : taille exacte, et empreinte si elle est dans un petit fichier à part.</summary>
    /// <exception cref="DownloadException">Fichier retiré par l'éditeur, ou empreinte publiée mais illisible.</exception>
    public async Task<LinuxDownload> ResolveAsync(LinuxDownload file, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file is { Checksum: null, ChecksumAddress: { } address } && DownloadHttp.ParseAddress(address) is { } checksumAddress)
        {
            var report = new ReadReport();
            var page = await _pages.ReadAsync(checksumAddress, CurrentLifetime, refresh: true, report, cancellationToken).ConfigureAwait(false);
            if (report.Errors.Count > 0)
            {
                throw new DownloadException(DownloadErrorKind.Network, "Empreinte illisible chez l'éditeur : réessayez.");
            }

            // Une empreinte servie par un miroir ne prouve rien de plus que le fichier qu'il sert.
            file = file with { Checksum = page is { IsFromPublisher: true } ? ChecksumList.ReadSingle(page.Text, file.FileName) : null, ChecksumAddress = null };
        }

        return file.Size is null ? file with { Size = await SizeOfAsync(new Uri(file.Address), cancellationToken).ConfigureAwait(false) } : file;
    }

    /// <summary>Taille annoncée par le serveur ; null s'il ne la dit pas.</summary>
    private async Task<long?> SizeOfAsync(Uri address, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(HeadTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        using var request = new HttpRequestMessage(HttpMethod.Head, address);
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Forbidden)
            {
                throw new DownloadException(DownloadErrorKind.NotFound, "Fichier retiré par l'éditeur.");
            }

            return response.IsSuccessStatusCode && response.Content.Headers.ContentLength is > 0 and var size ? size : null;
        }
        catch (Exception ex) when (DownloadHttp.IsNetworkError(ex) || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // Le téléchargement dira lui-même ce qui ne va pas, et reprendra.
            return null;
        }
    }

    private LinuxSystemSource Source(string system) =>
        _sources.Systems.Find(s => s.Id.Equals(system, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"Système inconnu : {system}.", nameof(system));

    private static TimeSpan Lifetime(LinuxSite site) => site.Archive ? ArchiveLifetime : CurrentLifetime;

    private DateOnly Today => DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);

    private async Task<List<FoundVersion>> FindVersionsAsync(LinuxSystemSource source, bool refresh, ReadReport report, CancellationToken cancellationToken)
    {
        var reads = source.Sites.Select(site => ReadVersionsAsync(source, site, refresh, report, cancellationToken)).ToList();
        return (await Task.WhenAll(reads).ConfigureAwait(false)).SelectMany(v => v).Where(v => v.Site.Unreleased || !IsFuture(source, v.Version)).ToList();
    }

    private bool IsFuture(LinuxSystemSource source, string version) => source.Known(version)?.Date > Today;

    private async Task<IReadOnlyList<FoundVersion>> ReadVersionsAsync(
        LinuxSystemSource source, LinuxSite site, bool refresh, ReadReport report, CancellationToken cancellationToken)
    {
        if (site.Newest)
        {
            return [];
        }

        if (site.Index is not { } index)
        {
            var known = KnownVersions(source, site);
            return site.Kind == LinuxSiteKind.NixOs ? [.. known, .. NixVersions(known)] : known;
        }

        var page = await _pages.ReadAsync(IndexOf(source, index), CurrentLifetime, refresh, report, cancellationToken).ConfigureAwait(false);
        List<FoundVersion> found = [];
        if (page is not null)
        {
            try
            {
                found = site.Kind switch
                {
                    LinuxSiteKind.Folders => FoldersOf(source, site, page),
                    LinuxSiteKind.Files => LinksOf(site, page).Select(f => new FoundVersion(site, f.Version!, f.Version!)).DistinctBy(v => v.Version).ToList(),
                    _ => ReadList(site, page).Where(f => f.Version is not null && IsWanted(site, f)).Select(f => new FoundVersion(site, f.Version!, f.Version!)).DistinctBy(v => v.Version).ToList(),
                };
            }
            catch (DownloadException ex)
            {
                report.Fail(page.Address.Host, ex.Message);
            }
        }

        // Liste muette ou sans aucune version : les versions connues restent proposées si leurs fichiers ont une adresse connue.
        return found.Count == 0 && site.Files.Count > 0 ? KnownVersions(source, site) : found;
    }

    private static List<FoundVersion> KnownVersions(LinuxSystemSource source, LinuxSite site) =>
        source.Versions.Where(v => !v.IsSeries && LinuxDownloadSources.IsMatch(site.Only, v.Version)
                && (site.Files.Count == 0 || site.Folders.Count > 0 || site.Files.Any(f => LinuxDownloadSources.IsMatch(f.Only, v.Version))))
            .Select(v => new FoundVersion(site, v.Version, v.Codename ?? v.Version))
            .ToList();

    /// <summary>NixOS sort en mai et en novembre ; un canal pas encore ouvert n'a simplement aucun fichier.</summary>
    private IEnumerable<FoundVersion> NixVersions(List<FoundVersion> known)
    {
        var site = known.Count > 0 ? known[0].Site : null;
        var last = known.Select(k => k.Version).Where(v => char.IsAsciiDigit(v[0])).Max(StringComparer.Ordinal);
        for (var year = 2026; site is not null && last is not null && year <= Today.Year; year++)
        {
            foreach (var month in new[] { 5, 11 })
            {
                var version = $"{year % 100:00}.{month:00}";
                if (string.CompareOrdinal(version, last) > 0 && Today >= new DateOnly(year, month, DateTime.DaysInMonth(year, month)))
                {
                    yield return new FoundVersion(site, version, version);
                }
            }
        }
    }

    /// <summary>Dossiers de versions ; un numéro et un nom de code mènent au même dossier, un seul suffit.</summary>
    private static List<FoundVersion> FoldersOf(LinuxSystemSource source, LinuxSite site, PublisherPage page)
    {
        var found = new Dictionary<string, (string Name, bool IsCodename)>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in FolderListing.Read(page.Text, page.Address).Where(e => e.IsFolder || !e.Name.Contains('.', StringComparison.Ordinal) || char.IsAsciiDigit(e.Name[^1])))
        {
            var match = LinuxPattern(site.Match, folder.Name);
            if (!match.Success)
            {
                continue;
            }

            if (match.Groups["version"] is { Success: true } version)
            {
                found.TryAdd(version.Value, (folder.Name, false));
            }
            else if (source.Versions.Find(v => string.Equals(v.Codename, match.Groups["codename"].Value, StringComparison.OrdinalIgnoreCase)) is { } known)
            {
                found[known.Version] = (folder.Name, true);
            }
        }

        return found.Select(f => new FoundVersion(site, f.Key, f.Value.Name)).ToList();
    }

    private static Match LinuxPattern(string? pattern, string text) =>
        Regex.Match(text, pattern ?? "(?!)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>Images auxquelles mène une page, sur le même serveur, avec la version que dit leur nom.</summary>
    private static IEnumerable<ListedFile> LinksOf(LinuxSite site, PublisherPage page)
    {
        var folder = FolderListing.Read(page.Text, page.Address).Where(e => !e.IsFolder).ToDictionary(e => e.Name, StringComparer.Ordinal);
        return FolderListing.Links(page.Text, page.Address)
            .Select(l => l.Address)
            .Where(a => a.Scheme == Uri.UriSchemeHttps && a.Host == page.Address.Host && a.Query.Length == 0 && LinuxFileNames.IsImage(Uri.UnescapeDataString(a.Segments[^1])))
            .DistinctBy(a => a.AbsoluteUri)
            .Select(a =>
            {
                var name = Uri.UnescapeDataString(a.Segments[^1]);
                var entry = folder.GetValueOrDefault(name);
                return LinuxPattern(site.Match, name) is { Success: true } match
                    ? new ListedFile(VersionIn(match), a) { Date = entry?.Date, Size = entry?.Size, ApproximateSize = entry?.ApproximateSize }
                    : null;
            })
            .OfType<ListedFile>()
            .Where(f => IsWanted(site, f));
    }

    /// <summary>« R9-U6 » se lit 9.6.</summary>
    private static string VersionIn(Match match) =>
        match.Groups["minor"] is { Success: true } minor ? $"{match.Groups["version"].Value}.{minor.Value}" : match.Groups["version"].Value;

    private static bool IsWanted(LinuxSite site, ListedFile file) =>
        LinuxFileNames.IsImage(file.Name) && LinuxDownloadSources.IsMatch(site.Include, file.Name)
            && (site.Exclude is null || !LinuxDownloadSources.IsMatch(site.Exclude, file.Name));

    private static IReadOnlyList<ListedFile> ReadList(LinuxSite site, PublisherPage page) => site.Kind switch
    {
        LinuxSiteKind.Fedora => PublisherLists.Fedora(page.Text),
        LinuxSiteKind.Arch => PublisherLists.Arch(page.Text, new Uri(site.Folders[0])),
        LinuxSiteKind.Manjaro => PublisherLists.Manjaro(page.Text),
        LinuxSiteKind.PopOs => PublisherLists.PopOs(page.Text),
        LinuxSiteKind.NixOs => PublisherLists.NixOs(page.Text, page.Final),
        _ => [],
    };

    private static Uri IndexOf(LinuxSystemSource source, string index) => new(LinuxDownloadSources.Expand(index, source.Id, string.Empty, string.Empty, null));

    /// <summary>Sites qui ont la version ; ceux qui ne valent que pour la dernière d'une série n'y sont que pour elle.</summary>
    private IEnumerable<(LinuxSite Site, string Name)> SitesOf(LinuxSystemSource source, string version, List<FoundVersion> found)
    {
        var known = source.Known(version);
        var isNewest = !found.Any(f => source.Known(f.Version) == known && LinuxFileNames.Compare(f.Version, version) > 0);
        return source.Sites.SelectMany(site =>
            site.Newest
                ? isNewest && known is not null && LinuxDownloadSources.IsMatch(site.Only, version) ? [(site, version)] : Array.Empty<(LinuxSite, string)>()
                : found.Where(f => ReferenceEquals(f.Site, site) && f.Version.Equals(version, StringComparison.OrdinalIgnoreCase)).Select(f => (site, f.Name)));
    }

    private async Task<IReadOnlyList<ListedFile>> ReadSiteAsync(
        LinuxSystemSource source, LinuxSite site, string version, string name, bool refresh, ReadReport report, CancellationToken cancellationToken)
    {
        var codename = source.Known(version)?.Codename;
        var context = new SiteRead(site, refresh, report, cancellationToken);
        var files = new List<ListedFile>();
        try
        {
            switch (site.Kind)
            {
                case LinuxSiteKind.Folders:
                    var root = site.Index is null ? null : IndexOf(source, site.Index);
                    var folders = site.Folders.Select(f => LinuxDownloadSources.Expand(f, source.Id, version, name, codename))
                        .Select(f => root is null ? new Uri(f) : new Uri(root, f));
                    files.AddRange((await Task.WhenAll(folders.Select(f => ReadFolderAsync(context, f, 0))).ConfigureAwait(false)).SelectMany(f => f));
                    break;

                case LinuxSiteKind.Files:
                    if (await context.ReadAsync(_pages, IndexOf(source, site.Index!)).ConfigureAwait(false) is { } page)
                    {
                        files.AddRange(await AddChecksumsAsync(
                            context, LinksOf(site, page).Where(f => f.Version == version).ToList(), FolderListing.Read(page.Text, page.Address)).ConfigureAwait(false));
                    }

                    break;

                default:
                    var lists = (site.Index is { } index ? [index] : site.Folders)
                        .Select(f => context.ReadAsync(_pages, new Uri(LinuxDownloadSources.Expand(f, source.Id, version, name, codename))));
                    files.AddRange((await Task.WhenAll(lists).ConfigureAwait(false)).OfType<PublisherPage>()
                        .SelectMany(p => ReadList(site, p))
                        .Where(f => IsWanted(site, f) && (site.Index is null || f.Version is null || f.Version == version)));
                    break;
            }
        }
        catch (DownloadException ex)
        {
            report.Fail(source.Name, ex.Message);
        }

        return files.Count > 0 ? files : site.Files.Where(f => LinuxDownloadSources.IsMatch(f.Only, version)).Select(f =>
        {
            var address = LinuxDownloadSources.Expand(f.Address, source.Id, version, name, codename);
            var checksum = f.Checksum is null ? null : f.Checksum.StartsWith('.') ? address + f.Checksum : LinuxDownloadSources.Expand(f.Checksum, source.Id, version, name, codename);
            return new ListedFile(version, new Uri(address)) { ChecksumAddress = checksum is null ? null : new Uri(checksum) };
        }).ToList();
    }

    /// <summary>Images d'un dossier et des sous-dossiers voulus, avec leurs empreintes.</summary>
    private async Task<IReadOnlyList<ListedFile>> ReadFolderAsync(SiteRead context, Uri address, int depth)
    {
        if (await context.ReadAsync(_pages, address).ConfigureAwait(false) is not { } page)
        {
            return [];
        }

        var entries = FolderListing.Read(page.Text, page.Address);
        var images = entries.Where(e => !e.IsFolder).Select(e => new ListedFile(null, e.Address) { Date = e.Date, Size = e.Size, ApproximateSize = e.ApproximateSize })
            .Where(f => IsWanted(context.Site, f)).ToList();
        if (images.Exists(f => f.Date is not null))
        {
            // La présentation du dossier peut encore citer un fichier retiré, absent de la liste datée.
            images.RemoveAll(f => f.Date is null);
        }

        var inner = context.Site.Into is null || depth >= MaxDepth
            ? []
            : entries.Where(e => e.IsFolder && LinuxDownloadSources.IsMatch(context.Site.Into, e.Name))
                .Select(e => ReadFolderAsync(context, new Uri(e.Address.AbsoluteUri.TrimEnd('/') + "/"), depth + 1)).ToList();
        return [.. await AddChecksumsAsync(context, images, entries).ConfigureAwait(false), .. (await Task.WhenAll(inner).ConfigureAwait(false)).SelectMany(f => f)];
    }

    /// <summary>Empreintes et tailles : listes du dossier d'abord, sinon le petit fichier qui accompagne chaque image, lu au moment voulu.</summary>
    private async Task<IReadOnlyList<ListedFile>> AddChecksumsAsync(SiteRead context, List<ListedFile> files, IReadOnlyList<FolderEntry> folder)
    {
        if (files.Count == 0)
        {
            return files;
        }

        var known = new Dictionary<string, (string? Checksum, long? Size)>(StringComparer.Ordinal);
        if (folder.FirstOrDefault(e => e.Name == "latest-releases.yaml") is { } alpine && await context.ReadAsync(_pages, alpine.Address).ConfigureAwait(false) is { IsFromPublisher: true } yaml)
        {
            foreach (var (name, value) in PublisherLists.Alpine(yaml.Text))
            {
                known[name] = value;
            }
        }

        foreach (var lists in ChecksumList.In(folder).GroupBy(e => ChecksumList.Rank(e.Name)))
        {
            if (files.TrueForAll(f => known.ContainsKey(f.Name)))
            {
                break;
            }

            foreach (var page in await Task.WhenAll(lists.Select(e => context.ReadAsync(_pages, e.Address))).ConfigureAwait(false))
            {
                foreach (var (name, value) in page is { IsFromPublisher: true } ? ChecksumList.Read(page.Text) : new Dictionary<string, (string, long?)>())
                {
                    known.TryAdd(name, value);
                }
            }
        }

        var byName = folder.ToDictionary(e => e.Name, StringComparer.Ordinal);
        return files.Select(f => known.GetValueOrDefault(f.Name) is { Checksum: not null } value
            ? f with { Checksum = value.Checksum, Size = f.Size ?? value.Size }
            : f with { ChecksumAddress = ChecksumList.For(f.Name, byName)?.Address }).ToList();
    }

    private static LinuxDownload ToDownload(LinuxSystemSource source, LinuxDownloadVersion version, ListedFile file)
    {
        var path = Uri.UnescapeDataString(file.Address.AbsolutePath);
        return new LinuxDownload
        {
            System = source.Id,
            SystemName = source.Name,
            Version = version.Version,
            VersionName = version.Name,
            Edition = source.Editions.Find(e => LinuxDownloadSources.IsMatch(e.Match, path))?.Name ?? (string.IsNullOrWhiteSpace(file.Edition) ? OtherEdition : file.Edition),
            Architecture = file.Architecture ?? LinuxFileNames.ArchitectureIn(file.Name) ?? LinuxFileNames.ArchitectureIn(path) ?? source.Architecture,
            FileName = file.Name,
            Address = file.Address.AbsoluteUri,
            Page = source.Page,
            Size = file.Size,
            ApproximateSize = file.ApproximateSize,
            Date = file.Date,
            Checksum = file.Checksum,
            ChecksumAddress = file.ChecksumAddress?.AbsoluteUri,
            EndOfSupport = version.EndOfSupport,
        };
    }

    private static int EditionRank(LinuxSystemSource source, string edition) =>
        source.Order.IndexOf(edition) is >= 0 and var first ? first
        : source.Editions.FindIndex(e => e.Name == edition) is >= 0 and var index ? source.Order.Count + index
        : edition == OtherEdition ? int.MaxValue : int.MaxValue - 1;

    /// <summary>Fichier proposé d'abord : amd64, final, selon les préférences du système.</summary>
    private static LinuxDownload? Choose(LinuxSystemSource source, List<LinuxDownload> files)
    {
        var common = files.Where(f => f.Architecture is null or "amd64" && !LinuxFileNames.IsPreviewName(f.FileName)).ToList();
        var candidates = common.Count > 0 ? common : files;
        return source.Prefer.Select(p => candidates.Find(f => LinuxDownloadSources.IsMatch(p, f.FileName))).FirstOrDefault(f => f is not null) ?? candidates.FirstOrDefault();
    }

    private List<LinuxDownloadVersion> Sort(LinuxSystemSource source, IEnumerable<string> versions) =>
        versions.OrderByDescending(v => source.Known(v)?.Order ?? 0)
            .ThenByDescending(v => v, Names)
            .Select(v => Describe(source, v))
            .ToList();

    private LinuxDownloadVersion Describe(LinuxSystemSource source, string version)
    {
        var known = source.Known(version);
        var isExact = known is not null && known.Version.Equals(version, StringComparison.OrdinalIgnoreCase);
        var isFuture = known?.Date > Today;
        return new LinuxDownloadVersion(version, (isExact ? known!.Name ?? version : version) + (isFuture ? " (en développement)" : string.Empty))
        {
            IsInDevelopment = isFuture,
            Codename = known?.Codename,
            Date = isExact ? known!.Date : null,
            EndOfSupport = known?.End,
            IsLongTerm = known?.Lts ?? false,
        };
    }

    /// <summary>Version trouvée sur un site, avec le nom de son dossier.</summary>
    private sealed record FoundVersion(LinuxSite Site, string Version, string Name);

    /// <summary>Lecture d'un site pour une version.</summary>
    private sealed record SiteRead(LinuxSite Site, bool Refresh, ReadReport Report, CancellationToken CancellationToken)
    {
        public async Task<PublisherPage?> ReadAsync(PageReader pages, Uri address) =>
            Report.TryCount(MaxPages) ? await pages.ReadAsync(address, Lifetime(Site), Refresh, Report, CancellationToken).ConfigureAwait(false) : null;
    }
}
