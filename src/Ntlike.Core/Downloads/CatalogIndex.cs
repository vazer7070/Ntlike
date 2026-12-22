using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Downloads;

/// <summary>Catalogue cité par l'index des versions anciennes ; ce que l'index ne dit pas est null.</summary>
/// <param name="Address">Adresse du catalogue, chez Microsoft.</param>
/// <param name="Date">Date de publication.</param>
/// <param name="Family">Système.</param>
/// <param name="Version">Version (ex. <c>21H2</c>).</param>
internal sealed record CatalogIndexEntry(Uri Address, DateOnly? Date, WindowsFamily? Family, string? Version)
{
    /// <summary>L'entrée peut décrire cette famille.</summary>
    public bool Covers(WindowsFamily family) => Family is null || Family == family;
}

/// <summary>
/// Lecture tolérante de l'index : sa forme exacte n'est pas documentée. Tout lien vers un <c>.cab</c> ou un <c>.xml</c> compte, avec la date,
/// le build et « 10 » ou « 11 » trouvés sur l'élément, ses voisins, ses parents ou dans le nom du fichier.
/// </summary>
internal static partial class CatalogIndex
{
    private const int MaxCharacters = 16 * 1024 * 1024;
    private const int MaxDepth = 64;

    private static readonly HashSet<string> Labels = WindowsReleases.All.Where(r => r.Family != WindowsFamily.Server).Select(r => r.Label).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Lit l'index, du catalogue le plus récent au plus ancien.</summary>
    /// <param name="content">Contenu XML.</param>
    /// <param name="isTrusted">Adresse acceptée ; les autres entrées sont ignorées.</param>
    /// <exception cref="DownloadException">Contenu illisible ou sans catalogue utilisable.</exception>
    public static IReadOnlyList<CatalogIndexEntry> Parse(byte[] content, Func<string, bool> isTrusted)
    {
        XDocument document;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxCharacters };
            using (var depth = XmlReader.Create(new MemoryStream(content, writable: false), settings))
            {
                while (depth.Read())
                {
                    if (depth.Depth > MaxDepth)
                    {
                        throw Unreadable(null);
                    }
                }
            }

            using var reader = XmlReader.Create(new MemoryStream(content, writable: false), settings);
            document = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw Unreadable(ex);
        }

        var found = new List<(Uri Link, Hints Hints)>();
        var linkCounts = new Dictionary<XElement, int>();
        CountLinks(document.Root!, linkCounts);
        Walk(document.Root!, default, linkCounts, found);
        var entries = found
            .Where(f => isTrusted(f.Link.AbsoluteUri))
            .Select(f => ToEntry(f.Link, f.Hints))
            .GroupBy(e => e.Address.AbsoluteUri, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(e => (e.Date is null ? 0 : 1) + (e.Family is null ? 0 : 1) + (e.Version is null ? 0 : 1)).First())
            .OrderByDescending(e => e.Date ?? DateOnly.MinValue)
            .ToList();
        return entries.Count > 0 ? entries : throw Unreadable(null);
    }

    private static DownloadException Unreadable(Exception? inner) =>
        new(DownloadErrorKind.InvalidCatalog, "La liste des versions anciennes n'est pas lisible.", inner);

    private static CatalogIndexEntry ToEntry(Uri link, Hints hints)
    {
        // Le nom du fichier ne complète que ce que l'index n'a pas dit.
        hints = hints.Or(Read(string.Empty, Uri.UnescapeDataString(link.Segments[^1])));
        var release = hints.Build is { } build ? WindowsReleases.Find(build, isServer: false) : null;
        var family = release?.Family ?? hints.Family;
        var version = release?.Label ?? hints.Version;
        if (version is not null && family is null)
        {
            var families = WindowsReleases.All.Where(r => r.Family != WindowsFamily.Server && r.Label == version).Select(r => r.Family).ToList();
            family = families.Count == 1 ? families[0] : null;
        }

        return new CatalogIndexEntry(link, hints.Date, family, version);
    }

    private static int CountLinks(XElement element, Dictionary<XElement, int> counts)
    {
        var count = element.Attributes().Count(a => ToLink(a.Value) is not null) + element.Nodes().OfType<XText>().Count(t => ToLink(t.Value) is not null)
            + element.Elements().Sum(e => CountLinks(e, counts));
        counts[element] = count;
        return count;
    }

    private static void Walk(XElement element, Hints inherited, Dictionary<XElement, int> counts, List<(Uri Link, Hints Hints)> found)
    {
        if (counts[element] == 0)
        {
            return;
        }

        var own = ReadOwn(element).Or(inherited);
        if (counts[element] == 1)
        {
            // Un seul catalogue : tout ce que contient l'élément le décrit.
            var hints = element.Elements().Aggregate(default(Hints), (h, e) => h.Or(ReadAll(e)));
            found.Add((element.DescendantsAndSelf().SelectMany(LinksOf).First(), ReadOwn(element).Or(hints).Or(inherited)));
            return;
        }

        found.AddRange(LinksOf(element).Select(l => (l, own)));
        var children = element.Elements().ToList();
        var details = children.Select(c => counts[c] == 0 ? ReadAll(c) : default).ToList();

        // La date ou le build d'un lien le précède ou le suit ; le premier rencontré donne le sens.
        var firstLink = children.FindIndex(c => counts[c] > 0);
        var firstDetail = details.FindIndex(d => d.Date is not null || d.Build is not null || d.Version is not null);
        var step = firstDetail >= 0 && firstDetail < firstLink ? -1 : 1;
        for (var i = 0; i < children.Count; i++)
        {
            if (counts[children[i]] == 0)
            {
                // Le système, donné une fois, vaut pour tous les liens qui suivent.
                own = own with { Family = details[i].Family ?? own.Family };
                continue;
            }

            var near = default(Hints);
            for (var j = i + step; j >= 0 && j < children.Count && counts[children[j]] == 0; j += step)
            {
                near = near.Or(details[j]);
            }

            Walk(children[i], near.Or(own), counts, found);
        }
    }

    private static IEnumerable<Uri> LinksOf(XElement element) =>
        element.Attributes().Select(a => a.Value).Concat(element.Nodes().OfType<XText>().Select(t => t.Value)).Select(ToLink).OfType<Uri>();

    private static Uri? ToLink(string value) =>
        value.Length is > 12 and < 2000 && Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && DownloadLinks.IsCatalog(uri)
            ? uri
            : null;

    private static Hints ReadOwn(XElement element)
    {
        var hints = Read(string.Empty, element.Name.LocalName);
        foreach (var attribute in element.Attributes().Where(a => ToLink(a.Value) is null))
        {
            hints = Read(element.Name.LocalName + " " + attribute.Name.LocalName, attribute.Value).Or(hints);
        }

        foreach (var text in element.Nodes().OfType<XText>().Where(t => ToLink(t.Value) is null))
        {
            hints = Read(element.Name.LocalName, text.Value).Or(hints);
        }

        return hints;
    }

    private static Hints ReadAll(XElement element) => element.Elements().Aggregate(ReadOwn(element), (h, e) => h.Or(ReadAll(e)));

    private static Hints Read(string name, string value)
    {
        value = value.Trim();
        if (value.Length is 0 or > 400)
        {
            return default;
        }

        DateOnly? date = null;
        if (DatePattern().Match(value) is { Success: true } d
            && DateOnly.TryParseExact(d.Groups["y"].Value + d.Groups["m"].Value + d.Groups["d"].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            date = parsed;
        }

        int? build = BuildPattern().Matches(value)
            .Select(m => int.Parse(m.Groups["build"].Value, CultureInfo.InvariantCulture))
            .Cast<int?>()
            .FirstOrDefault(b => WindowsReleases.Find(b, isServer: false) is not null);
        WindowsFamily? family = SystemPattern().Match(value) is { Success: true } s ? ToFamily(s.Groups["n"].Value)
            : SystemNamePattern().IsMatch(name) && SystemValuePattern().Match(value) is { Success: true } v ? ToFamily(v.Groups["n"].Value)
            : null;
        var version = Labels.Contains(value) ? value
            : VersionPattern().Match(value) is { Success: true } l && Labels.Contains(l.Value) ? l.Value
            : null;
        return new Hints(date, family, build, version?.ToUpperInvariant());

        static WindowsFamily ToFamily(string number) => number == "11" ? WindowsFamily.Windows11 : WindowsFamily.Windows10;
    }

    /// <summary>Indices réunis autour d'un lien.</summary>
    private readonly record struct Hints(DateOnly? Date, WindowsFamily? Family, int? Build, string? Version)
    {
        /// <summary>Complète ce qui manque.</summary>
        public Hints Or(Hints other) => new(Date ?? other.Date, Family ?? other.Family, Build ?? other.Build, Version ?? other.Version);
    }

    /// <summary>Année, mois, jour ; un chiffre de trop à la fin est toléré.</summary>
    [GeneratedRegex(@"(?<!\d)(?<y>20[12]\d)[-./_]?(?<m>0[1-9]|1[0-2])[-./_]?(?<d>0[1-9]|[12]\d|3[01])\d?(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex DatePattern();

    [GeneratedRegex(@"(?<!\d|\d\.)(?:10\.0\.)?(?<build>[12]\d{4})(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex BuildPattern();

    [GeneratedRegex("(?<![0-9a-z])2[0-9]H[12](?![0-9a-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();

    [GeneratedRegex(@"win(?:dows)?[\s_.-]*(?<n>10|11)(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SystemPattern();

    [GeneratedRegex("ver|os|win|num|product|name|major|system", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SystemNamePattern();

    [GeneratedRegex(@"^(?<n>10|11)(?:\.0)?$", RegexOptions.CultureInvariant)]
    private static partial Regex SystemValuePattern();
}

/// <summary>
/// Recherche du catalogue d'une version parmi ceux de l'index, en lisant le moins de catalogues possible : le plus récent publié avant la
/// version suivante d'abord, puis plus tôt ou plus tard selon la version trouvée.
/// </summary>
internal sealed class CatalogSearch
{
    /// <summary>Un catalogue paraît parfois avant la date officielle.</summary>
    private const int EarlyDays = 45;

    private readonly IReadOnlyList<WindowsReleaseDate> _releases;
    private readonly List<CatalogIndexEntry> _entries;
    private readonly string _version;
    private readonly int _rank;
    private bool _isEarlier;
    private bool _isLater;

    public CatalogSearch(IReadOnlyList<CatalogIndexEntry> index, WindowsFamily family, string version, IReadOnlyList<WindowsReleaseDate> releases)
    {
        _releases = Order(releases, family);
        _version = version;
        _rank = Rank(version);
        var entries = index.Where(e => e.Covers(family)).ToList();
        _entries = entries.Exists(e => IsVersion(e.Version))
            ? entries.Where(e => IsVersion(e.Version)).ToList()
            : entries.Where(e => e.Version is null).ToList();
    }

    /// <summary>Versions d'une famille annoncées par l'index.</summary>
    public static IReadOnlyList<string> Announce(IReadOnlyList<CatalogIndexEntry> index, WindowsFamily family, IReadOnlyList<WindowsReleaseDate> releases)
    {
        var ordered = Order(releases, family);
        var entries = index.Where(e => e.Covers(family)).ToList();
        if (entries.Count > 0 && entries.TrueForAll(e => e.Date is null && e.Version is null))
        {
            return ordered.Select(r => r.Version).ToList();
        }

        return ordered
            .Where((release, i) => entries.Exists(e => e.Version is not null
                ? e.Version.Equals(release.Version, StringComparison.OrdinalIgnoreCase)
                : e.Date is { } date && date >= release.Date.AddDays(-EarlyDays) && (i + 1 == ordered.Count || date < ordered[i + 1].Date)))
            .Select(r => r.Version)
            .ToList();
    }

    /// <summary>Prochain catalogue à lire ; null s'il n'en reste aucun.</summary>
    public CatalogIndexEntry? Next()
    {
        var dated = _entries.Where(e => e.Date is not null).ToList();
        if (dated.Count == 0)
        {
            return _entries.FirstOrDefault();
        }

        if (_isEarlier)
        {
            return dated[0];
        }

        if (_isLater)
        {
            return dated[^1];
        }

        DateOnly? end = _rank + 1 < _releases.Count && _rank >= 0 ? _releases[_rank + 1].Date : null;
        return dated.Find(e => end is null || e.Date < end) ?? dated[^1];
    }

    /// <summary>Écarte un catalogue lu.</summary>
    /// <param name="entry">Catalogue rendu par <see cref="Next"/>.</param>
    /// <param name="versions">Versions de la famille qu'il contient ; vide s'il est illisible.</param>
    public void Exclude(CatalogIndexEntry entry, IReadOnlyList<string> versions)
    {
        _entries.Remove(entry);
        if (entry.Date is null || versions.Count == 0 || _rank < 0)
        {
            return;
        }

        _isEarlier = versions.Max(v => Rank(v) is >= 0 and var rank ? rank : int.MaxValue) > _rank;
        _isLater = !_isEarlier;
        _entries.RemoveAll(e => e.Date is { } date && (_isEarlier ? date >= entry.Date : date <= entry.Date));
    }

    private static List<WindowsReleaseDate> Order(IReadOnlyList<WindowsReleaseDate> releases, WindowsFamily family) =>
        releases.Where(r => r.Family == family).OrderBy(r => r.Date).ToList();

    private bool IsVersion(string? version) => _version.Equals(version, StringComparison.OrdinalIgnoreCase);

    private int Rank(string version)
    {
        for (var i = 0; i < _releases.Count; i++)
        {
            if (_releases[i].Version.Equals(version, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }
}
