using System.Text;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Tests.Downloads.Drivers;

public sealed class DriverCatalogTests : IAsyncLifetime
{
    private readonly DriverPackSite _site = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _site.DisposeAsync();

    [Fact]
    public void Dell_IsReadInFull()
    {
        var packs = Parse("Dell", DriverPackSite.DellXml);
        Assert.Equal(3, packs.Count);
        var pack = packs.Single(p => p.Model == "Latitude 5450");
        Assert.Equal(DriverPackSite.DellPack, pack.Address);
        Assert.Equal(["0CB1", "0CB2"], pack.Identifiers.Order());
        Assert.Equal(new DriverPackOs("11", null), pack.Os);
        Assert.Equal("A05", pack.Version);
        Assert.Equal(new DateOnly(2026, 9, 15), pack.Date);
        Assert.Equal(DriverPackSite.DellBytes.Length, pack.Size);
        Assert.Equal(DriverPackSite.Sha256(DriverPackSite.DellBytes), pack.Sha256);
        Assert.Equal(DriverPackSite.Md5(DriverPackSite.DellBytes), pack.Md5);
        Assert.Equal("Dell Latitude 5450, Windows 11", pack.FullName);

        var pe = packs.Single(p => p.Os!.IsWinPE);
        Assert.Equal(string.Empty, pe.Model);
        Assert.Equal("Dell, Windows PE 11", pe.FullName);
        Assert.Equal(".cab", pe.Extension);
    }

    [Fact]
    public void Hp_JoinsFilesAndModels()
    {
        var packs = Parse("HP", DriverPackSite.HpXml);
        Assert.Equal(3, packs.Count);
        var pack = packs[0];
        Assert.Equal("HP EliteBook 840 14 inch G11 Notebook PC", pack.Name);
        Assert.Equal(["8C26", "8C27"], pack.Identifiers);
        Assert.Equal(new DriverPackOs("11", "24H2"), pack.Os);
        Assert.Equal(DriverPackSite.HpPack, pack.Address);
        Assert.Equal(new DateOnly(2026, 6, 11), pack.Date);
        Assert.Equal(DriverPackSite.Sha256(DriverPackSite.HpBytes), pack.Sha256);

        // Adresse sans protocole, et système donné par son seul numéro.
        Assert.Equal(DriverPackSite.HpOldPack, packs[1].Address);
        Assert.Equal("Windows 11 24H2", packs[2].Os!.Text);
    }

    [Fact]
    public void Lenovo_IsRead()
    {
        var packs = Parse("Lenovo", DriverPackSite.LenovoXml);
        Assert.Equal(3, packs.Count);
        Assert.Equal(["21ML", "21MM"], packs[0].Identifiers);
        Assert.Equal(new DriverPackOs("11", "23H2"), packs[0].Os);
        Assert.Equal(new DateOnly(2024, 6, 1), packs[0].Date);
        Assert.Equal(DriverPackSite.Md5(DriverPackSite.LenovoBytes), packs[0].Md5);
        Assert.Null(packs[2].Os!.Version);
        Assert.False(packs[2].HasHash);
    }

    [Theory]
    [InlineData("Dell", """<DriverPackManifest><DriverPackage path="a.cab"><SupportedOperatingSystems><OperatingSystem osCode="Windows10" osArch="x64"/></SupportedOperatingSystems><SupportedSystems><Brand><Display>OptiPlex</Display><Model name="7010"/></Brand></SupportedSystems></DriverPackage><DriverPackage><SupportedSystems/></DriverPackage></DriverPackManifest>""", "OptiPlex 7010")]
    [InlineData("HP", """<NewDataSet><SoftPaqList><SoftPaq><Id>sp1</Id><Url>https://ftp.hp.com/a.exe</Url></SoftPaq><SoftPaq/></SoftPaqList><ProductOSDriverPack><SystemName>HP Z2</SystemName><OSName>Windows 10 64-bit, 1909</OSName><SoftPaqId>sp1</SoftPaqId></ProductOSDriverPack><ProductOSDriverPack><SoftPaqId>sp9</SoftPaqId></ProductOSDriverPack></NewDataSet>""", "HP Z2")]
    [InlineData("Lenovo", """<ModelList><Model name="M70q"><SCCM os="win10">https://download.lenovo.com/a.exe</SCCM><SCCM os="win10" version="1909"/></Model><Model/></ModelList>""", "M70q")]
    public void MissingFields_AreNull(string source, string xml, string model)
    {
        var pack = Assert.Single(Parse(source, xml));
        Assert.Equal(model, pack.Model);
        Assert.Equal("10", pack.Os!.Name);
        Assert.Null(pack.Size);
        Assert.Null(pack.Date);
        Assert.Empty(pack.Identifiers);
        Assert.False(pack.HasHash);
    }

    [Theory]
    [InlineData("Dell", "<DriverPackManifest><DriverPackage")]
    [InlineData("HP", "pas du XML")]
    [InlineData("HP", "<NewDataSet/>")]
    [InlineData("Lenovo", """<!DOCTYPE a [<!ENTITY b "c">]><ModelList/>""")]
    public void DamagedFile_IsOneSentence(string source, string xml)
    {
        var error = Assert.Throws<DownloadException>(() => Parse(source, xml));
        Assert.Equal($"Catalogue {source} illisible.", error.Message);
    }

    [Fact]
    public void AddressOutsideTheManufacturer_IsIgnored() => Assert.Throws<DownloadException>(() => Parse(
        "Lenovo", """<ModelList><Model name="M70q"><SCCM os="win10">https://download.lenovo.com.exemple.test/a.exe</SCCM></Model></ModelList>"""));

    [Theory]
    [InlineData("Windows 11 64-bit, 24H2", "11", "24H2", false, ImageArchitecture.Amd64)]
    [InlineData("Windows 10 IoT Enterprise LTSC 2021", "10", "21H2", false, ImageArchitecture.Amd64)]
    [InlineData("win10 x86", "10", null, false, ImageArchitecture.X86)]
    [InlineData("Windows8.1 x64", "8.1", null, false, ImageArchitecture.Amd64)]
    [InlineData("Windows 7 32-bit", "7", null, false, ImageArchitecture.X86)]
    [InlineData("Windows 11 ARM64 24h2", "11", "24H2", false, ImageArchitecture.Arm64)]
    [InlineData("Windows10 2009", "10", "20H2", false, ImageArchitecture.Amd64)]
    [InlineData("WinPE10.0 x64", "10", null, true, ImageArchitecture.Amd64)]
    [InlineData("PE 11", "11", null, true, ImageArchitecture.Amd64)]
    [InlineData("11 24H2", "11", "24H2", false, ImageArchitecture.Amd64)]
    [InlineData("24H2", null, null, false, ImageArchitecture.Amd64)]
    [InlineData("Linux", null, null, false, ImageArchitecture.Amd64)]
    public void Systems_AreRead(string text, string? name, string? version, bool isWinPE, ImageArchitecture architecture) =>
        Assert.Equal(name is null ? null : new DriverPackOs(name, version, isWinPE, architecture), DriverPackOs.Parse(text));

    [Theory]
    [InlineData(26100, "Windows 11 24H2 à 26H2")]
    [InlineData(19041, "Windows 10 2004 à 22H2")]
    [InlineData(26200, "Windows 11 25H2")]
    [InlineData(20348, "Windows 10 22H2")]
    [InlineData(17763, "Windows 10 1809")]
    [InlineData(9600, "Windows 8.1")]
    [InlineData(null, null)]
    public void Images_HaveASystem(int? build, string? expected) =>
        Assert.Equal(expected, DriverPackOs.From(new WimImageInfo { Index = 1, Name = "x", Architecture = ImageArchitecture.Amd64, Build = build })?.Text);

    /// <summary>Le fichier d'une image dit 19041 pour toutes les versions de 2004 à 22H2 : le pack le plus récent de celles-ci lui va.</summary>
    [Fact]
    public void AnUncertainVersion_TakesTheMostRecentPackOfItsRange()
    {
        var os = DriverPackOs.From(new WimImageInfo { Index = 1, Build = 19041, Architecture = ImageArchitecture.Amd64 });
        DriverPack Pack(string version) => new() { Manufacturer = "HP", Model = "ProBook", Identifiers = [], Os = DriverPackOs.Parse(version), Address = "https://example.org/" + version };
        (string, DriverPackFit)? Chosen(params string[] versions) => DriverPackFinder.Choose(versions.Select(Pack), os) is { } choice ? (choice.Pack.Os!.Text, choice.Fit) : null;
        Assert.Equal(("Windows 10 21H2", DriverPackFit.Exact), Chosen("10 1909", "10 2004", "10 21H2", "11 23H2"));
        Assert.Equal(("Windows 10 22H2", DriverPackFit.Exact), Chosen("10 22H2", "10 21H2"));
        Assert.Equal(("Windows 10 1909", DriverPackFit.Closest), Chosen("10 1909", "11 21H2"));
    }

    [Fact]
    public async Task Catalogs_AreKeptOneDay()
    {
        var first = await _site.Catalog.LoadAsync();
        Assert.Equal(9, first.Packs.Count);
        Assert.All(first.Sources, s => Assert.True(s.ReadAt == _site.Time.GetUtcNow() && s.Error is null));

        // Une autre session relit la copie du disque.
        await _site.NewCatalog().LoadAsync();
        Assert.Equal(1, _site.Server.Hits(DriverPackSite.HpCatalog));
        await _site.Catalog.LoadAsync(DriverPackRead.Refresh);
        Assert.Equal(2, _site.Server.Hits(DriverPackSite.HpCatalog));
        _site.Time.Advance(TimeSpan.FromHours(25));
        await _site.NewCatalog().LoadAsync();
        Assert.Equal(3, _site.Server.Hits(DriverPackSite.HpCatalog));
        await _site.NewCatalog().LoadAsync(DriverPackRead.CacheOnly);
        Assert.Equal(3, _site.Server.Hits(DriverPackSite.HpCatalog));
    }

    [Fact]
    public async Task AFailingSource_DoesNotBreakTheOthers()
    {
        _site.Server.Files.Remove(TestHttpServer.PathOf(DriverPackSite.DellCatalog));
        _site.Serve(DriverPackSite.LenovoCatalog, Encoding.UTF8.GetBytes("<html>Maintenance</html>"));
        var catalog = await _site.Catalog.LoadAsync();
        Assert.All(catalog.Packs, p => Assert.Equal("HP", p.Manufacturer));
        Assert.Equal(["Dell : Fichier introuvable sur le serveur (404).", null, "Lenovo : Catalogue Lenovo illisible."], catalog.Sources.Select(s => s.Error));
    }

    [Fact]
    public async Task AFailedRefresh_KeepsTheLastCopy()
    {
        var date = _site.Time.GetUtcNow();
        await _site.Catalog.LoadAsync();
        _site.Server.Files.Remove(TestHttpServer.PathOf(DriverPackSite.DellCatalog));
        _site.Time.Advance(TimeSpan.FromDays(3));
        var catalog = await _site.NewCatalog().LoadAsync();
        Assert.Contains(catalog.Packs, p => p.Manufacturer == "Dell");
        Assert.Equal(date, catalog.Sources[0].ReadAt);
        Assert.NotNull(catalog.Sources[0].Error);
    }

    private static IReadOnlyList<DriverPack> Parse(string source, string xml) => DriverCatalogParser.Parse(DriverPackSources.Default.Find(source)!, Encoding.UTF8.GetBytes(xml));
}
