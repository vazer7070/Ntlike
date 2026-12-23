using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Utilities;

public sealed class FileTreeTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Delete_AlsoRemovesReadOnlyFiles()
    {
        var folder = _temp.Combine("pilotes");
        var file = Path.Combine(folder, "x64", "carte.sys");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "pilote");
        File.SetAttributes(file, FileAttributes.ReadOnly);

        FileTree.Delete(folder);
        FileTree.Delete(folder);

        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task Folder_whose_name_is_taken_for_a_moment_is_renamed_all_the_same()
    {
        var (work, folder) = (_temp.Combine("travail"), _temp.Combine("pilotes"));
        Directory.CreateDirectory(work);
        await File.WriteAllTextAsync(Path.Combine(work, "carte.inf"), "pilote");
        Directory.CreateDirectory(folder);

        await MeanwhileAsync(() => FileTree.Move(work, folder), () => Directory.Delete(folder));

        Assert.True(File.Exists(Path.Combine(folder, "carte.inf")));
        Assert.False(Directory.Exists(work));
    }

    [WindowsFact]
    public async Task Folder_holding_an_open_file_is_renamed_once_it_is_closed()
    {
        var (work, folder) = (_temp.Combine("travail"), _temp.Combine("pilotes"));
        Directory.CreateDirectory(work);
        var file = Path.Combine(work, "carte.sys");
        await File.WriteAllTextAsync(file, "pilote");

        var antivirus = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        await MeanwhileAsync(() => FileTree.Move(work, folder), antivirus.Dispose);

        Assert.Equal("pilote", await File.ReadAllTextAsync(Path.Combine(folder, "carte.sys")));
        Assert.False(Directory.Exists(work));
    }

    /// <summary>L'obstacle est levé par un fil à part : ceux du groupe partagé peuvent manquer quand toute la suite tourne.</summary>
    private static async Task MeanwhileAsync(Action action, Action release)
    {
        var thread = new Thread(() =>
        {
            Thread.Sleep(200);
            release();
        });
        thread.Start();
        await Task.Run(action);
        thread.Join();
    }
}
