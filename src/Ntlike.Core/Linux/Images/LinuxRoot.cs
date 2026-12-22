namespace Ntlike.Core.Linux.Images;

/// <summary>
/// Base des systèmes racine : suit les liens, à partir de la racine de l'image et jamais de celle de l'ordinateur. Une classe dérivée ne
/// sait que chercher, lister et lire à un chemin sans lien.
/// </summary>
public abstract class LinuxRoot : ILinuxRoot
{
    /// <summary>Limite du noyau (<c>MAXSYMLINKS</c>).</summary>
    private const int MaximumLinks = 40;

    public LinuxEntry? Find(string path, bool follow = true) => Resolve(path, follow) is { } real ? FindDirect(real) : null;

    public IReadOnlyList<LinuxEntry> List(string directory) =>
        Resolve(directory, true) is { } real && FindDirect(real) is { Type: LinuxEntryType.Directory } ? ListDirect(real) : [];

    public Stream OpenRead(string path) =>
        Resolve(path, true) is { } real && FindDirect(real) is { Type: LinuxEntryType.File } ? OpenDirect(real) : throw new FileNotFoundException("Fichier absent de l'image.", path);

    /// <summary>Élément à un chemin sans lien ; <c>/</c> est un dossier.</summary>
    protected abstract LinuxEntry? FindDirect(string path);

    /// <summary>Contenu d'un dossier, trié par nom.</summary>
    protected abstract IReadOnlyList<LinuxEntry> ListDirect(string directory);

    protected abstract Stream OpenDirect(string path);

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
    }

    /// <summary>Chemin sans lien ni « .. », ou null si un élément n'existe pas ou si les liens tournent en rond.</summary>
    private string? Resolve(string path, bool follow)
    {
        ArgumentNullException.ThrowIfNull(path);
        var pending = new Stack<string>(path.Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse());
        var current = new List<string>();
        var links = 0;
        while (pending.TryPop(out var name))
        {
            switch (name)
            {
                case ".":
                    continue;
                case "..":
                    if (current.Count > 0)
                    {
                        current.RemoveAt(current.Count - 1);
                    }

                    continue;
            }

            current.Add(name);
            if (FindDirect(Text(current)) is not { } entry)
            {
                return null;
            }

            if (entry.Type == LinuxEntryType.Link && (follow || pending.Count > 0))
            {
                if (++links > MaximumLinks || entry.LinkTarget is not { Length: > 0 } target)
                {
                    return null;
                }

                current.RemoveAt(current.Count - 1);
                if (target[0] == '/')
                {
                    current.Clear();
                }

                foreach (var part in target.Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse())
                {
                    pending.Push(part);
                }
            }
        }

        return Text(current);
    }

    private static string Text(List<string> parts) => "/" + string.Join('/', parts);
}

/// <summary>Système racine dans un dossier de l'ordinateur : image extraite, racine montée. Sous Linux seulement (liens, droits, casse).</summary>
/// <param name="directory">Dossier qui contient <c>etc</c>, <c>usr</c>…</param>
public sealed class LinuxDirectoryRoot(string directory) : LinuxRoot
{
    private readonly string _directory = Path.GetFullPath(directory);

    protected override LinuxEntry? FindDirect(string path)
    {
        var full = Full(path);
        var info = new FileInfo(full);
        FileSystemInfo item = info.Exists && !info.Attributes.HasFlag(FileAttributes.Directory) || info.LinkTarget is not null ? info : new DirectoryInfo(full);
        return item.Exists || item.LinkTarget is not null ? Entry(item) : null;
    }

    protected override IReadOnlyList<LinuxEntry> ListDirect(string directory) =>
        new DirectoryInfo(Full(directory)).EnumerateFileSystemInfos().Select(Entry).OrderBy(e => e.Name, StringComparer.Ordinal).ToList();

    protected override Stream OpenDirect(string path) => new FileStream(Full(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static LinuxEntry Entry(FileSystemInfo item)
    {
        var type = item.LinkTarget is not null ? LinuxEntryType.Link
            : item is DirectoryInfo || item.Attributes.HasFlag(FileAttributes.Directory) ? LinuxEntryType.Directory
            : item.Attributes.HasFlag(FileAttributes.Device) ? LinuxEntryType.Other
            : LinuxEntryType.File;
        return new LinuxEntry(item.Name, type, type == LinuxEntryType.File ? ((FileInfo)item).Length : 0)
        {
            Mode = OperatingSystem.IsWindows() || type == LinuxEntryType.Link ? 0 : (int)item.UnixFileMode,
            Modified = new DateTimeOffset(DateTime.SpecifyKind(item.LastWriteTimeUtc, DateTimeKind.Utc)),
            LinkTarget = item.LinkTarget,
        };
    }

    private string Full(string path) => path == "/" ? _directory : Path.Join(_directory, path);
}
