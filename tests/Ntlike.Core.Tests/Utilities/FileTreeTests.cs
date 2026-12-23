using Ntlike.Core.Tests.Execution;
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
}
