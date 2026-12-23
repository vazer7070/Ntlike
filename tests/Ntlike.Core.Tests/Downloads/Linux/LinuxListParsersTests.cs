using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Linux;
using static Ntlike.Core.Tests.Downloads.Linux.LinuxSamples;

namespace Ntlike.Core.Tests.Downloads.Linux;

public sealed class LinuxListParsersTests
{
    [Fact]
    public void Real_index_of_ubuntu_lists_its_folders()
    {
        var entries = FolderListing.Read(Real("releases.html"), new Uri("https://releases.ubuntu.com/"));
        Assert.Contains(entries, e => e is { Name: "noble", IsFolder: true });
        Assert.All(entries, e => Assert.Equal("releases.ubuntu.com", e.Address.Host));
        Assert.DoesNotContain(entries, e => e.Name.Contains('?', StringComparison.Ordinal) || e.Name.Length == 0);
    }

    [Fact]
    public void Real_folder_of_ubuntu_gives_dates_and_rounded_sizes()
    {
        var file = FolderListing.Read(Real("old-warty.html"), new Uri("https://old-releases.ubuntu.com/releases/warty/")).Single(e => e.Name == "warty-release-install-i386.iso");
        Assert.Equal(new DateOnly(2004, 10, 19), file.Date);
        Assert.Null(file.Size);
        Assert.Equal(523L << 20, file.ApproximateSize);
        Assert.Equal("https://old-releases.ubuntu.com/releases/warty/warty-release-install-i386.iso", file.Address.AbsoluteUri);
    }

    [Fact]
    public void Text_above_the_list_does_not_give_a_size()
    {
        const string Html = "<a href='a.iso'>PC</a> <p>At least 256M of RAM.</p> <a href='b.iso'>b</a> 700M "
            + "<a href='a.iso'>a.iso</a></td><td>2009-10-27 18:31 </td><td>691M</td> <a href='a.iso'>a.iso</a> 12M";
        var entries = FolderListing.Read(Html, new Uri("https://example.org/iso/"));
        Assert.Equal([("a.iso", 691L << 20, new DateOnly(2009, 10, 27)), ("b.iso", 700L << 20, null)], entries.Select(e => (e.Name, e.ApproximateSize!.Value, e.Date)));
    }

    [Fact]
    public void Nginx_gives_exact_sizes()
    {
        var entries = FolderListing.Read(Nginx(("x86_64/", "-"), ("a%2Bb.iso", "365953024")), new Uri("https://example.org/iso"));
        Assert.Equal(["x86_64", "a+b.iso"], entries.Select(e => e.Name));
        Assert.True(entries[0].IsFolder);
        Assert.Equal((365953024L, new DateOnly(2026, 3, 14)), (entries[1].Size, entries[1].Date));
    }

    [Fact]
    public void Links_outside_of_the_folder_are_ignored()
    {
        var html = "<a href='https://evil.example/x.iso'>x</a><a href='http://example.org/iso/y.iso'>y</a><a href='/other/z.iso'>z</a><a href='sub/w.iso'>w</a>"
            + "<a href='..%2Fv.iso'>v</a><a href='#top'>t</a><a href='u.iso?sort=1'>u</a><a href='ok.iso'>ok</a>";
        Assert.Equal(["ok.iso"], FolderListing.Read(html, new Uri("https://example.org/iso/")).Select(e => e.Name));
    }

    [Fact]
    public void Checksums_of_gnu_and_bsd_are_read()
    {
        var real = ChecksumList.Read(Real("releases-noble.sums"));
        Assert.Equal("4da4a0c9035da8e68a59a838674f403f0a54472c78a83b4fb7f78d03588f85a7", real["ubuntu-24.04.5.1-desktop-amd64.iso"].Checksum);
        Assert.Equal("7159290f68dff2a93f1a07d2c2b6ce35", ChecksumList.Read(Real("old-warty.md5"))["warty-release-install-amd64.iso"].Checksum);

        var bsd = ChecksumList.Read(Bsd("Rocky-10.1-x86_64-dvd1.iso", 9_000_000_000, A))["Rocky-10.1-x86_64-dvd1.iso"];
        Assert.Equal((A, 9_000_000_000L), (bsd.Checksum, bsd.Size));
        Assert.Equal(B, ChecksumList.Read($"{B}  ./iso/x.iso\r\n")["x.iso"].Checksum);
    }

    [Fact]
    public void Single_checksum_must_be_unambiguous()
    {
        Assert.Equal(A, ChecksumList.ReadSingle($"{A}  daté-20261201.iso", "x.iso"));
        Assert.Equal(A, ChecksumList.ReadSingle(A.ToUpperInvariant(), "x.iso"));
        Assert.Equal(B, ChecksumList.ReadSingle($"{A} a.iso\n{B} x.iso", "x.iso"));
        Assert.Null(ChecksumList.ReadSingle($"{A} a.iso\n{B} b.iso", "x.iso"));
        Assert.Null(ChecksumList.ReadSingle("<html>404</html>", "x.iso"));
    }

    [Fact]
    public void Best_checksum_files_come_first()
    {
        FolderEntry[] folder = [.. new[] { "MD5SUMS", "SHA512SUMS", "SHA256SUMS", "SHA256SUMS.gpg", "x.iso", "x.iso.sha256", "CHECKSUM" }.Select(n => new FolderEntry(n, new Uri("https://example.org/" + n), false))];
        Assert.Equal(["SHA256SUMS", "SHA512SUMS", "CHECKSUM", "MD5SUMS"], ChecksumList.In(folder).Select(e => e.Name));
        Assert.Equal("x.iso.sha256", ChecksumList.For("x.iso", folder.ToDictionary(e => e.Name))?.Name);
    }

    [Fact]
    public void Fedora_sample()
    {
        var files = PublisherLists.Fedora(LinuxSamples.Fedora);
        Assert.Equal(3, files.Count);
        Assert.Equal(("44", "Workstation", "amd64", A, 2_700_000_000L), (files[0].Version, files[0].Edition, files[0].Architecture, files[0].Checksum, files[0].Size));
        Assert.Equal("arm64", files[1].Architecture);
        Assert.Null(files[2].Checksum);
        Assert.Null(files[2].Size);
    }

    [Fact]
    public void Arch_sample()
    {
        var file = Assert.Single(PublisherLists.Arch(LinuxSamples.Arch, new Uri("https://geo.mirror.pkgbuild.com/")));
        Assert.Equal("https://geo.mirror.pkgbuild.com/iso/2026.12.01/archlinux-2026.12.01-x86_64.iso", file.Address.AbsoluteUri);
        Assert.Equal((A, new DateOnly(2026, 12, 1)), (file.Checksum, file.Date));
    }

    [Fact]
    public void Manjaro_and_pop_samples()
    {
        var files = PublisherLists.Manjaro(LinuxSamples.Manjaro);
        Assert.Equal(["plasma", "plasma minimal"], files.Select(f => f.Edition));
        Assert.EndsWith(".iso.sha512", files[0].ChecksumAddress!.AbsoluteUri, StringComparison.Ordinal);

        var pop = Assert.Single(PublisherLists.PopOs(LinuxSamples.PopOs));
        Assert.Equal(("24.04", 3_000_000_000L, A), (pop.Version, pop.Size, pop.Checksum));
    }

    [Fact]
    public void Alpine_sample()
    {
        var files = PublisherLists.Alpine(LinuxSamples.Alpine);
        Assert.Equal((A, 365953024L), files["alpine-standard-3.23.2-x86_64.iso"]);
        Assert.Equal(B, files["alpine-minirootfs-3.23.2-x86_64.tar.gz"].Checksum);
        Assert.Equal(2, files.Count);
    }

    [Fact]
    public void Real_page_of_nixos()
    {
        var files = PublisherLists.NixOs(Real("nixos-26.11.html"), new Uri("https://releases.nixos.org/nixos/26.11/x/"));
        Assert.NotEmpty(files);
        Assert.All(files, f => Assert.True(f.Size > 0 && f.Checksum!.Length == 64 && f.Date is not null));
        Assert.Contains(files, f => f.Name.EndsWith("x86_64-linux.iso", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("<html>")]
    [InlineData("{}")]
    public void Changed_format_is_said(string text) =>
        Assert.Equal(DownloadErrorKind.InvalidCatalog, Assert.Throws<DownloadException>(() => PublisherLists.Arch(text, new Uri("https://example.org/"))).Kind);
}
