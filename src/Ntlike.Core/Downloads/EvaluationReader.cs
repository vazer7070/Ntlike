using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Imaging;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Downloads;

/// <summary>Fichier proposé par une page du Centre d'évaluation.</summary>
internal sealed record EvaluationFile
{
    public string Language { get; init; } = string.Empty;

    /// <summary>Adresse de l'ISO, chez Microsoft.</summary>
    public string Address { get; init; } = string.Empty;

    /// <summary>Nom du fichier.</summary>
    public string FileName { get; init; } = string.Empty;
}

/// <summary>Fichiers d'une page.</summary>
/// <param name="Files">Images ISO.</param>
/// <param name="IsComplete">Faux si un lien n'a pas pu être suivi : la page sera relue.</param>
internal sealed record EvaluationFiles(IReadOnlyList<EvaluationFile> Files, bool IsComplete);

/// <summary>
/// Lecture d'une page du Centre d'évaluation : chaque lien <c>go.microsoft.com/fwlink</c> mène, en une ou plusieurs redirections, à une
/// ISO dont l'adresse donne la langue, l'édition et l'architecture. Démarche reprise de dockur/windows (<c>mido.sh</c>, MIT).
/// </summary>
/// <param name="http">Client qui suit les redirections.</param>
/// <param name="direct">Client qui ne les suit pas.</param>
/// <param name="isTrusted">Adresse acceptée.</param>
internal sealed partial class EvaluationReader(HttpClient http, HttpClient direct, Func<string, bool> isTrusted)
{
    private const long MaxPageSize = 8 * 1024 * 1024;
    private const int MaxLinks = 150;
    private const int MaxRedirections = 6;
    private const int ParallelRequests = 4;

    /// <summary>Écritures d'une langue dans une adresse : <c>fr-fr</c>, <c>fr_fr</c>, <c>frfr</c> ; le pays peut remplacer la langue.</summary>
    private static readonly Dictionary<string, string> Locales = LocaleTags();

    /// <summary>Lit une page.</summary>
    /// <exception cref="DownloadException">Page injoignable, ou sans image ISO.</exception>
    public async Task<EvaluationFiles> ReadAsync(EvaluationSource source, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, source.Address);
        var page = await DownloadHttp.GetBytesAsync(http, request, MaxPageSize, cancellationToken).ConfigureAwait(false);
        var links = DownloadLinks.FindRedirections(Encoding.UTF8.GetString(page)).Take(MaxLinks).ToList();
        var cultures = links.Select(CultureOf).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Count();
        DownloadException? failure = null;
        string? elsewhere = null;
        using var slots = new SemaphoreSlim(ParallelRequests);
        var files = await Task.WhenAll(links.Select(async link =>
        {
            await slots.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                // Un serveur en panne ne reçoit pas les demandes suivantes.
                if (Volatile.Read(ref failure) is not null)
                {
                    return null;
                }

                var (end, file) = await FollowAsync(link, cultures > 1 ? CultureOf(link) : null, cancellationToken).ConfigureAwait(false);
                if (file is null)
                {
                    Interlocked.CompareExchange(ref elsewhere, end.IdnHost, null);
                }

                return file;
            }
            catch (DownloadException ex)
            {
                Volatile.Write(ref failure, ex);
                return null;
            }
            finally
            {
                slots.Release();
            }
        })).ConfigureAwait(false);

        var found = files.OfType<EvaluationFile>().DistinctBy(f => f.Address, StringComparer.OrdinalIgnoreCase).ToList();
        return found.Count > 0
            ? new EvaluationFiles(found, failure is null)
            : throw failure ?? new DownloadException(
                DownloadErrorKind.InvalidCatalog,
                elsewhere is null ? "La page Microsoft ne propose plus d'image ISO." : $"Les liens de la page Microsoft ne mènent à aucune ISO ({elsewhere}).");
    }

    /// <summary>Suit un lien jusqu'à son ISO.</summary>
    /// <returns>Dernière adresse atteinte, et son fichier si c'est une ISO de Microsoft.</returns>
    private async Task<(Uri End, EvaluationFile? File)> FollowAsync(Uri link, string? culture, CancellationToken cancellationToken)
    {
        var address = link;
        for (var hop = 0; hop < MaxRedirections; hop++)
        {
            if (await DownloadHttp.GetRedirectAsync(direct, address, cancellationToken).ConfigureAwait(false) is not { } target)
            {
                break;
            }

            address = Secure(target);
            var isShortLink = address.IdnHost.Equals("aka.ms", StringComparison.OrdinalIgnoreCase);
            if (address.Scheme != Uri.UriSchemeHttps || !(isShortLink || isTrusted(address.AbsoluteUri)))
            {
                break;
            }

            if (isShortLink)
            {
                continue;
            }

            if (ToFile(address, culture) is { } file)
            {
                return (address, file);
            }

            if (address.AbsolutePath is var path && Path.HasExtension(path) && !path.EndsWith(".aspx", StringComparison.OrdinalIgnoreCase))
            {
                // Un autre fichier (VHD, PDF…) : rien à suivre.
                break;
            }
        }

        return (address, null);
    }

    /// <summary>Image décrite par un fichier.</summary>
    /// <param name="file">Fichier.</param>
    /// <param name="source">Page d'origine.</param>
    /// <param name="known">Images recensées : elles donnent la taille et l'empreinte du même fichier, et le nom de l'édition.</param>
    public static DownloadableImage ToImage(EvaluationFile file, EvaluationSource source, IReadOnlyList<DownloadableImage> known)
    {
        var name = file.FileName;
        var isServer = source.Family == WindowsFamily.Server;
        var kind = KindOf(name, isServer);
        var builds = BuildPattern().Matches(name).Select(m => m.Groups["build"].Value).ToList();
        var build = builds.Find(b => ReleaseOf(b) is not null) ?? (isServer ? null : builds.Find(b => MediaCatalogParser.BuildKey(b).Build > 20000));
        var release = ReleaseOf(build);
        var version = release?.Label ?? build?.Split('.')[0] ?? source.Versions[0];
        var same = known.FirstOrDefault(k => k.Address is not null && Path.GetFileName(new Uri(k.Address).LocalPath).Equals(name, StringComparison.OrdinalIgnoreCase));
        var architecture = MediaCatalogParser.ArchitectureIn(name) ?? ImageArchitecture.Amd64;
        return new DownloadableImage
        {
            Id = IdOf(source.Family, version, kind, architecture, file.Language),
            Family = source.Family,
            Version = version,
            Build = build ?? same?.Build,
            Language = file.Language,
            Architecture = architecture,
            EditionFamily = kind,
            EditionLabel = known.FirstOrDefault(k => k.EditionFamily == kind && k.Version == version)?.EditionLabel ?? LabelOf(kind, version),
            EvaluationDays = kind == DownloadEditionFamily.HyperV ? null : source.Days,
            Format = DownloadFormat.Iso,
            FileName = name,
            Address = file.Address,
            PageAddress = source.Page,
            Size = same?.Size,
            Sha256 = same?.Sha256,
        };

        WindowsRelease? ReleaseOf(string? text) => WindowsReleases.Find(MediaCatalogParser.BuildKey(text).Build, isServer);
    }

    /// <summary>Langue contenue dans une adresse, d'abord dans le nom du fichier ; null si aucune n'est reconnue.</summary>
    internal static string? LanguageIn(Uri address)
    {
        foreach (var segment in address.Segments.Reverse())
        {
            // La dernière mention l'emporte : elle est au plus près de l'extension.
            var match = LocalePattern().Matches(Uri.UnescapeDataString(segment)).LastOrDefault(m => Locales.ContainsKey(Key(m)));
            if (match is not null)
            {
                return Locales[Key(match)];
            }
        }

        return null;

        static string Key(Match match) => (match.Groups["language"].Value + match.Groups["country"].Value).ToLowerInvariant();
    }

    /// <summary>Même adresse en https : les serveurs de Microsoft y servent les mêmes fichiers.</summary>
    private static Uri Secure(Uri target) =>
        target.Scheme == Uri.UriSchemeHttp && target.IsDefaultPort ? new UriBuilder(target) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri : target;

    private static EvaluationFile? ToFile(Uri target, string? culture)
    {
        var name = Uri.UnescapeDataString(target.Segments[^1]);
        return name.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) && (LanguageIn(target) ?? culture) is { } language
            ? new EvaluationFile { Language = language, Address = target.AbsoluteUri, FileName = name }
            : null;
    }

    private static string? CultureOf(Uri link) =>
        DownloadLinks.Parameter(link, "culture") is { } culture && LocaleCatalog.Find(culture) is { } locale ? locale.Tag : null;

    private static DownloadEditionFamily KindOf(string name, bool isServer) =>
        name.Contains("HYPER", StringComparison.OrdinalIgnoreCase) ? DownloadEditionFamily.HyperV
        : isServer ? DownloadEditionFamily.Server
        : !name.Contains("LTSC", StringComparison.OrdinalIgnoreCase) ? DownloadEditionFamily.Enterprise
        : name.Contains("IOT", StringComparison.OrdinalIgnoreCase) ? DownloadEditionFamily.IotLtsc
        : DownloadEditionFamily.Ltsc;

    private static string LabelOf(DownloadEditionFamily kind, string version) => kind switch
    {
        DownloadEditionFamily.HyperV => "Hyper-V Server " + version,
        DownloadEditionFamily.Server => "Standard, Datacenter",
        DownloadEditionFamily.Ltsc => "Entreprise LTSC",
        DownloadEditionFamily.IotLtsc => "IoT Entreprise LTSC",
        _ => "Entreprise",
    };

    /// <summary>Même forme que les identifiants de <c>downloads.json</c> (ex. <c>windows11-24h2-ltsc-fr-fr</c>).</summary>
    private static string IdOf(WindowsFamily family, string version, DownloadEditionFamily kind, ImageArchitecture architecture, string language) =>
        string.Join(
            '-',
            new[]
            {
                family switch { WindowsFamily.Windows10 => "windows10", WindowsFamily.Windows11 => "windows11", _ => "server" },
                version.Replace(" ", string.Empty, StringComparison.Ordinal),
                kind switch
                {
                    DownloadEditionFamily.Server => null,
                    DownloadEditionFamily.HyperV => "hyperv",
                    DownloadEditionFamily.IotLtsc => "iot-ltsc",
                    DownloadEditionFamily.Ltsc => "ltsc",
                    _ => "enterprise",
                },
                architecture == ImageArchitecture.Amd64 ? null : ImageArchitectures.Tag(architecture),
                language,
            }.Where(p => p is not null)).ToLower(CultureInfo.InvariantCulture);

    private static Dictionary<string, string> LocaleTags()
    {
        var tags = LocaleCatalog.All
            .Select(l => l.Tag)
            .Where(t => t.Split('-') is [{ Length: 2 }, { Length: 2 }])
            .ToDictionary(t => t.Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant(), t => t);
        tags["jpjp"] = "ja-JP";
        tags["cntw"] = "zh-TW";
        return tags;
    }

    [GeneratedRegex("(?<![a-z0-9])(?=(?<language>[a-z]{2})[-_]?(?<country>[a-z]{2})(?![a-z0-9]))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LocalePattern();

    /// <summary><c>26100.1742.</c> au début du nom, ou <c>_14393_</c> au milieu.</summary>
    [GeneratedRegex(@"(?:^|(?<=[_-]))(?<build>\d{4,5}(?:\.\d{1,6}(?=[._]))?)(?=[._])", RegexOptions.CultureInvariant)]
    private static partial Regex BuildPattern();
}
