using Ntlike.Core.Linux.Media;

namespace Ntlike.Core.Tests.Linux.Media;

/// <summary>Retraits du support et lecture de son contenu.</summary>
public sealed class LinuxMediaContentsTests
{
    [Theory]
    [InlineData("/pool/restricted", "/pool/restricted/a.deb", true)]
    [InlineData("pool/restricted/", "/pool/restricted/a.deb", true)]
    [InlineData("/pool/restricted", "/pool/restricted2/a.deb", false)]
    [InlineData("/Pool", "/pool/a.deb", false)]
    [InlineData("/pool/*.deb", "/pool/main/a/a.deb", true)]
    [InlineData("*.deb", "/pool/main/a/a.deb", true)]
    [InlineData("/pic?", "/pics/debian.jpg", true)]
    [InlineData("/a.b", "/aXb", false)]
    public void A_line_covers_a_folder_and_a_wildcard_crosses_folders(string line, string path, bool expected) =>
        Assert.Equal(expected, new LinuxMediaRules([line]).IsRemoved(path));

    [Fact]
    public void A_kept_path_wins_wherever_it_stands()
    {
        var rules = new LinuxMediaRules(["!/pool/main/s", "/pool"]);

        Assert.False(rules.IsRemoved("/pool/main/s/shim/shim.deb"));
        Assert.True(rules.IsRemoved("/pool/main/g/grub.deb"));
    }

    [Fact]
    public void Removing_and_restoring_replace_the_lines_of_what_they_contain()
    {
        List<string> lines = ["/pool/main/a", "!/pool/main/b/c.deb", "/doc"];

        LinuxMediaRules.Remove(lines, "/pool/main");
        Assert.Equal(["/doc", "/pool/main"], lines);
        LinuxMediaRules.Restore(lines, "/pool/main");
        Assert.Equal(["/doc"], lines);
        LinuxMediaRules.Restore(lines, "/doc/install.txt");
        Assert.Equal(["/doc", "!/doc/install.txt"], lines);
        LinuxMediaRules.Remove(lines, "/doc/install.txt");
        Assert.Equal(["/doc"], lines);
    }

    [Fact]
    public void An_extracted_folder_is_read_like_its_image()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-support-");
        try
        {
            File.WriteAllText(Path.Combine(folder.CreateSubdirectory("casper").FullName, "filesystem.size"), "12");
            folder.CreateSubdirectory(".disk");

            Assert.Equal([new("/.disk", true, 0), new("/casper", true, 0), new("/casper/filesystem.size", false, 2)], LinuxMediaContents.Read(folder.FullName));
            Assert.Empty(LinuxMediaContents.Read(Path.Combine(folder.FullName, "casper", "filesystem.size")));
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
