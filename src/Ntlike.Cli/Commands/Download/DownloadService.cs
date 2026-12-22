using System.Text.RegularExpressions;
using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;

namespace Ntlike.Cli.Commands.Download;

/// <summary>Client HTTP des téléchargements (remplaçable dans les tests).</summary>
internal sealed class DownloadConnection(HttpClient? client = null) : IDisposable
{
    private readonly Lazy<HttpClient> _client = new(() => client ?? DownloadHttp.CreateClient());

    public HttpClient Client => _client.Value;

    public void Dispose()
    {
        if (_client.IsValueCreated)
        {
            _client.Value.Dispose();
        }
    }
}

/// <summary>Catalogues d'images et téléchargements des commandes <c>ntlike download</c>.</summary>
internal sealed partial class DownloadService(DownloadConnection connection, IProcessRunner runner, IToolLocator tools, IDismService dism, IHostEnvironment host)
{
    private static readonly WindowsFamily[] Families = [WindowsFamily.Windows11, WindowsFamily.Windows10, WindowsFamily.Server];

    private DownloadCatalogService? _catalogs;

    /// <summary>Sources ; celles de NTLike par défaut.</summary>
    public DownloadSources? Sources { get; init; }

    /// <summary>Dossier des catalogues lus.</summary>
    public string CacheFolder { get; init; } = DownloadCatalogService.DefaultCacheFolder;

    private DownloadCatalogService Catalogs => _catalogs ??= new DownloadCatalogService(connection.Client, runner, CacheFolder, Sources, tools);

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

    public string? PageOf(WindowsFamily family) => Catalogs.PageOf(family);

    /// <summary>Images d'une famille, ou de toutes, et raisons des catalogues illisibles.</summary>
    public async Task<(IReadOnlyList<DownloadableImage> Images, IReadOnlyList<string> Problems)> ListAsync(WindowsFamily? family, bool refresh, CancellationToken cancellationToken)
    {
        var images = new List<DownloadableImage>();
        var problems = new List<string>();
        foreach (var one in family is { } wanted ? [wanted] : Families)
        {
            var catalog = await Catalogs.LoadAsync(one, refresh, cancellationToken).ConfigureAwait(false);
            images.AddRange(catalog.Images);
            problems.AddRange(catalog.Catalogs.Where(c => c.Error is not null).Select(c => $"{c.Id} : {c.Error}"));
        }

        return (images, problems);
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

        // Une image à adresse connue ne dépend d'aucun catalogue en ligne.
        var found = Matching(Families.SelectMany((Sources ?? DownloadSources.Default).IsoImagesOf), name);
        if (found.Count == 0)
        {
            var (images, problems) = await ListAsync(ParseFamily(name.Split('-')[0]), refresh: false, cancellationToken).ConfigureAwait(false);
            found = Matching(images, name);
            if (found.Count > 0)
            {
                problems = [];
            }

            foreach (var problem in problems)
            {
                warn(problem);
            }
        }

        if (found.Count == 0)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Image inconnue : {name}.", "Identifiants : ntlike download list");
        }

        var matching = string.IsNullOrWhiteSpace(language)
            ? found
            : found.Where(i => i.Language.Equals(language.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        return matching.Count switch
        {
            1 => matching[0],
            0 => throw new CliException(ExitCodes.InvalidArguments, $"Langue absente pour {name} : {language}.", "Langues : " + Languages(found)),
            _ when matching.Select(i => i.Language).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1 =>
                throw new CliException(ExitCodes.InvalidArguments, "Précisez la langue avec --language.", "Langues : " + Languages(found)),
            _ => throw new CliException(ExitCodes.InvalidArguments, "Plusieurs images portent cet identifiant.", string.Join(" ; ", matching.Select(i => $"{i.Id} ({i.EditionText})"))),
        };

        static List<DownloadableImage> Matching(IEnumerable<DownloadableImage> images, string name)
        {
            var all = images.ToList();
            var exact = all.Where(i => i.Id.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            return exact.Count > 0 ? exact : all.Where(i => GroupId(i).Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        static string Languages(IEnumerable<DownloadableImage> images) =>
            string.Join(", ", images.Select(i => i.Language).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Télécharge, vérifie et prépare une entrée de la bibliothèque.</summary>
    public Task<LibraryItem> RunAsync(ImageLibrary library, LibraryEntry entry, bool prepare, IProgress<DownloadProgress> progress, CancellationToken cancellationToken) =>
        new ImageDownloader(new FileDownloader(connection.Client), new MediaPreparer(dism)).RunAsync(
            library,
            entry,
            new ImageDownloaderOptions
            {
                Prepare = prepare,
                PreparationBlocker = () => !host.IsWindows ? "La préparation demande Windows."
                    : !host.Elevation.IsElevated ? "La préparation demande les droits d'administrateur."
                    : null,
            },
            progress,
            cancellationToken);

    /// <summary>Empreinte de six chiffres qui distingue deux fichiers d'un ancien catalogue.</summary>
    [GeneratedRegex("-[0-9a-f]{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex NameHash();
}
