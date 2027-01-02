using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Tests.Execution;

public sealed class PhysicalFileSystemTests : IDisposable
{
    private readonly TempDirectory _directory = new("ntlike-fs-");
    private readonly PhysicalFileSystem _files = new();

    public void Dispose() => _directory.Dispose();

    [Theory]
    [InlineData(TextFileEncoding.Utf8, new byte[] { 0xC3, 0xA9, 0x0D, 0x0A })]
    [InlineData(TextFileEncoding.Utf8Bom, new byte[] { 0xEF, 0xBB, 0xBF, 0xC3, 0xA9, 0x0D, 0x0A })]
    [InlineData(TextFileEncoding.Utf16LeBom, new byte[] { 0xFF, 0xFE, 0xE9, 0x00, 0x0D, 0x00, 0x0A, 0x00 })]
    public void Writes_the_exact_bytes_of_each_encoding_and_creates_parents(TextFileEncoding encoding, byte[] expected)
    {
        var path = Path.Combine(_directory.FullName, "a", "b", "fichier.txt");

        _files.WriteAllText(path, "é\r\n", encoding);

        Assert.Equal(expected, File.ReadAllBytes(path));
        Assert.Equal("é\r\n", _files.ReadAllText(path));
    }

    [Fact]
    public void Ascii_files_are_exact_and_reject_other_characters()
    {
        var path = Path.Combine(_directory.FullName, "script.cmd");
        _files.WriteAllText(path, "@echo off\r\n", TextFileEncoding.Ascii);
        Assert.Equal(Encoding.ASCII.GetBytes("@echo off\r\n"), File.ReadAllBytes(path));

        var invalid = Path.Combine(_directory.FullName, "invalide.cmd");
        var error = Assert.Throws<InvalidDataException>(() => _files.WriteAllText(invalid, "echo é", TextFileEncoding.Ascii));

        Assert.Contains("invalide.cmd", error.Message);
        Assert.False(File.Exists(invalid));
    }

    [Fact]
    public void Overwrites_read_only_files_without_changing_line_endings()
    {
        var path = Path.Combine(_directory.FullName, "lecture-seule.txt");
        File.WriteAllText(path, "ancien");
        File.SetAttributes(path, FileAttributes.ReadOnly);

        _files.WriteAllText(path, "a\nb\r\nc\r", TextFileEncoding.Utf8);

        Assert.Equal(Encoding.UTF8.GetBytes("a\nb\r\nc\r"), File.ReadAllBytes(path));
    }

    [Fact]
    public void Existence_checks_and_directory_creation()
    {
        var nested = Path.Combine(_directory.FullName, "x", "y", "z");

        _files.CreateDirectory(nested);
        _files.CreateDirectory(nested);

        Assert.True(_files.DirectoryExists(nested));
        Assert.False(_files.FileExists(nested));
        Assert.False(_files.DirectoryExists(Path.Combine(nested, "absent")));
        Assert.Throws<ArgumentException>(() => _files.CreateDirectory(" "));
    }

    [Fact]
    public void Copies_a_file_creating_parents_and_honouring_overwrite()
    {
        var source = Create("source.txt", "nouveau");
        var destination = Path.Combine(_directory.FullName, "cible", "sous", "copie.txt");

        _files.Copy(source, destination, recurse: true, overwrite: false);
        Assert.Equal("nouveau", File.ReadAllText(destination));

        var kept = Create("conservé.txt", "ancien");
        _files.Copy(source, kept, recurse: false, overwrite: false);
        Assert.Equal("ancien", File.ReadAllText(kept));

        File.SetAttributes(kept, FileAttributes.ReadOnly);
        _files.Copy(source, kept, recurse: false, overwrite: true);
        Assert.Equal("nouveau", File.ReadAllText(kept));
    }

    [Fact]
    public void Copying_a_file_onto_a_directory_or_from_a_missing_source_fails()
    {
        var source = Create("source.txt", "x");
        var directory = Directory.CreateDirectory(Path.Combine(_directory.FullName, "dossier")).FullName;

        var error = Assert.Throws<IOException>(() => _files.Copy(source, directory, recurse: false, overwrite: true));
        Assert.Contains("est un dossier", error.Message);

        var missing = Path.Combine(_directory.FullName, "absent");
        var notFound = Assert.Throws<FileNotFoundException>(() => _files.Copy(missing, directory, recurse: true, overwrite: true));
        Assert.Equal("Source introuvable : " + missing, notFound.Message);
    }

    [Fact]
    public void Copies_a_directory_recursively_or_only_its_files()
    {
        var source = Path.Combine(_directory.FullName, "source");
        Create(Path.Combine("source", "a.txt"), "a");
        Create(Path.Combine("source", "sous", "b.txt"), "b");
        Create(Path.Combine("source", "sous", "profond", "c.txt"), "c");
        Directory.CreateDirectory(Path.Combine(source, "vide"));

        var deep = Path.Combine(_directory.FullName, "profonde");
        var flat = Path.Combine(_directory.FullName, "plate");
        _files.Copy(source, deep, recurse: true, overwrite: true);
        _files.Copy(source, flat, recurse: false, overwrite: true);

        Assert.Equal(["a.txt", Path.Combine("sous", "b.txt"), Path.Combine("sous", "profond", "c.txt")], Relative(deep));
        Assert.True(Directory.Exists(Path.Combine(deep, "vide")));
        Assert.Equal(["a.txt"], Relative(flat));
    }

    [Fact]
    public void Copying_into_an_existing_directory_merges_and_keeps_files_unless_overwriting()
    {
        var source = Path.Combine(_directory.FullName, "source");
        Create(Path.Combine("source", "a.txt"), "nouveau");
        Create(Path.Combine("source", "b.txt"), "b");
        var destination = Path.Combine(_directory.FullName, "cible");
        var existing = Create(Path.Combine("cible", "a.txt"), "ancien");
        Create(Path.Combine("cible", "autre.txt"), "autre");

        _files.Copy(source, destination, recurse: true, overwrite: false);
        Assert.Equal("ancien", File.ReadAllText(existing));
        Assert.Equal(["a.txt", "autre.txt", "b.txt"], Relative(destination));

        File.SetAttributes(existing, FileAttributes.ReadOnly);
        _files.Copy(source, destination, recurse: true, overwrite: true);
        Assert.Equal("nouveau", File.ReadAllText(existing));
    }

    [Fact]
    public void Copying_a_directory_inside_itself_is_refused()
    {
        var source = Path.Combine(_directory.FullName, "source");
        Create(Path.Combine("source", "a.txt"), "a");

        Assert.Throws<IOException>(() => _files.Copy(source, Path.Combine(source, "copie"), recurse: true, overwrite: true));
        Assert.Throws<IOException>(() => _files.Copy(source, source + Path.DirectorySeparatorChar, recurse: true, overwrite: true));
        Assert.False(Directory.Exists(Path.Combine(source, "copie")));
    }

    /// <summary>Copie d'un disque entier (clé USB) : Windows refuse à tous la lecture de « System Volume Information ».</summary>
    [Fact]
    public void Copying_a_whole_drive_leaves_what_windows_keeps_at_its_root()
    {
        var source = Path.Combine(_directory.FullName, "disque");
        Create(Path.Combine("disque", "outils", "a.txt"), "a");
        Create(Path.Combine("disque", "System Volume Information", "tracking.log"), "x");
        Create(Path.Combine("disque", "$RECYCLE.BIN", "S-1-5-18", "desktop.ini"), "x");

        var destination = Path.Combine(_directory.FullName, "copie");
        _files.Copy(source, destination, recurse: true, overwrite: true);

        Assert.Equal([Path.Combine("outils", "a.txt")], Relative(destination));
        Assert.Equal(["outils"], Directory.EnumerateDirectories(destination).Select(Path.GetFileName));
    }

    [Fact]
    public void Directory_links_are_never_followed_when_copying_or_enumerating()
    {
        var outside = Path.Combine(_directory.FullName, "extérieur");
        Create(Path.Combine("extérieur", "secret.txt"), "hors source");
        var source = Path.Combine(_directory.FullName, "source");
        Create(Path.Combine("source", "a.txt"), "a");
        if (!TryCreateDirectoryLink(Path.Combine(source, "lien"), outside))
        {
            return;
        }

        var destination = Path.Combine(_directory.FullName, "copie");
        _files.Copy(source, destination, recurse: true, overwrite: true);

        Assert.Equal(["a.txt"], Relative(destination));
        Assert.Equal([Path.Combine(source, "a.txt")], _files.EnumerateFiles(source, "*", recurse: true));
    }

    /// <summary>L'image d'un partage de déploiement ne reste jamais à moitié remplacée.</summary>
    [Fact]
    public void A_copy_that_fails_leaves_the_replaced_files_in_place()
    {
        Create(Path.Combine("nouveau", "install.swm"), "nouveau 1");
        Create(Path.Combine("nouveau", "install2.swm"), "nouveau 2");
        Create(Path.Combine("partage", "install.swm"), "ancien 1");
        Create(Path.Combine("partage", "install2.swm"), "ancien 2");
        var (source, share) = (Path.Combine(_directory.FullName, "nouveau"), Path.Combine(_directory.FullName, "partage"));

        // La copie du deuxième morceau est impossible.
        var obstacle = Path.Combine(share, "install2.swm.ntlike-copie");
        Directory.CreateDirectory(obstacle);
        Assert.ThrowsAny<Exception>(() => _files.Copy(source, share, recurse: true, overwrite: true));
        Assert.Equal(("ancien 1", "ancien 2"), (File.ReadAllText(Path.Combine(share, "install.swm")), File.ReadAllText(Path.Combine(share, "install2.swm"))));
        Assert.ThrowsAny<Exception>(() => _files.Copy(Path.Combine(source, "install2.swm"), Path.Combine(share, "install2.swm"), recurse: false, overwrite: true));
        Assert.Equal("ancien 2", File.ReadAllText(Path.Combine(share, "install2.swm")));

        Directory.Delete(obstacle);
        File.SetAttributes(Path.Combine(share, "install.swm"), FileAttributes.ReadOnly);
        _files.Copy(source, share, recurse: true, overwrite: true);
        Assert.Equal(["install.swm", "install2.swm"], Relative(share));
        Assert.Equal(("nouveau 1", "nouveau 2"), (File.ReadAllText(Path.Combine(share, "install.swm")), File.ReadAllText(Path.Combine(share, "install2.swm"))));
    }

    [Fact]
    public void Deletes_files_and_read_only_trees()
    {
        var file = Create("fichier.txt", "x");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        _files.Delete(file, recurse: false);
        Assert.False(File.Exists(file));

        var tree = Path.Combine(_directory.FullName, "arbre");
        var nested = Create(Path.Combine("arbre", "sous", "protégé.txt"), "x");
        File.SetAttributes(nested, FileAttributes.ReadOnly);
        _files.Delete(tree, recurse: true);
        Assert.False(Directory.Exists(tree));
    }

    [Fact]
    public void Deleting_a_missing_path_is_not_an_error_but_a_non_empty_directory_needs_recursion()
    {
        _files.Delete(Path.Combine(_directory.FullName, "absent"), recurse: true);

        var directory = Path.Combine(_directory.FullName, "plein");
        Create(Path.Combine("plein", "a.txt"), "a");

        Assert.Throws<IOException>(() => _files.Delete(directory, recurse: false));
        Assert.True(Directory.Exists(directory));

        var empty = Directory.CreateDirectory(Path.Combine(_directory.FullName, "vide")).FullName;
        _files.Delete(empty, recurse: false);
        Assert.False(Directory.Exists(empty));
    }

    [Fact]
    public void Deleting_links_removes_the_links_and_keeps_their_targets()
    {
        var target = Path.Combine(_directory.FullName, "cible");
        var kept = Create(Path.Combine("cible", "garde.txt"), "x");
        var directoryLink = Path.Combine(_directory.FullName, "lien-dossier");
        if (!TryCreateDirectoryLink(directoryLink, target))
        {
            return;
        }

        var treeWithLink = Path.Combine(_directory.FullName, "arbre");
        Create(Path.Combine("arbre", "a.txt"), "a");
        TryCreateDirectoryLink(Path.Combine(treeWithLink, "lien"), target);

        _files.Delete(directoryLink, recurse: true);
        _files.Delete(treeWithLink, recurse: true);

        Assert.False(Directory.Exists(directoryLink));
        Assert.False(Directory.Exists(treeWithLink));
        Assert.True(File.Exists(kept));

        if (!OperatingSystem.IsWindows())
        {
            var fileLink = Path.Combine(_directory.FullName, "lien-fichier");
            File.CreateSymbolicLink(fileLink, kept);
            var broken = Path.Combine(_directory.FullName, "lien-cassé");
            File.CreateSymbolicLink(broken, Path.Combine(_directory.FullName, "inexistant"));

            _files.Delete(fileLink, recurse: false);
            _files.Delete(broken, recurse: false);

            Assert.False(File.Exists(fileLink) || new FileInfo(fileLink).LinkTarget is not null);
            Assert.Null(new FileInfo(broken).LinkTarget);
            Assert.True(File.Exists(kept));
        }
    }

    [Fact]
    public void Enumerates_files_with_case_insensitive_wildcards_sorted()
    {
        var root = _directory.FullName;
        Create("b.TXT", "b");
        Create("a.txt", "a");
        Create("notes", "sans extension");
        Create("image.wim", "w");
        Create(Path.Combine("sous", "c.txt"), "c");
        Create(Path.Combine("sous", "d1.log"), "d");

        Assert.Equal([P("a.txt"), P("b.TXT")], _files.EnumerateFiles(root, "*.txt", recurse: false));
        Assert.Equal([P("a.txt"), P("b.TXT"), P("sous", "c.txt")], _files.EnumerateFiles(root, "*.TXT", recurse: true));
        Assert.Equal([P("a.txt"), P("b.TXT"), P("image.wim"), P("notes")], _files.EnumerateFiles(root, "*.*", recurse: false));
        Assert.Equal([P("a.txt"), P("b.TXT"), P("image.wim"), P("notes")], _files.EnumerateFiles(root, string.Empty, recurse: false));
        Assert.Equal([P("sous", "d1.log")], _files.EnumerateFiles(root, "d?.log", recurse: true));
        Assert.Empty(_files.EnumerateFiles(Path.Combine(root, "absent"), "*", recurse: true));
    }

    private string Create(string relativePath, string content)
    {
        var path = Path.Combine(_directory.FullName, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private string P(params string[] parts) => Path.Combine([_directory.FullName, .. parts]);

    private static List<string> Relative(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(root, p))
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>Lien symbolique de dossier (peut exiger des droits sous Windows : le test s'arrête alors).</summary>
    private static bool TryCreateDirectoryLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}
