using Ntlike.Core.Downloads;

namespace Ntlike.Core.Tests.Downloads;

public sealed class AtomicFileTests : IDisposable
{
    private readonly DownloadSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    [Fact]
    public async Task File_held_for_a_moment_is_written_all_the_same()
    {
        // Un dossier à la place du fichier refuse le remplacement sur tous les systèmes, comme un fichier tenu par un antivirus.
        var path = _sandbox.At("etat.json");
        Directory.CreateDirectory(path);

        // Un fil à part : ceux du groupe partagé peuvent manquer quand toute la suite tourne.
        var release = new Thread(() =>
        {
            Thread.Sleep(100);
            Directory.Delete(path);
        });
        release.Start();
        await Task.Run(() => AtomicFile.Write(path, [1, 2]));
        release.Join();
        Assert.Equal([1, 2], await File.ReadAllBytesAsync(path));
        Assert.Single(Directory.EnumerateFileSystemEntries(_sandbox.Folder));
    }

    [Fact]
    public void Refused_write_leaves_nothing()
    {
        var path = _sandbox.At("etat.json");
        Directory.CreateDirectory(path);
        Assert.ThrowsAny<Exception>(() => AtomicFile.Write(path, [1]));
        Assert.Single(Directory.EnumerateFileSystemEntries(_sandbox.Folder));
    }

    [Fact]
    public void Existing_file_is_not_created_again()
    {
        var path = _sandbox.At("a.json");
        Assert.True(AtomicFile.TryCreate(path, [1]));
        Assert.False(AtomicFile.TryCreate(path, [2]));
        Assert.Equal([1], File.ReadAllBytes(path));
        Assert.Single(Directory.EnumerateFileSystemEntries(_sandbox.Folder));
    }
}
