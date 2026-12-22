using System.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Inventory;

/// <summary>
/// Fichiers d'une image montée : chemins relatifs insensibles à la casse, chemins longs, liens jamais suivis (la cible d'une
/// jonction d'image, par exemple <c>C:\Users</c>, appartient à l'ordinateur de construction).
/// </summary>
/// <remarks>
/// Dans une image montée par DISM, presque tout porte l'attribut <c>ReparsePoint</c> (étiquette
/// <c>IO_REPARSE_TAG_WIM</c>) : seule une cible (<see cref="FileSystemInfo.LinkTarget"/>) désigne un lien.
/// </remarks>
internal sealed class ImageFileTree
{
    /// <summary>Taille maximale d'un fichier lu en entier (définition de tâche, manifeste, INF).</summary>
    private const long MaxContentSize = 32 * 1024 * 1024;

    private static readonly EnumerationOptions Everything = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
        MatchType = MatchType.Win32,
        MatchCasing = MatchCasing.CaseInsensitive,
    };

    private readonly string _root;

    public ImageFileTree(string imageRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imageRoot);
        _root = Path.GetFullPath(OperatingSystem.IsWindows() ? imageRoot : imageRoot.Replace('\\', '/'));
        if (!Directory.Exists(_root))
        {
            throw new DirectoryNotFoundException($"Dossier de montage introuvable : {imageRoot}");
        }
    }

    /// <summary>Chemin relatif normalisé (séparateur <c>\</c>) ; vide pour la racine.</summary>
    /// <exception cref="ArgumentException">Chemin absolu, ou qui remonte hors de l'image.</exception>
    public static string Normalize(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        var parts = relativePath.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToList();
        if (parts.Contains("..") || (parts.Count > 0 && parts[0].Contains(':')) || relativePath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Chemin relatif à la racine de l'image attendu : {relativePath}", nameof(relativePath));
        }

        return string.Join('\\', parts);
    }

    /// <summary>Fichier ou dossier réel ; null s'il est absent ou s'il faut traverser un lien pour l'atteindre.</summary>
    public FileSystemInfo? Find(string relativePath)
    {
        FileSystemInfo current = new DirectoryInfo(_root);
        var normalized = Normalize(relativePath);
        if (normalized.Length == 0)
        {
            return current;
        }

        foreach (var name in normalized.Split('\\'))
        {
            if (current is not DirectoryInfo directory || (current.FullName != _root && IsLink(current)) || Child(directory, name) is not { } child)
            {
                return null;
            }

            current = child;
        }

        return current;
    }

    public FileInfo? FindFile(string relativePath) => Find(relativePath) as FileInfo;

    public DirectoryInfo? FindDirectory(string relativePath) => Find(relativePath) as DirectoryInfo;

    /// <summary>Contenu d'un dossier ; vide pour un lien ou un dossier illisible.</summary>
    public IEnumerable<FileSystemInfo> Enumerate(DirectoryInfo directory, string pattern = "*")
    {
        if (directory.FullName != _root && IsLink(directory))
        {
            return [];
        }

        try
        {
            return directory.EnumerateFileSystemInfos(pattern, Everything);
        }
        catch (Exception ex) when (IsAccessFailure(ex))
        {
            return [];
        }
    }

    /// <summary>Jonction ou lien symbolique, même rompu.</summary>
    public static bool IsLink(FileSystemInfo entry)
    {
        if ((entry.Attributes & FileAttributes.ReparsePoint) == 0)
        {
            return false;
        }

        try
        {
            return entry.LinkTarget is not null;
        }
        catch (Exception ex) when (IsAccessFailure(ex))
        {
            return true;
        }
    }

    /// <summary>Taille d'un fichier ou de tout le contenu d'un dossier, liens et éléments illisibles exclus.</summary>
    public long Measure(FileSystemInfo entry, CancellationToken cancellationToken)
    {
        if (entry is FileInfo file)
        {
            return FileSize(file);
        }

        var total = 0L;
        var pending = new Stack<DirectoryInfo>();
        pending.Push((DirectoryInfo)entry);
        while (pending.TryPop(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                foreach (var child in Enumerate(directory))
                {
                    if (child is DirectoryInfo folder)
                    {
                        pending.Push(folder);
                    }
                    else
                    {
                        total += FileSize((FileInfo)child);
                    }
                }
            }
            catch (Exception ex) when (IsAccessFailure(ex))
            {
                // Dossier disparu ou illisible en cours de parcours.
            }
        }

        return total;
    }

    /// <summary>Contenu d'un fichier ; null s'il est absent, trop grand ou illisible.</summary>
    public byte[]? TryRead(string relativePath) => FindFile(relativePath) is { } file ? TryRead(file) : null;

    public static byte[]? TryRead(FileInfo file)
    {
        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxContentSize)
            {
                return null;
            }

            var content = new byte[stream.Length];
            stream.ReadExactly(content);
            return content;
        }
        catch (Exception ex) when (IsAccessFailure(ex))
        {
            return null;
        }
    }

    /// <summary>Chemin relatif d'un élément trouvé dans l'arborescence.</summary>
    public string RelativePath(FileSystemInfo entry) => Path.GetRelativePath(_root, entry.FullName).Replace(Path.DirectorySeparatorChar, WinPath.Separator);

    public static bool IsAccessFailure(Exception exception) => exception is IOException or UnauthorizedAccessException or SecurityException;

    /// <summary>Taille d'un fichier ; 0 pour un lien, dont la taille est nulle sous Windows.</summary>
    private static long FileSize(FileInfo file) =>
        !OperatingSystem.IsWindows() && file.LinkTarget is not null ? 0 : file.Length;

    private static FileSystemInfo? Child(DirectoryInfo directory, string name)
    {
        var path = Path.Combine(directory.FullName, name);
        if (Directory.Exists(path))
        {
            return new DirectoryInfo(path);
        }

        if (File.Exists(path))
        {
            return new FileInfo(path);
        }

        if (OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            return directory.EnumerateFileSystemInfos("*", Everything).FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (IsAccessFailure(ex))
        {
            return null;
        }
    }
}
