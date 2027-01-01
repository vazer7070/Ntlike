using System.Diagnostics;
using Ntlike.Platform.Windows.Mounts;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Platform;

/// <summary>Recherche réelle des programmes qui tiennent un dossier, et ordre de lecture de ses fichiers.</summary>
public sealed class WindowsMountHoldersTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ntlike-montage-").FullName;

    public void Dispose() => TestFolder.Delete(_folder);

    private string File(params string[] parts)
    {
        var path = Path.Combine([_folder, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, "x");
        return path;
    }

    [Fact]
    public void Files_HivesFirstAndTheComponentStoreLast()
    {
        var store = File("Windows", "WinSxS", "a.dll");
        var hosts = File("Windows", "System32", "drivers", "etc", "hosts");
        var hive = File("Windows", "System32", "config", "SOFTWARE");
        var root = File("note.txt");

        Assert.Equal([hive], MountFiles.MostLikely(_folder));
        Assert.Equal([root, hive, hosts, store], MountFiles.All(_folder));
    }

    [NonWindowsFact]
    public async Task ElsewhereThanOnWindows_NothingIsFound() =>
        Assert.Empty(await new WindowsMountHolders().FindAsync(_folder, TimeSpan.FromSeconds(5)));

    [WindowsFact]
    public async Task Windows_NamesAProgramByItsOpenFileAndAConsoleByItsFolder()
    {
        var path = File("Windows", "System32", "drivers", "etc", "hosts");
        var inside = Path.Combine(_folder, "Windows");
        using var open = System.IO.File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var console = Process.Start(new ProcessStartInfo("cmd.exe", "/k echo pret") { WorkingDirectory = inside, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true })!;
        try
        {
            await console.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));

            var found = await new WindowsMountHolders().FindAsync(_folder, TimeSpan.FromSeconds(30));

            Assert.Contains(found, h => h.ProcessId == Environment.ProcessId);
            Assert.Contains(found, h => h.ProcessId == console.Id && h.Name.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            console.Kill();
            await console.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        }
    }
}
