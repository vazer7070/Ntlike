using Ntlike.Core.Downloads;

namespace Ntlike.Core.Tests.Downloads;

public sealed class DownloadLinksTests
{
    private const string File = "https://download.microsoft.com/download/1b2c3d4e-0000-4111-8222-333344445555/products.xml";

    [Theory]
    [InlineData("<a href=\"{0}\">Download</a>")]
    [InlineData("<a data-bi='x' href='{0}'>Download</a>")]
    [InlineData("<script>window.__DLCDetails__={\"dlcDetailsView\":{\"downloadFile\":[{\"name\":\"products.xml\",\"url\":\"{json}\",\"size\":\"1\"}]}}</script>")]
    [InlineData("<script type=\"application/json\">{\"url\":\"{unicode}\"}</script>")]
    [InlineData("<div data-config=\"{&quot;url&quot;:&quot;{0}&quot;}\"></div>")]
    public void Catalogue_is_found_wherever_the_page_puts_it(string page)
    {
        page = page.Replace("{0}", File, StringComparison.Ordinal)
            .Replace("{json}", File.Replace("/", "\\/", StringComparison.Ordinal), StringComparison.Ordinal)
            .Replace("{unicode}", File.Replace("/", "\\u002F", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(File, Find("<html><a href=\"https://www.microsoft.com/\">x</a>" + page + "</html>")?.AbsoluteUri);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<a href=\"https://download.microsoft.com/download/1/guide.pdf\">x</a>")]
    [InlineData("<a href=\"https://download.microsoft.com/download/1/sample.xml\">x</a>")]
    [InlineData("<a href=\"http://download.microsoft.com/download/1/products.xml\">x</a>")]
    [InlineData("<a href=\"https://exemple.org/products.xml\">x</a>")]
    [InlineData("<a href=\"https://microsoft.com.exemple.org/products.cab\">x</a>")]
    public void Other_links_are_ignored(string page) => Assert.Null(Find(page));

    [Fact]
    public void File_naming_the_version_comes_first()
    {
        const string page = "<a href='https://download.microsoft.com/1/products_24H2.xml'></a><a href='https://download.microsoft.com/1/products_25H2.cab'></a>";
        Assert.EndsWith("products_25H2.cab", Find(page)!.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public void Redirections_are_distinct_and_decoded()
    {
        var links = DownloadLinks.FindRedirections("""
            <a href="https://go.microsoft.com/fwlink/?linkid=1&amp;clcid=0x40c&amp;culture=fr-fr&amp;country=fr">ISO</a>
            <a href="https://go.microsoft.com/fwlink/?linkid=1&#38;clcid=0x40c&#38;culture=fr-fr&#38;country=fr">ISO</a>
            <a href="https://go.microsoft.com/fwlink/p/?linkid=2&culture=de-de&country=de">ISO</a>
            <a href="https://go.microsoft.com/fwlink/?LinkId=521839">Confidentialité</a>
            <a href="http://go.microsoft.com/fwlink/?linkid=3&culture=it-it">ISO</a>
            """);
        Assert.Equal(["fr-fr", "de-de"], links.Select(l => DownloadLinks.Parameter(l, "culture")));
        Assert.Equal("fr", DownloadLinks.Parameter(links[0], "COUNTRY"));

        // Sans aucun lien localisé, tous sont essayés.
        Assert.Single(DownloadLinks.FindRedirections("<a href=\"https://go.microsoft.com/fwlink/?LinkId=521839\">x</a>"));
    }

    private static Uri? Find(string page) =>
        DownloadLinks.FindCatalog(page, "25H2", a => new Uri(a).Host.EndsWith(".microsoft.com", StringComparison.Ordinal));
}
