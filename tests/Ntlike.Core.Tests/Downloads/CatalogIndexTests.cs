using System.Diagnostics;
using System.Text;
using Ntlike.Core.Downloads;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Tests.Downloads;

public sealed class CatalogIndexTests
{
    private const string A = "https://download.microsoft.com/download/a/products.cab";
    private const string B = "https://download.microsoft.com/download/b/products.cab";
    private const string C = "https://download.microsoft.com/download/c/products.cab";

    private static readonly IReadOnlyList<WindowsReleaseDate> Releases = DownloadSources.Default.Releases;

    /// <summary>Le même index dans les formes qu'il peut avoir : 11 le 8 décembre 2023, 11 le 26 septembre 2022, 10 le 29 octobre 2021.</summary>
    [Theory]
    [InlineData("elements", $"""
        <?xml version="1.0"?><productsDb><versions>
          <version number="11"><releases>
            <release><date>20231208</date><cabLink>{A}</cabLink></release>
            <release><date>20220926</date><cabLink>{B}</cabLink></release>
          </releases></version>
          <version number="10"><releases><release><date>20211029</date><cabLink>{C}</cabLink></release></releases></version>
        </versions></productsDb>
        """)]
    [InlineData("attributes", $"""
        <catalogs>
          <catalog os="Windows 11" date="2023-12-08" url="{A}"/>
          <catalog os="Windows 11" date="2022-09-26T10:00:00Z" url="{B}"/>
          <catalog os="Windows 10" date="2021-10-29" url="{C}"/>
        </catalogs>
        """)]
    [InlineData("date first", $"""
        <list><win11><date>20231208</date><link>{A}</link><date>20220926</date><link>{B}</link></win11>
        <win10><date>20211029</date><link>{C}</link></win10></list>
        """)]
    [InlineData("date last", $"""
        <list><win11><link>{A}</link><date>20231208</date><link>{B}</link><date>20220926</date></win11>
        <win10><link>{C}</link><date>20211029</date></win10></list>
        """)]
    [InlineData("name element", $"""
        <mct xmlns="urn:x"><product><name>Windows 11</name><r d="20231208"><cab>{A}</cab></r><r d="20220926"><cab>{B}</cab></r></product>
        <product><name>Windows 10</name><r d="20211029"><cab>{C}</cab></r></product></mct>
        """)]
    [InlineData("one more digit", $"""
        <v><ver id="11"><i t="202312081">{A}</i><i t="20220926">{B}</i></ver><ver id="10"><i t="20211029">{C}</i></ver></v>
        """)]
    public void Index_is_read_in_every_plausible_shape(string shape, string xml)
    {
        Assert.NotEmpty(shape);
        Assert.Equal(
            [
                (A, new DateOnly(2023, 12, 8), WindowsFamily.Windows11),
                (B, new DateOnly(2022, 9, 26), WindowsFamily.Windows11),
                (C, new DateOnly(2021, 10, 29), WindowsFamily.Windows10),
            ],
            Parse(xml).Select(e => (e.Address.AbsoluteUri, e.Date!.Value, e.Family!.Value)));
    }

    [Theory]
    [InlineData("<release build=\"22631.2861\"><u>{0}</u></release>", WindowsFamily.Windows11, "23H2")]
    [InlineData("<release><build>10.0.19045.3803</build><u>{0}</u></release>", WindowsFamily.Windows10, "22H2")]
    [InlineData("<r version=\"10\" name=\"1909\"><u>{0}</u></r>", WindowsFamily.Windows10, "1909")]
    [InlineData("<r title=\"Windows 11 22H2\" u=\"{0}\"/>", WindowsFamily.Windows11, "22H2")]
    [InlineData("<r name=\"23H2\" u=\"{0}\"/>", WindowsFamily.Windows11, "23H2")]
    [InlineData("<r name=\"22H2\" u=\"{0}\"/>", null, "22H2")]
    public void Build_or_name_gives_the_version(string item, WindowsFamily? family, string version)
    {
        var entry = Assert.Single(Parse("<x>" + item.Replace("{0}", A, StringComparison.Ordinal) + "</x>"));
        Assert.Equal((family, version), (entry.Family, entry.Version));
    }

    [Fact]
    public void Builds_between_links_go_to_their_own_link()
    {
        var entries = Parse($"<x><build>22631</build><u>{A}</u><build>22000</build><u>{B}</u></x>");
        Assert.Equal([("a", "23H2"), ("b", "21H2")], entries.Select(e => (e.Address.Segments[^2].TrimEnd('/'), e.Version!)).Order());
    }

    [Fact]
    public void File_name_completes_the_index()
    {
        var entries = Parse("""
            <x><u>https://download.microsoft.com/download/1/products_Win11_20231208.cab</u>
            <u>https://download.microsoft.com/download/2/products-Win10-20211029.cab.cab</u></x>
            """);
        Assert.Equal(
            [(new DateOnly(2023, 12, 8), WindowsFamily.Windows11), (new DateOnly(2021, 10, 29), WindowsFamily.Windows10)],
            entries.Select(e => (e.Date!.Value, e.Family!.Value)));
    }

    [Fact]
    public void Only_https_links_of_Microsoft_are_kept()
    {
        var entry = Assert.Single(Parse($"""
            <x><r d="20230101"><u>https://exemple.org/products.cab</u></r><r d="20230201"><u>http://download.microsoft.com/products.cab</u></r>
            <r d="20230301"><u>https://download.microsoft.com.exemple.org/products.cab</u></r><r d="20230401"><u>https://download.microsoft.com/page.html</u></r>
            <r d="20230501"><u>{A}</u></r></x>
            """));
        Assert.Equal((A, new DateOnly(2023, 5, 1)), (entry.Address.AbsoluteUri, entry.Date!.Value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html><body>Maintenance</body></html>")]
    [InlineData("pas du XML")]
    [InlineData("<x><u>https://exemple.org/products.cab</u></x>")]
    [InlineData("<!DOCTYPE x [<!ENTITY a \"b\">]><x>&a;</x>")]
    public void Index_without_catalogue_is_refused_in_one_sentence(string content)
    {
        var error = Assert.Throws<DownloadException>(() => Parse(content));
        Assert.Equal(DownloadErrorKind.InvalidCatalog, error.Kind);
        Assert.InRange(error.Message.Length, 10, 120);
    }

    [Fact]
    public void Endless_nesting_is_refused() =>
        Assert.Throws<DownloadException>(() => Parse(string.Concat(Enumerable.Repeat("<a>", 100_000)) + A + string.Concat(Enumerable.Repeat("</a>", 100_000))));

    [Fact]
    public void Thousands_of_links_are_read_quickly()
    {
        var text = new StringBuilder("<x>");
        for (var i = 0; i < 20_000; i++)
        {
            text.Append($"<date>{new DateOnly(2016, 1, 1).AddDays(i % 2500):yyyyMMdd}</date><u>https://download.microsoft.com/download/{i}/products.cab</u>");
        }

        var watch = Stopwatch.StartNew();
        Assert.Equal(20_000, Parse(text.Append("</x>").ToString()).Count);
        // Large : une lecture en temps quadratique prendrait des minutes, une machine chargée quelques secondes de plus.
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 60);
    }

    [Fact]
    public void Dates_announce_the_versions()
    {
        var index = Index("20210601", "20211115", "20220916", "20230510", "20231221");
        Assert.Equal(["21H1", "21H2", "22H2"], CatalogSearch.Announce(index, WindowsFamily.Windows10, Releases));

        // Sans système indiqué, les mêmes dates valent pour les deux familles.
        Assert.Equal(["21H2", "22H2", "23H2"], CatalogSearch.Announce(index, WindowsFamily.Windows11, Releases));
        Assert.Empty(CatalogSearch.Announce(index.Select(e => e with { Family = WindowsFamily.Windows10 }).ToList(), WindowsFamily.Windows11, Releases));

        // Sans date ni build : toutes les versions sont à chercher.
        Assert.Equal(14, CatalogSearch.Announce(index.Select(e => e with { Date = null }).ToList(), WindowsFamily.Windows10, Releases).Count);
    }

    [Fact]
    public void Search_reads_few_catalogues()
    {
        // Contenu réel de chaque catalogue, inconnu de l'index ; 22H2 paraît avant sa date officielle.
        var content = new Dictionary<string, string>
        {
            ["20170405"] = "1703", ["20170927"] = "1703", ["20171017"] = "1709", ["20180430"] = "1803", ["20181002"] = "1809", ["20190416"] = "1809", ["20190521"] = "1903",
            ["20191112"] = "1909", ["20200313"] = "1909", ["20200527"] = "2004", ["20201020"] = "20H2", ["20210118"] = "20H2", ["20210518"] = "21H1",
            ["20211115"] = "21H2", ["20220916"] = "22H2", ["20230510"] = "22H2", ["20231221"] = "22H2",
        };
        foreach (var version in content.Values.Distinct())
        {
            var search = new CatalogSearch(Index([.. content.Keys]), WindowsFamily.Windows10, version, Releases);
            var reads = 0;
            while (true)
            {
                var entry = search.Next();
                Assert.NotNull(entry);
                Assert.InRange(++reads, 1, 3);
                var found = content[entry.Date!.Value.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture)];
                if (found == version)
                {
                    Assert.Equal(content.Last(c => c.Value == version).Key, entry.Date.Value.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture));
                    break;
                }

                search.Exclude(entry, [found]);
            }
        }
    }

    [Fact]
    public void Search_ends_when_nothing_is_left()
    {
        var search = new CatalogSearch(Index("20190521", "20191112"), WindowsFamily.Windows10, "2004", Releases);
        search.Exclude(search.Next()!, ["1909"]);
        Assert.Null(search.Next());

        // Un catalogue illisible n'écarte que lui-même.
        search = new CatalogSearch(Index("20190521", "20191112"), WindowsFamily.Windows10, "1909", Releases);
        search.Exclude(search.Next()!, []);
        Assert.NotNull(search.Next());
    }

    private static IReadOnlyList<CatalogIndexEntry> Parse(string xml) => CatalogIndex.Parse(Encoding.UTF8.GetBytes(xml), IsMicrosoft);

    private static bool IsMicrosoft(string address) => new Uri(address) is { Scheme: "https" } uri && uri.Host.EndsWith(".microsoft.com", StringComparison.Ordinal);

    private static List<CatalogIndexEntry> Index(params string[] dates) => dates
        .OrderDescending()
        .Select(d => new CatalogIndexEntry(
            new Uri($"https://download.microsoft.com/download/{d}/products.cab"),
            DateOnly.ParseExact(d, "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture),
            null,
            null))
        .ToList();
}
