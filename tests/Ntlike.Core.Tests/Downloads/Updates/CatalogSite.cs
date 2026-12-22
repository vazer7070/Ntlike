using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Updates;

namespace Ntlike.Core.Tests.Downloads.Updates;

/// <summary>Mise à jour servie par <see cref="CatalogSite"/>.</summary>
internal sealed record SiteUpdate(string Id, string Title, string Date)
{
    public string Products { get; init; } = "Windows 11";

    public string Classification { get; init; } = "Security Updates";

    public string Version { get; init; } = "n/a";

    public long Size { get; init; } = 4_321_000_000;

    /// <summary>Fichiers : nom et contenu.</summary>
    public IReadOnlyList<(string Name, byte[] Content)> Files { get; init; } = [];

    /// <summary>Publie l'empreinte SHA-256, comme pour les fichiers récents.</summary>
    public bool Sha256 { get; init; } = true;
}

/// <summary>Imitation du catalogue Microsoft Update : mêmes pages, sans réseau.</summary>
internal sealed class CatalogSite : HttpMessageHandler
{
    public List<SiteUpdate> Updates { get; } = [];

    /// <summary>Adresses demandées (chemin et paramètres décodés), dans l'ordre.</summary>
    public List<string> Requests { get; } = [];

    /// <summary>Le site ne répond plus.</summary>
    public bool IsDown { get; set; }

    /// <summary>Les fichiers ne se téléchargent plus.</summary>
    public bool FilesAreDown { get; set; }

    /// <summary>Réponse imposée aux recherches (page changée, erreur).</summary>
    public Queue<string> Pages { get; } = new();

    /// <summary>La première page porte le numéro 0 dans l'adresse.</summary>
    public bool IsZeroBased { get; set; } = true;

    /// <summary>Contenu envoyé à la place du bon.</summary>
    public byte[]? WrongContent { get; set; }

    public Action<string>? OnRequest { get; set; }

    public static string Id(int number) => $"{number:x8}-1111-4222-8333-444455556666";

    /// <summary>Client du catalogue relié à ce site.</summary>
    public UpdateCatalogClient CreateCatalog(string? cache = null, TimeProvider? time = null) =>
        new(CreateHttp(), new UpdateCatalogOptions { CacheFolder = cache, RetryDelays = [TimeSpan.Zero], Time = time ?? TimeProvider.System });

    public HttpClient CreateHttp() => DownloadHttp.Configure(new HttpClient(this, disposeHandler: false));

    public FileDownloader CreateDownloader() => new(CreateHttp(), new FileDownloaderOptions { RetryDelays = [] });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var address = request.RequestUri!;
        var text = Uri.UnescapeDataString(address.PathAndQuery);
        Requests.Add(text);
        OnRequest?.Invoke(text);
        cancellationToken.ThrowIfCancellationRequested();
        if (IsDown)
        {
            throw new HttpRequestException(HttpRequestError.ConnectionError, "Connexion impossible.");
        }

        if (address.AbsolutePath.EndsWith("/Search.aspx", StringComparison.Ordinal))
        {
            return Html(Pages.TryDequeue(out var page) ? page : Search(address));
        }

        if (address.AbsolutePath.EndsWith("/DownloadDialog.aspx", StringComparison.Ordinal))
        {
            var body = WebUtility.UrlDecode(await request.Content!.ReadAsStringAsync(cancellationToken));
            Assert.Equal(HttpMethod.Post, request.Method);
            return Html(Updates.FirstOrDefault(u => body.Contains(u.Id, StringComparison.Ordinal)) is { } update ? CatalogPages.Dialog(update) : CatalogPages.Dialog(null));
        }

        var content = Updates.SelectMany(u => u.Files).FirstOrDefault(f => address.AbsolutePath.EndsWith("/" + f.Name, StringComparison.Ordinal)).Content;
        return content is null || FilesAreDown
            ? new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request }
            : new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(WrongContent ?? content) };
    }

    private static HttpResponseMessage Html(string page) => new(HttpStatusCode.OK) { Content = new StringContent(page, Encoding.UTF8, "text/html") };

    private string Search(Uri address)
    {
        var parameters = address.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        var words = parameters["q"].Split(' ');
        var found = Updates
            .Where(u => words.All(w => w.StartsWith('-') ? !Contains(u, w[1..]) : Contains(u, w)))
            .OrderByDescending(u => DateTime.Parse(u.Date, CultureInfo.InvariantCulture))
            .ToList();
        var page = parameters.TryGetValue("p", out var number) ? int.Parse(number, CultureInfo.InvariantCulture) - (IsZeroBased ? 0 : 1) : 0;
        var pages = Math.Max(1, (found.Count + 24) / 25);
        page = Math.Clamp(page, 0, pages - 1);
        return found.Count == 0 ? CatalogPages.NoResult(parameters["q"]) : CatalogPages.Results(found.Skip(page * 25).Take(25), page + 1, pages, found.Count);
    }

    private static bool Contains(SiteUpdate update, string word) =>
        (update.Title + " " + update.Products).Contains(word, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Pages écrites sur le modèle de celles du catalogue.</summary>
internal static class CatalogPages
{
    public static string Results(IEnumerable<SiteUpdate> updates, int page = 1, int pages = 1, int total = 1)
    {
        var html = new StringBuilder("""
            <!DOCTYPE html PUBLIC "-//W3C//DTD XHTML 1.0 Transitional//EN" "http://www.w3.org/TR/xhtml1/DTD/xhtml1-transitional.dtd">
            <html xmlns="http://www.w3.org/1999/xhtml"><head id="ctl00_Head1"><title>Microsoft Update Catalog</title>
            <script type="text/javascript">var g_id = '00000000-0000-0000-0000-000000000000_R0';</script></head><body>
            <form name="aspnetForm" method="post" action="./Search.aspx" id="aspnetForm">
            <input type="hidden" name="__VIEWSTATE" id="__VIEWSTATE" value="/wEPDwUKLTk2" />

            """);
        html.Append(CultureInfo.InvariantCulture, $"""
            <span id="ctl00_catalogBody_searchDuration">1 - 25 of {total} (page {page} of {pages})</span>
            <table cellspacing="0" cellpadding="4" id="ctl00_catalogBody_updateMatches" style="width:100%;">
            <tr id="headerRow" class="resultsHeader"><td class="resultsheader" scope="col">&nbsp;</td><td class="resultsheader" id="titleHeader">Title</td>
            <td>Products</td><td>Classification</td><td>Last Updated</td><td>Version</td><td>Size</td><td>&nbsp;</td></tr>

            """);
        var row = 0;
        foreach (var update in updates)
        {
            html.Append(Row(update, row++));
        }

        return html.Append("</table></form></body></html>").ToString();
    }

    public static string NoResult(string query) => $"""
        <html><head><title>Microsoft Update Catalog</title></head><body><div id="ctl00_catalogBody_tdSearchContent">
        <span id="ctl00_catalogBody_noResultText">We did not find any results for "{WebUtility.HtmlEncode(query)}"</span></div></body></html>
        """;

    public const string ServerError = """
        <html><head><title>Microsoft Update Catalog</title></head><body>
        <div id="errorPageDisplayedError">The website has encountered a problem <br/>[Error number: 8DDD0010]</div></body></html>
        """;

    public static string Dialog(SiteUpdate? update)
    {
        var html = new StringBuilder("""
            <html><head><script language="javascript" type="text/javascript">
            var downloadInformation = new Array();
            downloadInformation[0] = new Object();

            """);
        if (update is not null)
        {
            html.Append(CultureInfo.InvariantCulture, $"downloadInformation[0].enTitle ='{update.Title.Replace("'", "\\'", StringComparison.Ordinal)}';\ndownloadInformation[0].files = new Array();\n");
            for (var i = 0; i < update.Files.Count; i++)
            {
                var (name, content) = update.Files[i];
                html.Append(CultureInfo.InvariantCulture, $"""
                    downloadInformation[0].files[{i}] = new Object();
                    downloadInformation[0].files[{i}].url = 'http://catalog.s.download.windowsupdate.com/d/msdownload/update/software/secu/2025/12/{name}';
                    downloadInformation[0].files[{i}].digest = '{Convert.ToBase64String(SHA1.HashData(content))}';
                    downloadInformation[0].files[{i}].architectures = 'AMD64';
                    downloadInformation[0].files[{i}].languages = 'all';
                    downloadInformation[0].files[{i}].longLanguages = 'all';
                    downloadInformation[0].files[{i}].fileName = '{name}';
                    {(update.Sha256 ? $"downloadInformation[0].files[{i}].sha256 = '{Convert.ToBase64String(SHA256.HashData(content))}';" : string.Empty)}

                    """);
            }
        }

        return html.Append("</script></head><body></body></html>").ToString();
    }

    private static string Row(SiteUpdate update, int row) => $"""
        <tr id="{update.Id}_R{row}" style="background-color:White;">
        <td class="resultsbottomBorder" style="width:1%;" id="{update.Id}_C0_R{row}"><input type="image" id="{update.Id}_selectImage" /></td>
        <td class="resultsbottomBorder resultspadding" id="{update.Id}_C1_R{row}">
            <a id='{update.Id}_link' href="javascript:void(0);" onclick='goToDetails("{update.Id}");' class="contentTextItemSpacerNoBreakLink">
                {WebUtility.HtmlEncode(update.Title)}
            </a>
        </td>
        <td class="resultsbottomBorder resultspadding" id="{update.Id}_C2_R{row}">
            {WebUtility.HtmlEncode(update.Products)}
        </td>
        <td class="resultsbottomBorder resultspadding" id="{update.Id}_C3_R{row}">
            {update.Classification}
        </td>
        <td class="resultsbottomBorder resultspadding" id="{update.Id}_C4_R{row}">
            {update.Date}
        </td>
        <td class="resultsbottomBorder resultspadding" id="{update.Id}_C5_R{row}">
            {update.Version}
        </td>
        <td class="resultsbottomBorder resultspadding" id="{update.Id}_C6_R{row}">
            <span id="{update.Id}_size">{(update.Size / 1048576d).ToString("0.0", CultureInfo.InvariantCulture)} MB</span>
            <span class="noDisplay" id="{update.Id}_originalSize">{update.Size}</span>
        </td>
        <td class="resultsbottomBorder" id="{update.Id}_C7_R{row}"><input id="{update.Id}" class="flatBlueButtonDownload" type="button" value='Download' /></td>
        </tr>

        """;
}
