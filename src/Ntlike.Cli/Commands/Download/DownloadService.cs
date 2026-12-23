using System.Text.RegularExpressions;
using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;

namespace Ntlike.Cli.Commands.Download;

/// <summary>Clients HTTP des téléchargements (remplaçables dans les tests).</summary>
internal sealed class DownloadConnection(HttpClient? client = null) : IDisposable
{
    private readonly Lazy<HttpClient> _client = new(() => client ?? DownloadHttp.CreateClient());
    private readonly Lazy<HttpClient> _direct = new(() => client ?? DownloadHttp.CreateClient(followRedirects: false));

    public HttpClient Client => _client.Value;

    /// <summary>Client qui ne suit pas les redirections, pour les pages d'évaluation.</summary>
    public HttpClient Direct => _direct.Value;

    public void Dispose()
    {
        foreach (var created in new[] { _client, _direct }.Where(c => c.IsValueCreated))
        {
            created.Value.Dispose();
        }
    }
}

/// <summary>Version proposée, telle que l'écrit <c>download list --versions --json</c>.</summary>
internal sealed record DownloadVersionJson(WindowsFamily Family, string Version, bool Available, string? PageAddress);

/// <summary>Catalogues d'images et téléchargements des commandes <c>ntlike download</c>.</summary>
internal sealed partial class DownloadService(DownloadConnection connection, IProcessRunner runner, IToolLocator tools, IDismService dism, IHostEnvironment host)
{
    private static readonly WindowsFamily[] Families = [WindowsFamily.Windows11, WindowsFamily.Windows10, WindowsFamily.Server];

    private DownloadCatalogService? _catalogs;

    /// <summary>Sources ; celles de NTLike par défaut.</summary>
    public DownloadSources? Sources { get; init; }

    /// <summary>Dossier des catalogues lus.</summary>
    public string CacheFolder { get; init; } = DownloadCatalogService.DefaultCacheFolder;

    private ImageDownloader Downloader => new(new FileDownloader(connection.Client), new MediaPreparer(dism));

    private DownloadCatalogService Catalogs => _catalogs ??= new DownloadCatalogService(connection.Client, runner, CacheFolder, Sources, tools, direct: connection.Direct);

    /// <summary>Lit <c>windows11</c>, <c>w10</c>, <c>server</c>… ; null si le nom est inconnu.</summary>
    public static WindowsFamily? ParseFamily(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "windows11" or "win11" or "w11" or "11" => WindowsFamily.Windows11,
        "windows10" or "win10" or "w10" or "10" => WindowsFamily.Windows10,
        "server" or "windowsserver" or "wserver" => WindowsFamily.Server,
        _ => null,
    };

    /// <summary>Identifiant sans la langue ni l'empreinte de nom : commun aux langues d'une même image.</summary>
    public static string GroupId(DownloadableImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        var id = image.Id.Replace("-" + image.Language.ToLowerInvariant(), string.Empty, StringComparison.Ordinal);
        return image.CatalogId is null ? id : NameHash().Replace(id, string.Empty);
    }

    /// <summary>Images répondant à une demande, dans une famille ou dans toutes, et raisons des sources illisibles.</summary>
    public async Task<(IReadOnlyList<DownloadableImage> Images, IReadOnlyList<string> Problems)> ListAsync(WindowsFamily? family, DownloadQuery query, bool refresh, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var images = new List<DownloadableImage>();
        var problems = new List<string>();
        foreach (var one in family is { } wanted ? [wanted] : FamiliesOf(query.Version))
        {
            var catalog = await Catalogs.LoadAsync(one, query, refresh, cancellationToken).ConfigureAwait(false);
            images.AddRange(catalog.Find(query));
            problems.AddRange(Problems(catalog, query.Version));
        }

        return (images, problems);
    }

    /// <summary>Versions d'une famille, ou de toutes, anciennes comprises.</summary>
    public async Task<(IReadOnlyList<DownloadVersionJson> Versions, IReadOnlyList<string> Problems)> ListVersionsAsync(WindowsFamily? family, bool refresh, CancellationToken cancellationToken)
    {
        var versions = new List<DownloadVersionJson>();
        var problems = new List<string>();
        foreach (var one in family is { } wanted ? [wanted] : Families)
        {
            var catalog = await Catalogs.LoadAsync(one, refresh, cancellationToken).ConfigureAwait(false);
            try
            {
                catalog = await Catalogs.LoadOlderAsync(one, refresh, cancellationToken).ConfigureAwait(false);
            }
            catch (DownloadException ex)
            {
                problems.Add($"{WindowsReleases.NameOf(one)}, versions anciennes : {ex.Message}");
            }

            versions.AddRange(catalog.Versions.Select(v => new DownloadVersionJson(one, v.Version, v.IsAvailable || v.IsAnnounced, v.PageAddress)));
            problems.AddRange(Problems(catalog, null));
        }

        return (versions, problems);
    }

    /// <summary>Ajoute un catalogue <c>products.xml</c> ou <c>.cab</c> aux images proposées.</summary>
    public Task<IReadOnlyList<DownloadableImage>> ImportAsync(string addressOrFile, CancellationToken cancellationToken) => Catalogs.ImportAsync(addressOrFile, cancellationToken);

    /// <summary>
    /// Image désignée par un identifiant complet, avec ou sans langue, ou par une partie (<c>windows11-consumer</c>) : dans la langue
    /// demandée, x64 de préférence, la version et le build les plus récents.
    /// </summary>
    /// <exception cref="CliException">Aucune image, ou plusieurs.</exception>
    public async Task<DownloadableImage> FindAsync(string id, string? language, Action<string> warn, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(warn);
        var request = new Request(id);
        var wanted = string.IsNullOrWhiteSpace(language) ? null : language.Trim();
        var known = request.Complete(KnownImages());
        var found = (wanted is null ? known.Count == 1 : known.Exists(IsWanted)) ? known : await SearchAsync(request, warn, cancellationToken).ConfigureAwait(false);
        if (found.Count == 0)
        {
            throw Unknown(request.Name);
        }

        var complete = request.Complete(found);
        var matching = complete.Exists(IsWanted) || complete.Exists(i => i.Id.Equals(request.Name, StringComparison.OrdinalIgnoreCase)) ? complete : found;
        matching = matching.FindAll(IsWanted);
        if (matching.Count == 0)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Langue absente pour {request.Name} : {wanted}.", "Langues : " + Languages(found));
        }

        matching = Prefer(matching);
        return matching.Count == 1 ? matching[0]
            : matching.Select(i => i.Language).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1
                ? throw new CliException(ExitCodes.InvalidArguments, "Précisez la langue avec --language.", "Langues : " + Languages(matching))
                : throw Ambiguous(request.Name, matching);

        bool IsWanted(DownloadableImage image) => wanted is null || image.Language.Equals(wanted, StringComparison.OrdinalIgnoreCase);

        static string Languages(IEnumerable<DownloadableImage> images) =>
            string.Join(", ", images.Select(i => i.Language).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Page officielle d'une famille ou d'une image ; null si elle est inconnue.</summary>
    /// <exception cref="CliException">Aucune image, ou plusieurs qui n'ont pas la même page.</exception>
    public async Task<string?> PageAsync(string familyOrId, Action<string> warn, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(familyOrId);
        ArgumentNullException.ThrowIfNull(warn);
        if (ParseFamily(familyOrId) is { } family)
        {
            return Catalogs.PageOf(family);
        }

        if (FindLinux(familyOrId) is { } system)
        {
            return system.Page;
        }

        var request = new Request(familyOrId);
        var found = request.Complete(KnownImages());
        if (found.Count == 0)
        {
            found = await SearchAsync(request, warn, cancellationToken).ConfigureAwait(false);
            found = request.Complete(found) is { Count: > 0 } complete ? complete : Prefer(found);
        }

        var pages = found.DistinctBy(PageOf).ToList();
        return pages.Count switch
        {
            0 => throw Unknown(request.Name),
            1 => PageOf(pages[0]),
            _ => throw Ambiguous(request.Name, found.DistinctBy(GroupId)),
        };
    }

    /// <summary>Page officielle d'une image, ou celle de sa famille.</summary>
    public string? PageOf(DownloadableImage image) => image.PageAddress ?? Catalogs.PageOf(image.Family);

    /// <summary>Télécharge, vérifie et prépare une entrée de la bibliothèque.</summary>
    public Task<LibraryItem> RunAsync(ImageLibrary library, LibraryEntry entry, ImageDownloaderOptions options, IProgress<DownloadProgress> progress, CancellationToken cancellationToken) =>
        Downloader.RunAsync(
            library,
            entry,
            options with
            {
                PreparationBlocker = () => !host.IsWindows ? "La préparation demande Windows."
                    : !host.Elevation.IsElevated ? "La préparation demande les droits d'administrateur."
                    : null,
            },
            progress,
            cancellationToken);

    /// <summary>Reprend, avec un lien renouvelé, le téléchargement inachevé du même fichier.</summary>
    public Task RenewAsync(ImageLibrary library, string address, string? sha256, bool allowInsecure, CancellationToken cancellationToken) =>
        Downloader.RenewAsync(library, address, sha256, allowInsecure, cancellationToken: cancellationToken);

    private static CliException Unknown(string name) => new(ExitCodes.InvalidArguments, $"Image inconnue : {name}.", "Identifiants : ntlike download list");

    private static CliException Ambiguous(string name, IEnumerable<DownloadableImage> images) =>
        new(ExitCodes.InvalidArguments, $"Plusieurs images pour {name} : précisez l'identifiant.", string.Join("\n", images.Select(i => $"{i.Id} ({i.EditionText})")));

    /// <summary>Entre plusieurs images : x64, puis la version et le build les plus récents.</summary>
    private static List<DownloadableImage> Prefer(List<DownloadableImage> images)
    {
        var x64 = images.FindAll(i => i.Architecture == ImageArchitecture.Amd64);
        return DownloadCatalog.Newest(x64.Count > 0 ? x64 : images).ToList();
    }

    private IEnumerable<DownloadableImage> KnownImages() => Families.SelectMany((Sources ?? DownloadSources.Default).IsoImagesOf);

    /// <summary>Images dont l'identifiant contient toutes les parties demandées, dans toutes les langues ; lit les sources en ligne.</summary>
    private async Task<List<DownloadableImage>> SearchAsync(Request request, Action<string> warn, CancellationToken cancellationToken)
    {
        if (request.Family is not null && await Catalogs.FindAsync(request.Name, cancellationToken).ConfigureAwait(false) is { } exact)
        {
            return [exact];
        }

        var found = new List<DownloadableImage>();
        var problems = new List<string>();
        foreach (var family in request.Families)
        {
            // La lecture par version ou par édition trouve aussi les versions anciennes et les pages d'évaluation.
            var catalog = await Catalogs.LoadAsync(family, request.Query, refresh: false, cancellationToken).ConfigureAwait(false);
            found.AddRange(catalog.Images.Where(request.Matches));
            problems.AddRange(Problems(catalog, request.Query.Version));
        }

        if (found.Count == 0)
        {
            problems.ForEach(warn);
        }

        return found;
    }

    /// <summary>Identifiant demandé, complet ou non.</summary>
    private sealed class Request
    {
        private readonly List<string> _parts;

        public Request(string id)
        {
            Name = id.Trim();
            _parts = [.. Name.ToLowerInvariant().Split('-', StringSplitOptions.RemoveEmptyEntries)];
            Family = ParseFamily(_parts.FirstOrDefault());
            if (Family is not null)
            {
                _parts.RemoveAt(0);
            }

            var release = WindowsReleases.All.FirstOrDefault(r => (Family is null || r.Family == Family) && _parts.Contains(r.Label.Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant()));
            Families = Family is { } family ? [family] : release is null ? [] : FamiliesOf(release.Label).ToList();
            Query = new DownloadQuery
            {
                Version = release?.Label,
                EditionFamily = _parts.Contains("enterprise") ? DownloadEditionFamily.Enterprise : _parts.Contains("ltsc") ? DownloadEditionFamily.Ltsc : null,
            };
        }

        public string Name { get; }

        /// <summary>Famille nommée au début de l'identifiant.</summary>
        public WindowsFamily? Family { get; }

        /// <summary>Familles où chercher.</summary>
        public IReadOnlyList<WindowsFamily> Families { get; }

        /// <summary>Version et édition nommées : elles disent quelles sources lire.</summary>
        public DownloadQuery Query { get; }

        /// <summary>Images que l'identifiant désigne en entier, langue comprise ou non.</summary>
        public List<DownloadableImage> Complete(IEnumerable<DownloadableImage> images)
        {
            var all = images.ToList();
            var exact = all.FindAll(i => i.Id.Equals(Name, StringComparison.OrdinalIgnoreCase));
            return exact.Count > 0 ? exact : all.FindAll(i => GroupId(i).Equals(Name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Chaque partie de la demande est une partie de l'identifiant.</summary>
        public bool Matches(DownloadableImage image)
        {
            var parts = image.Id.ToLowerInvariant().Split('-');
            return (Family is null || image.Family == Family) && _parts.TrueForAll(p => parts.Contains(p));
        }
    }

    /// <summary>Familles à lire : une version d'une seule famille n'en demande qu'une.</summary>
    private static IEnumerable<WindowsFamily> FamiliesOf(string? version)
    {
        var named = WindowsReleases.All.Where(r => r.Label.Equals(version?.Trim(), StringComparison.OrdinalIgnoreCase)).Select(r => r.Family).ToHashSet();
        return named.Count == 0 ? Families : Families.Where(named.Contains);
    }

    private static List<string> Problems(DownloadCatalog catalog, string? version) => catalog.Catalogs.Concat(catalog.Evaluations)
        .Where(c => c.Error is not null && (string.IsNullOrWhiteSpace(version) || c.Version is null || c.Version.Equals(version.Trim(), StringComparison.OrdinalIgnoreCase)))
        .GroupBy(c => c.Error)
        .Select(g => $"{WindowsReleases.NameOf(catalog.Family)} {string.Join(", ", g.Select(c => c.Version).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))}".TrimEnd() + $" : {g.Key}")
        .ToList();

    /// <summary>Empreinte de six chiffres qui distingue deux fichiers d'un ancien catalogue.</summary>
    [GeneratedRegex("-[0-9a-f]{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex NameHash();
}
