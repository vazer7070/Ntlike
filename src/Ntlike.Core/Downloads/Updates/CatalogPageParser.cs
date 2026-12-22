using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Downloads.Updates;

/// <summary>Contenu d'une page de recherche du catalogue.</summary>
internal sealed record ParsedSearch
{
    public IReadOnlyList<CatalogUpdate> Updates { get; init; } = [];

    /// <summary>Numéro de page annoncé (à partir de 1), si la page le dit.</summary>
    public int? Page { get; init; }

    public bool HasMore { get; init; }

    /// <summary>Numéro d'erreur annoncé par le catalogue ; vide s'il ne le donne pas, null sans erreur.</summary>
    public string? Error { get; init; }

    /// <summary>La page a la forme attendue.</summary>
    public bool IsUnderstood { get; init; }
}

/// <summary>
/// Lecture tolérante des pages du catalogue Microsoft Update : seuls les identifiants des lignes et des titres sont exigés, le
/// reste manque sans gêner.
/// </summary>
internal static partial class CatalogPageParser
{
    /// <summary>Résultats par page du catalogue.</summary>
    public const int PageSize = 25;

    public static ParsedSearch ParseSearch(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        try
        {
            return Search(html);
        }
        catch (RegexMatchTimeoutException)
        {
            return new ParsedSearch();
        }
    }

    /// <summary>Fichiers de la fenêtre de téléchargement ; vide si la page n'est pas comprise ou ne contient rien.</summary>
    public static IReadOnlyList<CatalogFile> ParseFiles(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var files = new SortedDictionary<(int, int), Dictionary<string, string>>();
        try
        {
            foreach (Match match in FileProperty().Matches(html))
            {
                var key = (Number(match.Groups["update"].Value), Number(match.Groups["file"].Value));
                if (!files.TryGetValue(key, out var file))
                {
                    files[key] = file = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }

                file[match.Groups["name"].Value] = Unescape(match.Groups["value"].Value);
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return [];
        }

        return files.Values.Select(ToFile).OfType<CatalogFile>().DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Le site a répondu par sa page d'erreur.</summary>
    public static string? ErrorNumber(string html)
    {
        if (!ErrorPage().IsMatch(html))
        {
            return null;
        }

        return ErrorCode().Match(html) is { Success: true } code ? code.Groups[1].Value : string.Empty;
    }

    private static ParsedSearch Search(string html)
    {
        var updates = new List<CatalogUpdate>();
        var rows = Row().Matches(html);
        for (var i = 0; i < rows.Count; i++)
        {
            var start = rows[i].Index;
            var end = i + 1 < rows.Count ? rows[i + 1].Index : html.IndexOf("</table", start, StringComparison.OrdinalIgnoreCase);
            if (ToUpdate(rows[i].Groups[1].Value, end < 0 ? html[start..] : html[start..end]) is { } update)
            {
                updates.Add(update);
            }
        }

        if (updates.Count > 0)
        {
            int? page = null;
            var hasMore = updates.Count >= PageSize;
            if (PageCount().Match(html) is { Success: true } count)
            {
                page = Number(count.Groups[1].Value);
                hasMore = page < Number(count.Groups[2].Value);
            }

            return new ParsedSearch { Updates = updates.DistinctBy(u => u.Id).ToList(), Page = page, HasMore = hasMore, IsUnderstood = true };
        }

        if (ErrorNumber(html) is { } error)
        {
            return new ParsedSearch { Error = error };
        }

        // Des lignes sans titre lisible ne valent pas « aucun résultat ».
        return new ParsedSearch { IsUnderstood = rows.Count == 0 && NoResult().IsMatch(html) };
    }

    private static CatalogUpdate? ToUpdate(string id, string row)
    {
        var cells = Cell().Split(row).Skip(1).ToList();
        var titleIndex = cells.FindIndex(c => c.Contains(id + "_link", StringComparison.OrdinalIgnoreCase));
        if (titleIndex < 0 || TitleLink().Match(cells[titleIndex]) is not { Success: true } link || Text(link.Groups[1].Value) is not { Length: > 0 } title)
        {
            return null;
        }

        string At(int offset) => titleIndex + offset < cells.Count ? Text(cells[titleIndex + offset]) : string.Empty;
        var version = At(4);
        var size = OriginalSize().Match(row) is { Success: true } bytes && long.TryParse(bytes.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var exact)
            ? exact
            : ParseSize(At(5));
        return new CatalogUpdate
        {
            Id = id.ToLowerInvariant(),
            Title = title,
            Products = At(1),
            Classification = At(2),
            Date = ParseDate(At(3)),
            Version = version.Length == 0 || version.Equals("n/a", StringComparison.OrdinalIgnoreCase) ? null : version,
            Size = size,
        };
    }

    private static CatalogFile? ToFile(Dictionary<string, string> values)
    {
        if (!values.TryGetValue("url", out var address) || DownloadHttp.ParseAddress(address) is not { } uri)
        {
            return null;
        }

        var name = values.GetValueOrDefault("fileName") is { Length: > 0 } given ? given : Uri.UnescapeDataString(uri.Segments[^1]);
        name = name[(name.LastIndexOfAny(['/', '\\']) + 1)..].Trim();
        if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(['<', '>', ':', '"', '|', '?', '*']) >= 0 || name.Any(char.IsControl))
        {
            return null;
        }

        var suffix = NameHash().Match(name) is { Success: true } hash ? hash.Groups[1].Value.ToLowerInvariant() : null;
        return new CatalogFile
        {
            Name = name,
            Address = uri.AbsoluteUri,
            Sha256 = Hex(values.GetValueOrDefault("sha256"), 32),
            Sha1 = Hex(values.GetValueOrDefault("digest"), 20) ?? suffix,
            Architectures = NullIfEmpty(values.GetValueOrDefault("architectures")),
            Languages = NullIfEmpty(values.GetValueOrDefault("languages")),
        };
    }

    /// <summary>Empreinte publiée en base64, ou déjà en hexadécimal.</summary>
    private static string? Hex(string? value, int length)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == length * 2 && text.All(char.IsAsciiHexDigit))
        {
            return text.ToLowerInvariant();
        }

        var bytes = new byte[length + 3];
        return Convert.TryFromBase64String(text, bytes, out var written) && written == length ? Convert.ToHexStringLower(bytes.AsSpan(0, length)) : null;
    }

    /// <summary>Date <c>mois/jour/année</c> ; l'ordre inverse est accepté quand il est le seul possible.</summary>
    private static DateOnly? ParseDate(string text) =>
        DateOnly.TryParseExact(text, ["M/d/yyyy", "yyyy-MM-dd", "d/M/yyyy", "d.M.yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static long? ParseSize(string text)
    {
        if (SizeText().Match(text) is not { Success: true } match
            || !double.TryParse(match.Groups[1].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
        {
            return null;
        }

        return (long)(value * match.Groups[2].Value.ToUpperInvariant() switch { "K" => 1024d, "M" => 1024d * 1024, "G" => 1024d * 1024 * 1024, _ => 1d });
    }

    private static string Text(string html) => Spaces().Replace(WebUtility.HtmlDecode(Tag().Replace(html, " ")), " ").Trim();

    private static string Unescape(string value) => WebUtility.HtmlDecode(Escape().Replace(value, m => m.Groups[1].Success
        ? ((char)int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString()
        : m.Groups[2].Value));

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static int Number(string digits) => int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0;

    [GeneratedRegex(@"<tr\b[^>]*\bid\s*=\s*[""']?([0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})_R\d+", RegexOptions.IgnoreCase, 10_000)]
    private static partial Regex Row();

    [GeneratedRegex(@"<td\b[^>]*>", RegexOptions.IgnoreCase, 10_000)]
    private static partial Regex Cell();

    [GeneratedRegex(@"<a\b[^>]*_link[^>]*>(.*?)</a", RegexOptions.IgnoreCase | RegexOptions.Singleline, 10_000)]
    private static partial Regex TitleLink();

    [GeneratedRegex(@"_originalSize[""']?[^>]*>\s*(\d+)\s*<", RegexOptions.IgnoreCase, 10_000)]
    private static partial Regex OriginalSize();

    [GeneratedRegex(@"\(\s*page\s+(\d+)\s+(?:of|sur)\s+(\d+)\s*\)", RegexOptions.IgnoreCase, 10_000)]
    private static partial Regex PageCount();

    [GeneratedRegex(@"catalogBody_noResultText", RegexOptions.IgnoreCase, 10_000)]
    private static partial Regex NoResult();

    [GeneratedRegex(@"errorPageDisplayedError|\[Error number:", RegexOptions.IgnoreCase, 10_000)]
    private static partial Regex ErrorPage();

    [GeneratedRegex(@"\[Error number:\s*([0-9A-Fx]+)\s*\]", RegexOptions.IgnoreCase, 10_000)]
    private static partial Regex ErrorCode();

    [GeneratedRegex(@"downloadInformation\[(?<update>\d+)\]\.files\[(?<file>\d+)\]\.(?<name>\w+)\s*=\s*(?<quote>['""])(?<value>(?:\\.|(?!\k<quote>).)*)\k<quote>", RegexOptions.IgnoreCase, 10_000)]
    private static partial Regex FileProperty();

    [GeneratedRegex(@"\\(?:u([0-9a-f]{4})|(.))", RegexOptions.IgnoreCase, 10_000)]
    private static partial Regex Escape();

    [GeneratedRegex(@"_([0-9a-f]{40})\.[a-z0-9]+$", RegexOptions.IgnoreCase, 10_000)]
    private static partial Regex NameHash();

    [GeneratedRegex(@"([\d.,]+)\s*([KMG]?)B", RegexOptions.IgnoreCase, 10_000)]
    private static partial Regex SizeText();

    [GeneratedRegex(@"<!--.*?-->|<[^>]*>", RegexOptions.Singleline, 10_000)]
    private static partial Regex Tag();

    [GeneratedRegex(@"\s+", RegexOptions.None, 10_000)]
    private static partial Regex Spaces();
}
