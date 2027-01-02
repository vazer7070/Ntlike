using Ntlike.Core.Files;
using Ntlike.Core.Media;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Platform;

namespace Ntlike.Core.Tests.Files;

/// <summary>Scripts joués avant la copie de fichiers dans une image.</summary>
public sealed class FileScriptTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ntlike-copies-").FullName;

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_root, recursive: true);
    }

    /// <summary>Seuls les fichiers que la copie remplacera deviennent modifiables.</summary>
    [PowerShellFact]
    public void OnlyTheFilesThatTheCopyReplaces_BecomeWritable()
    {
        foreach (var file in new[] { "a.txt", "sous/b.txt", "neuf/c.txt", "$RECYCLE.BIN/d.txt", "System Volume Information/e.txt" })
        {
            Write("disque/" + file);
        }

        foreach (var file in new[] { "a.txt", "sous/b.txt", "sous/autre.txt", "$RECYCLE.BIN/d.txt" })
        {
            Protect(Write("image/" + file));
        }

        Protect(Write("image/seul.txt"));
        var script = ImageScripts.Build(
            FilesPlanner.AllowOverwriteTemplate,
            ("NtlCopies", new[]
            {
                new PsObject(("Source", PathOf("disque")), ("Destination", PathOf("image"))),
                new PsObject(("Source", PathOf("disque/absent")), ("Destination", PathOf("image/seul.txt"))),
            }));

        var run = PwshRunner.Run(script);

        Assert.True(run.Succeeded, run.Output);
        Assert.Equal(
            ["$RECYCLE.BIN/d.txt", "sous/autre.txt"],
            Directory.EnumerateFiles(PathOf("image"), "*", SearchOption.AllDirectories)
                .Where(f => File.GetAttributes(f).HasFlag(FileAttributes.ReadOnly))
                .Select(f => Path.GetRelativePath(PathOf("image"), f).Replace('\\', '/'))
                .Order(StringComparer.Ordinal));
    }

    /// <summary>Dossier qui contient « $OEM$ », ou ce dossier lui-même.</summary>
    [WindowsTheory]
    [InlineData("oem")]
    [InlineData("oem/$OEM$")]
    public void TheOemFolder_IsMergedIntoTheImage(string source)
    {
        Write("oem/$OEM$/$1/Outils/a.txt");
        Write("oem/$OEM$/$$/System32/b.txt");
        Write("oem/$OEM$/Autre/c.txt");
        Protect(Write("image/Windows/System32/b.txt", "ancien"));

        var run = PwshRunner.Run(FilesPlanner.BuildMergeOemFolderScript(PathOf(source), PathOf("image")));

        Assert.True(run.Succeeded, run.Output);
        Assert.Equal("x", File.ReadAllText(PathOf("image/Windows/System32/b.txt")));
        Assert.Equal(
            ["Outils/a.txt", "Windows/System32/b.txt"],
            Directory.EnumerateFiles(PathOf("image"), "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(PathOf("image"), f).Replace('\\', '/'))
                .Order(StringComparer.Ordinal));
    }

    private string PathOf(string relative) => Path.Combine([_root, .. relative.Split('/')]);

    private string Write(string relative, string text = "x")
    {
        var path = PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static void Protect(string path) => File.SetAttributes(path, FileAttributes.ReadOnly);
}
