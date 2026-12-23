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

    /// <summary>Image désignée par un identifiant complet, ou par un identifiant sans langue et <paramref name="language"/>.</summary>
    /// <exception cref="CliException">Aucune image, ou plusieurs.</exception>
    public async Task<DownloadableImage> FindAsync(string id, string? language, Action<string> warn, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(warn);
        var name = id.Trim();
        var wanted = string.IsNullOrWhiteSpace(language) ? null : language.Trim();
        var found = await SearchAsync(name, known => wanted is null ? known.Count == 1 : known.Any(i => i.Language.Equals(wanted, StringComparison.OrdinalIgnoreCase)), warn, cancellationToken).ConfigureAwait(false);
        if (found.Count == 0)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Image inconnue : {name}.", "Identifiants : ntlike download list");
        }

        var matching = wanted is null ? found : found.Where(i => i.Language.Equals(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        return matching.Count switch
        {
            1 => matching[0],
            0 => throw new CliException(ExitCodes.InvalidArguments, $"Langue absente pour {name} : {language}.", "Langues : " + Languages(found)),
            _ when matching.Select(i => i.Language).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1 =>
                throw new CliException(ExitCodes.InvalidArguments, "Précisez la langue avec --language.", "Langues : " + Languages(found)),
            _ => throw new CliException(ExitCodes.InvalidArguments, "Plusieurs images portent cet identifiant.", string.Join(" ; ", matching.Select(i => $"{i.Id} ({i.EditionText})"))),
        };

        static string Languages(IEnumerable<DownloadableImage> images) =>
            string.Join(", ", images.Select(i => i.Language).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Page officielle d'une famille ou d'une image ; null si elle est inconnue.</summary>
    /// <exception cref="CliException">Aucune image.</exception>
    public async Task<string?> PageAsync(string familyOrId, Action<string> warn, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(familyOrId);
        ArgumentNullException.ThrowIfNull(warn);
        if (ParseFamily(familyOrId) is { } family)
        {
            return Catalogs.PageOf(family);
        }

        var image = (await SearchAsync(familyOrId.Trim(), known => known.Count > 0, warn, cancellationToken).ConfigureAwait(false)).FirstOrDefault()
            ?? throw new CliException(ExitCodes.InvalidArguments, $"Image inconnue : {familyOrId}.", "Identifiants : ntlike download list");
        return PageOf(image);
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

    /// <summary>Images d'un identifiant, dans toutes les langues s'il n'en porte pas.</summary>
    /// <param name="name">Identifiant, avec ou sans langue.</param>
    /// <param name="isEnough">Vrai si les images à adresse connue répondent à la demande : aucune source en ligne n'est alors lue.</param>
    /// <param name="warn">Reçoit les sources illisibles.</param>
    /// <param name="cancellationToken">Annulation.</param>
    private async Task<IReadOnlyList<DownloadableImage>> SearchAsync(string name, Func<IReadOnlyList<DownloadableImage>, bool> isEnough, Action<string> warn, CancellationToken cancellationToken)
    {
        var known = Matching(Families.SelectMany((Sources ?? DownloadSources.Default).IsoImagesOf));
        if (isEnough(known) || ParseFamily(name.Split('-')[0]) is not { } family)
        {
            return known;
        }

        // La recherche par identifiant lit aussi le catalogue de la version ancienne ou la page d'évaluation.
        if (await Catalogs.FindAsync(name, cancellationToken).ConfigureAwait(false) is { } exact)
        {
            return [exact];
        }

        var catalog = await Catalogs.LoadAsync(family, refresh: false, cancellationToken).ConfigureAwait(false);
        var found = Matching(catalog.Images);
        if (found.Count == 0)
        {
            Problems(catalog, null).ForEach(warn);
        }

        return found;

        List<DownloadableImage> Matching(IEnumerable<DownloadableImage> images)
        {
            var all = images.ToList();
            var exact = all.Where(i => i.Id.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            return exact.Count > 0 ? exact : all.Where(i => GroupId(i).Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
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
