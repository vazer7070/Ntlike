using System.Text;
using Ntlike.Core.Linux.Images;

namespace Ntlike.Tests.Shared;

/// <summary>Système racine en mémoire : <c>new FakeLinuxRoot().File("/etc/hostname", "poste").Link("/bin", "usr/bin")</c>.</summary>
internal sealed class FakeLinuxRoot : LinuxRoot
{
    private readonly Dictionary<string, (LinuxEntry Entry, byte[] Content)> _items = new(StringComparer.Ordinal) { ["/"] = (new LinuxEntry("", LinuxEntryType.Directory, 0), []) };

    public bool Disposed { get; private set; }

    public FakeLinuxRoot File(string path, string content = "", int mode = 420 /* 0644 */) => File(path, Encoding.UTF8.GetBytes(content), mode);

    public FakeLinuxRoot File(string path, byte[] content, int mode = 420 /* 0644 */) =>
        Add(path, new LinuxEntry(Name(path), LinuxEntryType.File, content.Length) { Mode = mode }, content);

    public FakeLinuxRoot Directory(string path) => Add(path, new LinuxEntry(Name(path), LinuxEntryType.Directory, 0) { Mode = 493 /* 0755 */ }, []);

    public FakeLinuxRoot Link(string path, string target) => Add(path, new LinuxEntry(Name(path), LinuxEntryType.Link, 0) { LinkTarget = target }, []);

    /// <summary>Ajoute tout le contenu d'un autre système ; un fichier déjà présent est remplacé.</summary>
    public FakeLinuxRoot Include(FakeLinuxRoot other)
    {
        foreach (var (path, item) in other._items)
        {
            _items[path] = item;
        }

        return this;
    }

    protected override LinuxEntry? FindDirect(string path) => _items.TryGetValue(path, out var item) ? item.Entry : null;

    protected override IReadOnlyList<LinuxEntry> ListDirect(string directory)
    {
        var prefix = directory == "/" ? "/" : directory + "/";
        return _items
            .Where(i => i.Key.Length > prefix.Length && i.Key.StartsWith(prefix, StringComparison.Ordinal) && !i.Key[prefix.Length..].Contains('/', StringComparison.Ordinal))
            .Select(i => i.Value.Entry)
            .OrderBy(e => e.Name, StringComparer.Ordinal)
            .ToList();
    }

    protected override Stream OpenDirect(string path) => new MemoryStream(_items[path].Content, writable: false);

    protected override void Dispose(bool disposing) => Disposed = true;

    private FakeLinuxRoot Add(string path, LinuxEntry entry, byte[] content)
    {
        for (var parent = Parent(path); parent != "/" && !_items.ContainsKey(parent); parent = Parent(parent))
        {
            _items[parent] = (new LinuxEntry(Name(parent), LinuxEntryType.Directory, 0) { Mode = 493 /* 0755 */ }, []);
        }

        _items[path] = (entry, content);
        return this;
    }

    private static string Name(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static string Parent(string path) => path.LastIndexOf('/') is var i and > 0 ? path[..i] : "/";
}

/// <summary>Donne toujours le même système racine, quelle que soit la cible.</summary>
internal sealed class FakeLinuxRootReader(Func<LinuxTarget, ILinuxRoot?> root) : ILinuxRootReader
{
    /// <summary>Cibles ouvertes, dans l'ordre.</summary>
    public List<string> Opened { get; } = [];

    /// <summary>Remplace les systèmes donnés à la création.</summary>
    public Func<LinuxTarget, ILinuxRoot?> Root { get; set; } = root;

    public Task<ILinuxRoot?> OpenAsync(string imagePath, LinuxImageInfo image, LinuxTarget target, CancellationToken cancellationToken = default)
    {
        Opened.Add(target.Id);
        return Task.FromResult(Root(target));
    }
}
