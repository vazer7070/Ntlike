using System.Text.RegularExpressions;
using Ntlike.Core.Downloads.Linux;

namespace Ntlike.Core.Tests.Downloads.Linux;

/// <summary>Cohérence du catalogue livré.</summary>
public sealed class LinuxDownloadSourcesTests
{
    private static readonly LinuxDownloadSources Catalog = LinuxDownloadSources.Default;

    [Fact]
    public void Identifiers_and_names_are_unique()
    {
        Assert.Equal(Catalog.Systems.Count, Catalog.Systems.Select(s => s.Id).Distinct().Count());
        Assert.Equal(Catalog.Systems.Count, Catalog.Systems.Select(s => s.Name).Distinct().Count());
        Assert.All(Catalog.Systems, s =>
        {
            Assert.Matches("^[a-z0-9-]+$", s.Id);
            Assert.Equal(s.Versions.Count, s.Versions.Select(v => v.Version).Distinct().Count());
        });
        Assert.Equal("ubuntu", Catalog.Systems[0].Id);
    }

    [Fact]
    public void Every_address_is_https_without_leftover_mark()
    {
        foreach (var system in Catalog.Systems)
        {
            var addresses = system.Sites.SelectMany(s => s.Files.Select(f => f.Address).Concat(s.Files.Select(f => f.Checksum).Where(c => c?.StartsWith('.') == false))
                .Concat(s.Folders.Where(f => s.Index is null || f.Contains("://", StringComparison.Ordinal))).Append(s.Index)).Append(system.Page);
            foreach (var address in addresses.OfType<string>())
            {
                var full = LinuxDownloadSources.Expand(address, system.Id, "9.6", "9.6", "x");
                Assert.StartsWith("https://", full, StringComparison.Ordinal);
                Assert.DoesNotContain('{', full);
                Assert.True(Uri.TryCreate(full, UriKind.Absolute, out _), full);
            }
        }
    }

    [Fact]
    public void Expressions_compile_and_can_find_a_version()
    {
        foreach (var site in Catalog.Systems.SelectMany(s => s.Sites))
        {
            foreach (var pattern in new[] { site.Match, site.Only, site.Into, site.Include, site.Exclude }.Concat(site.Files.Select(f => f.Only)).OfType<string>())
            {
                _ = new Regex(pattern);
            }

            Assert.True(site.Match is null || site.Match.Contains("(?<version>", StringComparison.Ordinal) || site.Match.Contains("(?<codename>", StringComparison.Ordinal));
            Assert.True(site.Kind is not (LinuxSiteKind.Folders or LinuxSiteKind.Files) || (site.Index is null) == (site.Match is null));
        }

        Assert.All(Catalog.Systems, s => Assert.All(s.Editions.Select(e => e.Match).Concat(s.Prefer), p => _ = new Regex(p)));
    }

    [Fact]
    public void Every_site_says_where_it_comes_from()
    {
        Assert.All(Catalog.Systems.SelectMany(s => s.Sites), s => Assert.False(string.IsNullOrWhiteSpace(s.Source)));
        Assert.All(Catalog.Systems.SelectMany(s => s.Sites), s =>
            Assert.True(s.Source.Contains("Lu et vérifié", StringComparison.Ordinal) != s.Source.Contains("non lu", StringComparison.Ordinal), s.Source));
    }

    [Fact]
    public void Editions_shown_first_exist() =>
        Assert.All(Catalog.Systems, s => Assert.All(s.Order, o => Assert.Contains(o, s.Editions.Select(e => e.Name))));

    [Theory]
    [InlineData("ubuntu", "24.04", "noble", true)]
    [InlineData("kubuntu", "24.04", "noble", true)]
    [InlineData("debian", "13.3.0", "trixie", false)]
    public void Versions_know_their_name_and_support(string system, string version, string codename, bool isLongTerm)
    {
        var known = Catalog.Systems.Single(s => s.Id == system).Known(version)!;
        Assert.Equal((codename, isLongTerm), (known.Codename, known.Lts));
        Assert.NotNull(known.End);
    }

    [Theory]
    [InlineData("rhel")]
    [InlineData("sles")]
    [InlineData("zorin")]
    [InlineData("elementary")]
    public void Publishers_without_a_list_only_have_a_page(string id) => Assert.False(Catalog.Systems.Single(s => s.Id == id).ToSystem().IsListed);
}
