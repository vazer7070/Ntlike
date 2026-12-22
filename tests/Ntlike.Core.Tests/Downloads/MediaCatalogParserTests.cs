using System.Text;
using Ntlike.Core.Downloads;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Tests.Downloads;

public sealed class MediaCatalogParserTests
{
    [Fact]
    public void Recent_catalog_gives_one_image_per_file()
    {
        var images = Parse(SampleCatalogs.Recent);

        Assert.Equal(4, images.Count);
        var image = images.Single(i => i is { Language: "fr-FR", EditionFamily: DownloadEditionFamily.Consumer, Architecture: ImageArchitecture.Amd64 });
        Assert.Equal("Windows 11 26H2", image.Name);
        Assert.Equal("26300.9711", image.Build);
        Assert.Equal("Famille, Professionnel, Éducation", image.EditionText);
        Assert.Equal(["Core", "Professional"], image.Editions);
        Assert.Equal(6_172_000_000, image.Size);
        Assert.Equal(new string('a', 64), image.Sha256);
        Assert.Null(image.Sha1);
        Assert.Equal(DownloadFormat.Esd, image.Format);
        Assert.False(image.IsEncrypted);
        Assert.Equal("windows11-26h2-26300.9711-fr-fr-x64-consumer", image.Id);
        Assert.Equal("Windows11_26H2_26300.9711_fr-FR_x64_Consumer", image.BaseName);
        Assert.Equal("test", image.CatalogId);

        Assert.Equal("Entreprise, Professionnel, Éducation", images.Single(i => i.EditionFamily == DownloadEditionFamily.Business).EditionLabel);
        Assert.Equal("Famille Chine", images.Single(i => i.EditionFamily == DownloadEditionFamily.China).EditionLabel);
        Assert.Equal(ImageArchitecture.Arm64, images.Single(i => i.Architecture == ImageArchitecture.Arm64).Architecture);
    }

    [Fact]
    public void Old_catalog_without_catalog_element_is_read()
    {
        var images = Parse(SampleCatalogs.Old);

        Assert.Equal(3, images.Count);
        Assert.All(images, i => Assert.Equal("Windows 10 1607", i.Name));
        var pro = images.Single(i => i.Editions.Contains("Professional"));
        Assert.Equal("Famille, Professionnel", pro.EditionLabel);
        Assert.Equal(new string('b', 40), pro.Sha1);
        Assert.Equal("Éducation N", images.Single(i => i.Editions.Contains("EducationN")).EditionLabel);
        Assert.True(images.Single(i => i.Editions.Contains("Enterprise")).IsEncrypted);
        Assert.False(images.Single(i => i.Editions.Contains("Enterprise")).IsDownloadable);
        Assert.Equal(3, images.Select(i => i.Id).Distinct().Count());
    }

    [Fact]
    public void Namespaces_and_letter_case_do_not_matter()
    {
        var images = Parse("""
            <?xml version="1.0"?>
            <m:mct xmlns:m="urn:x"><m:publishedmedia><m:files>
              <m:file><m:FILENAME>99999.12345.300101-0101.zz_release_CLIENTCONSUMER_RET_x64FRE_sr-latn-rs.esd</m:FILENAME>
                <m:architecture>AMD64</m:architecture><m:size>abc</m:size><m:sha1>court</m:sha1>
                <m:filepath> https://dl.delivery.mp.microsoft.com/x/a.esd </m:filepath></m:file>
              <m:file><m:filename>sans adresse</m:filename></m:file>
              <m:file><m:filepath>ftp://x/a.esd</m:filepath></m:file>
              <m:file/>
            </m:files></m:publishedmedia></m:mct>
            """);

        var image = Assert.Single(images);
        Assert.Equal("99999", image.Version);
        Assert.Equal(WindowsFamily.Windows11, image.Family);
        Assert.Equal("99999.12345", image.Build);
        Assert.Equal("sr-Latn-RS", image.Language);
        Assert.Null(image.Size);
        Assert.False(image.HasChecksum);
    }

    [Fact]
    public void Same_file_under_two_addresses_is_listed_once_and_newest_comes_first()
    {
        var images = Parse(SampleCatalogs.Wrap(
            SampleCatalogs.File("22631.2861.231204-0538.23h2_ni_release_svc_refresh_CLIENTCONSUMER_RET_x64FRE_fr-fr.esd", "fr-fr", "Core", "x64", sha256: new string('1', 64), folder: "a"),
            SampleCatalogs.File("22631.2861.231204-0538.23h2_ni_release_svc_refresh_CLIENTCONSUMER_RET_x64FRE_fr-fr.esd", "fr-fr", "Core", "x64", sha256: new string('1', 64), folder: "b"),
            SampleCatalogs.File("22631.12861.241204-0538.23h2_ni_release_svc_refresh_CLIENTCONSUMER_RET_x64FRE_fr-fr.esd", "fr-fr", "Core", "x64", sha256: new string('2', 64), folder: "c")));

        Assert.Equal(["22631.12861", "22631.2861"], images.Select(i => i.Build));
    }

    [Theory]
    [InlineData("<MCT><Catalogs>")]
    [InlineData("pas du xml")]
    [InlineData("")]
    [InlineData("<MCT/>")]
    [InlineData("<!DOCTYPE x [<!ENTITY a \"b\">]><MCT><File><FilePath>&a;</FilePath></File></MCT>")]
    public void Damaged_catalog_is_refused_in_one_sentence(string xml)
    {
        var error = Assert.Throws<DownloadException>(() => Parse(xml));
        Assert.Equal(DownloadErrorKind.InvalidCatalog, error.Kind);
    }

    [Theory]
    [InlineData("SERVER_EVAL_x64FRE_fr-fr.iso", "fr-FR")]
    [InlineData("26100.1742.240906-0331.ge_release_svc_refresh_SERVER_EVAL_x64FRE_en-us_1.iso", "en-US")]
    [InlineData("image.iso", null)]
    [InlineData("products.cab", null)]
    public void Language_is_found_in_names(string name, string? expected) => Assert.Equal(expected, MediaCatalogParser.LanguageIn(name));

    private static IReadOnlyList<DownloadableImage> Parse(string xml) =>
        MediaCatalogParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(xml)), "test");
}
