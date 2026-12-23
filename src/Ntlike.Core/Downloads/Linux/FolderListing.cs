using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Downloads.Linux;

/// <summary>Ligne d'une page de dossier.</summary>
/// <param name="Name">Nom, sans barre finale.</param>
/// <param name="Address">Adresse complète.</param>
/// <param name="IsFolder">Sous-dossier.</param>
/// <param name="Date">Date affichée.</param>
/// <param name="Size">Taille exacte, si la page la donne en octets.</param>
/// <param name="ApproximateSize">Taille arrondie.</param>
internal sealed record FolderEntry(string Name, Uri Address, bool IsFolder, DateOnly? Date = null, long? Size = null, long? ApproximateSize = null);

/// <summary>
/// Lit la page d'un dossier d'un serveur de fichiers (Apache, nginx, lighttpd, MirrorCache…) : tout lien vers un enfant direct est une ligne ;
/// la date et la taille se lisent entre ce lien et le suivant.
/// </summary>
internal static partial class FolderListing
{
    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    /// <summary>Enfants directs du dossier, dans l'ordre de la page.</summary>
    /// <param name="html">Page.</param>
    /// <param name="folder">Adresse de la page, après redirection.</param>
    public static IReadOnlyList<FolderEntry> Read(string html, Uri folder)
    {
        ArgumentNullException.ThrowIfNull(html);
        var parent = folder.AbsolutePath.EndsWith('/') ? folder : new Uri(folder.GetLeftPart(UriPartial.Path) + "/");
        var entries = new Dictionary<string, FolderEntry>(StringComparer.Ordinal);
        foreach (var (address, text) in Links(html, parent))
        {
            if (address.Host != parent.Host || address.Scheme != parent.Scheme || address.Query.Length > 0
                || !address.AbsolutePath.StartsWith(parent.AbsolutePath, StringComparison.Ordinal))
            {
                continue;
            }

            var rest = address.AbsolutePath[parent.AbsolutePath.Length..];
            var name = Uri.UnescapeDataString(rest.TrimEnd('/'));
            if (name.Length == 0 || name.AsSpan().IndexOfAny('/', '\\') >= 0 || name is "." or "..")
            {
                continue;
            }

            var (date, size, approximate) = Describe(text);
            if (!entries.TryGetValue(name, out var known))
            {
                entries[name] = new FolderEntry(name, new Uri(address.GetLeftPart(UriPartial.Path)), rest.EndsWith('/'), date, size, approximate);
            }
            else if (known.Date is null && (date is not null || (known.Size ?? known.ApproximateSize) is null))
            {
                // Seule une ligne datée décrit le fichier : la présentation du dossier peut citer « 256M » de mémoire.
                entries[name] = known with { Date = date, Size = size, ApproximateSize = approximate };
            }
        }

        return [.. entries.Values];
    }

    /// <summary>Tous les liens de la page, avec le texte qui les suit jusqu'au lien suivant.</summary>
    public static IEnumerable<(Uri Address, string Text)> Links(string html, Uri page)
    {
        var anchors = Anchor().Matches(html);
        for (var i = 0; i < anchors.Count; i++)
        {
            var end = i + 1 < anchors.Count ? anchors[i + 1].Index : html.Length;
            var target = WebUtility.HtmlDecode(anchors[i].Groups["address"].Value.Trim());
            if (target.Length > 0 && !target.StartsWith('#') && Uri.TryCreate(page, target, out var address) && address.Scheme is "https" or "http")
            {
                yield return (address, html[(anchors[i].Index + anchors[i].Length)..end]);
            }
        }
    }

    /// <summary>Date et taille d'une ligne : ce qui suit le nom du lien.</summary>
    private static (DateOnly? Date, long? Size, long? Approximate) Describe(string html)
    {
        var close = html.IndexOf("</a>", StringComparison.OrdinalIgnoreCase);
        var text = WebUtility.HtmlDecode(Tag().Replace(close < 0 ? html : html[(close + 4)..], " "));
        DateOnly? date = null;
        var found = DatePattern().Match(text);
        if (found.Success)
        {
            var day = int.Parse(found.Groups["day"].Value, CultureInfo.InvariantCulture);
            var year = int.Parse(found.Groups["year"].Value, CultureInfo.InvariantCulture);
            var month = found.Groups["month"].Value is var m && char.IsAsciiDigit(m[0])
                ? int.Parse(m, CultureInfo.InvariantCulture)
                : Array.IndexOf(Months, m.ToLowerInvariant()) + 1;
            if (month is >= 1 and <= 12 && year is >= 1990 and < 2200 && day >= 1 && day <= DateTime.DaysInMonth(year, month))
            {
                date = new DateOnly(year, month, day);
            }

            text = text.Remove(found.Index, found.Length);
        }

        var size = SizePattern().Match(text);
        if (size.Success && double.TryParse(size.Groups["value"].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
        {
            var factor = 1L << (10 * ("KMGT".IndexOf(char.ToUpperInvariant(size.Groups["unit"].Value[0]), StringComparison.Ordinal) + 1));
            return (date, null, (long)(value * factor));
        }

        return BytesPattern().Match(text) is { Success: true } bytes && long.TryParse(bytes.Groups["value"].Value, CultureInfo.InvariantCulture, out var exact)
            ? (date, exact, null)
            : (date, null, null);
    }

    [GeneratedRegex("""<a\b[^>]*?\bhref\s*=\s*(?:"(?<address>[^"]*)"|'(?<address>[^']*)')[^>]*>""", RegexOptions.IgnoreCase)]
    private static partial Regex Anchor();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tag();

    [GeneratedRegex(
        @"(?:(?<year>\d{4})-(?<month>\d{2}|[A-Za-z]{3})-(?<day>\d{1,2})|(?<day>\d{1,2})[- ](?<month>[A-Za-z]{3})[- ](?<year>\d{4}))(?:[T ]+\d{1,2}:\d{2}(?::\d{2})?)?")]
    private static partial Regex DatePattern();

    [GeneratedRegex(@"(?<![\w.])(?<value>\d+(?:\.\d+)?)\s*(?<unit>[KMGT])(?:i?B)?(?![\w])", RegexOptions.IgnoreCase)]
    private static partial Regex SizePattern();

    [GeneratedRegex(@"^\s*(?<value>\d{1,15})\s*(?:$|[\r\n])")]
    private static partial Regex BytesPattern();
}
