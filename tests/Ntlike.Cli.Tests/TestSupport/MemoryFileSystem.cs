using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Cli.Tests.TestSupport;

/// <summary>Système de fichiers en mémoire (chemins Windows, casse ignorée) : l'exécuteur ne touche jamais le disque.</summary>
internal sealed class MemoryFileSystem : IFileSystem
{
    public Dictionary<string, string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> Directories { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>État des fichiers et dossiers dont un test a besoin ; les autres n'en ont pas.</summary>
    public Dictionary<string, FileStamp> Stamps { get; } = new(StringComparer.OrdinalIgnoreCase);

    public FileStamp? GetStamp(string path) => Stamps.TryGetValue(Key(path), out var stamp) ? stamp : null;

    /// <summary>Une autre exécution est en cours.</summary>
    public bool Locked { get; set; }

    public IDisposable? TryLock(string path) => Locked ? null : new Released();

    private sealed class Released : IDisposable
    {
        public void Dispose()
        {
        }
    }

    public MemoryFileSystem Add(string path, string content = "")
    {
        var key = Key(path);
        Files[key] = content;
        AddParents(key);
        return this;
    }

    public bool FileExists(string path) => Files.ContainsKey(Key(path));

    public bool DirectoryExists(string path) => Directories.Contains(Key(path));

    public void CreateDirectory(string path)
    {
        Directories.Add(Key(path));
        AddParents(Key(path));
    }

    public void WriteAllText(string path, string content, TextFileEncoding encoding) => Add(path, content);

    public string ReadAllText(string path) => Files.TryGetValue(Key(path), out var text) ? text : throw new FileNotFoundException(path);

    public void Copy(string source, string destination, bool recurse, bool overwrite)
    {
        var from = Key(source);
        if (Files.TryGetValue(from, out var content))
        {
            Add(destination, content);
            return;
        }

        if (!Directories.Contains(from))
        {
            throw new FileNotFoundException(source);
        }

        CreateDirectory(destination);
        foreach (var file in Files.Keys.Where(f => IsChild(f, from, recurse)).ToList())
        {
            Add(Key(destination) + file[from.Length..], Files[file]);
        }
    }

    public void Delete(string path, bool recurse)
    {
        var key = Key(path);
        Files.Remove(key);
        foreach (var file in Files.Keys.Where(f => IsChild(f, key, recurse: true)).ToList())
        {
            Files.Remove(file);
        }

        Directories.RemoveWhere(d => d.Equals(key, StringComparison.OrdinalIgnoreCase) || IsChild(d, key, recurse: true));
    }

    public IEnumerable<string> EnumerateFiles(string directory, string searchPattern, bool recurse) => Files.Keys
        .Where(f => IsChild(f, Key(directory), recurse) && Wildcard.IsMatch(WinPath.GetFileName(f), searchPattern is "" or "*.*" ? "*" : searchPattern))
        .Order(StringComparer.OrdinalIgnoreCase)
        .ToList();

    private static string Key(string path) => WinPath.TrimTrailingSeparator(WinPath.Normalize(path));

    private static bool IsChild(string path, string directory, bool recurse)
    {
        var prefix = directory.TrimEnd('\\') + "\\";
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && (recurse || !path[prefix.Length..].Contains('\\'));
    }

    private void AddParents(string key)
    {
        for (var parent = WinPath.GetDirectoryName(key); !string.IsNullOrEmpty(parent); parent = WinPath.GetDirectoryName(parent))
        {
            if (!Directories.Add(WinPath.TrimTrailingSeparator(parent)))
            {
                break;
            }
        }
    }
}
