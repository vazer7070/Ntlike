using Ntlike.Core.Downloads;
using Ntlike.Core.Imaging;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Tests.Downloads;

public sealed class DownloadSourcesTests
{
    private static readonly DownloadSources Sources = DownloadSources.Default;

    private static readonly List<DownloadableImage> Images =
        Enum.GetValues<WindowsFamily>().SelectMany(Sources.IsoImagesOf).ToList();

    [Fact]
    public void Every_address_is_an_https_address_of_Microsoft()
    {
        var addresses = Sources.Catalogs.SelectMany(c => new[] { c.Address, c.Page })
            .Concat(Images.SelectMany(i => new[] { i.Address, i.PageAddress }))
            .Concat(Sources.Pages.Select(p => p.Address))
            .OfType<string>()
            .ToList();
        Assert.NotEmpty(addresses);
        Assert.All(addresses, a =>
        {
            var uri = new Uri(a);
            Assert.Equal("https", uri.Scheme);
            Assert.EndsWith(".microsoft.com", uri.Host, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Entries_are_coherent()
    {
        Assert.Equal(Sources.Catalogs.Count, Sources.Catalogs.Select(c => c.Id).Distinct().Count());
        Assert.All(Sources.Catalogs, c => Assert.True(c.Address is not null || c.Page is not null));
        Assert.Equal(Images.Count, Images.Select(i => i.Id).Distinct().Count());
        Assert.All(Images, i =>
        {
            Assert.NotNull(LocaleCatalog.Find(i.Language));
            Assert.NotEqual(ImageArchitecture.Unknown, i.Architecture);
            Assert.Contains(WindowsReleases.All, r => r.Family == i.Family && r.Label == i.Version);
            Assert.True(i.Sha256 is null || (i.Sha256.Length == 64 && i.Size > 0));
            Assert.True(i.Address is not null || i.PageAddress is not null);
            Assert.True(i.Build is null || WindowsReleases.Find(MediaCatalogParser.BuildKey(i.Build).Build, i.Family == WindowsFamily.Server)?.Label == i.Version);
        });
        Assert.All(Enum.GetValues<WindowsFamily>(), f => Assert.NotNull(Sources.PageOf(f)));
    }

    [Fact]
    public void Known_image_is_checked_and_named()
    {
        var english = Images.Single(i => i.Id == "server-2025-en-us");
        Assert.True(english.HasChecksum);
        Assert.Equal("Standard, Datacenter (180 jours)", english.EditionText);
        Assert.Equal("Windows Server 2025", english.Name);
    }

    [Fact]
    public void Language_without_known_address_leads_to_the_page()
    {
        var source = new IsoImageSource { Id = "essai", Version = "2019", Page = "https://www.microsoft.com/x", Languages = ["fr-FR"] };
        var image = Assert.Single(source.ToImages());
        Assert.Equal("essai-fr-fr", image.Id);
        Assert.False(image.IsDownloadable);
        Assert.NotNull(image.PageAddress);
    }
}
