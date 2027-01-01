using Ntlike.Core.Utilities;

namespace Ntlike.Platform.Windows.Mounts;

/// <summary>Fichiers d'une image montée, dans l'ordre où un programme a le plus de chances d'en tenir un.</summary>
internal static class MountFiles
{
    /// <summary>Ruches et journaux : ce qu'un outil de maintenance laisse ouvert.</summary>
    private static readonly string[] First =
    [
        .. new[] { "SOFTWARE", "SYSTEM", "DEFAULT", "SAM", "SECURITY", "COMPONENTS", "DRIVERS", "ELAM", "BBI", "BCD-Template" }
            .SelectMany(hive => new[] { "", ".LOG1", ".LOG2" }.Select(log => @"Windows\System32\config\" + hive + log)),
        @"Users\Default\NTUSER.DAT",
        @"Users\Default\AppData\Local\Microsoft\Windows\UsrClass.dat",
        @"Windows\Logs\CBS\CBS.log",
        @"Windows\Logs\DISM\dism.log",
        @"Windows\INF\setupapi.offline.log",
        @"Windows\INF\setupapi.dev.log",
    ];

    /// <summary>Dossiers lus en dernier : des dizaines de milliers de fichiers que personne n'ouvre à la main.</summary>
    private static readonly string[] Last = ["WinSxS", "servicing", "DriverStore", "assembly"];

    /// <summary>Ruches et journaux présents.</summary>
    public static IEnumerable<string> MostLikely(string mount) =>
        First.Select(path => Path.Combine(mount, path.Replace('\\', Path.DirectorySeparatorChar))).Where(File.Exists);

    /// <summary>Tous les fichiers, du dossier le moins profond au plus profond, sans suivre les liens.</summary>
    public static IEnumerable<string> All(string mount)
    {
        var folders = new Queue<string>([mount]);
        var later = new Queue<string>();
        while (folders.TryDequeue(out var folder) || later.TryDequeue(out folder))
        {
            foreach (var entry in Entries(folder))
            {
                if (entry is not DirectoryInfo directory)
                {
                    yield return entry.FullName;
                }
                else if (!FileTree.IsLink(directory))
                {
                    (Last.Contains(directory.Name, StringComparer.OrdinalIgnoreCase) ? later : folders).Enqueue(directory.FullName);
                }
            }
        }
    }

    private static List<FileSystemInfo> Entries(string folder)
    {
        try
        {
            return [.. new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 })];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
