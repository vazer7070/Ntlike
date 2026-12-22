using System.Net;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Downloads;

/// <summary>Liens d'une page web, dans ses attributs comme dans ses blocs JSON.</summary>
internal static partial class DownloadLinks
{
    /// <summary>Liens https de la page, sans doublon, dans leur ordre d'apparition.</summary>
    public static IEnumerable<Uri> Find(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var text = JsonEscapePattern().Replace(WebUtility.HtmlDecode(html), m => m.Groups["code"].Success ? ((char)Convert.ToInt32(m.Groups["code"].Value, 16)).ToString() : "/");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in LinkPattern().Matches(text))
        {
            var link = WebUtility.HtmlDecode(match.Value).TrimEnd('.', ',', ';', ')', ']', '}');
            if (Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && seen.Add(uri.AbsoluteUri))
            {
                yield return uri;
            }
        }
    }

    /// <summary>
    /// Catalogue <c>products….xml</c> ou <c>.cab</c> proposé par une page du Centre de téléchargement ; null s'il n'y en a pas.
    /// </summary>
    /// <param name="html">Contenu de la page.</param>
    /// <param name="version">Version attendue : un fichier qui la nomme passe avant les autres.</param>
    /// <param name="isTrusted">Adresse acceptée.</param>
    public static Uri? FindCatalog(string html, string? version, Func<string, bool> isTrusted)
    {
        var links = Find(html)
            .Where(u => u.Segments[^1].Contains("products", StringComparison.OrdinalIgnoreCase) && IsCatalog(u) && isTrusted(u.AbsoluteUri))
            .ToList();
        return links.Find(u => version is not null && u.Segments[^1].Contains(version, StringComparison.OrdinalIgnoreCase)) ?? links.FirstOrDefault();
    }

    /// <summary>Liens <c>go.microsoft.com/fwlink</c> d'une page du Centre d'évaluation.</summary>
    public static IReadOnlyList<Uri> FindRedirections(string html)
    {
        var links = Find(html)
            .Where(u => u.IdnHost.Equals("go.microsoft.com", StringComparison.OrdinalIgnoreCase) && u.AbsolutePath.StartsWith("/fwlink", StringComparison.OrdinalIgnoreCase))
            .ToList();

        // Les fichiers portent toujours « culture » ; les liens du pied de page, non.
        var localized = links.Where(u => Parameter(u, "culture") is not null).ToList();
        return localized.Count > 0 ? localized : links;
    }

    /// <summary>Paramètre d'une adresse ; null s'il est absent ou vide.</summary>
    public static string? Parameter(Uri address, string name)
    {
        foreach (var part in address.Query.TrimStart('?').Split('&'))
        {
            var pair = part.Split('=', 2);
            if (pair.Length == 2 && pair[1].Length > 0 && pair[0].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(pair[1]);
            }
        }

        return null;
    }

    /// <summary>L'adresse désigne un fichier <c>.xml</c> ou <c>.cab</c>.</summary>
    public static bool IsCatalog(Uri address) =>
        address.AbsolutePath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || address.AbsolutePath.EndsWith(".cab", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\\/|\\u(?<code>00[2-7][0-9a-f])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex JsonEscapePattern();

    [GeneratedRegex("https://[^\\s\"'<>\\\\`]{4,2000}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LinkPattern();
}
