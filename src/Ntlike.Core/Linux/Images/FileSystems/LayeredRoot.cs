using System.Collections.Concurrent;

namespace Ntlike.Core.Linux.Images.FileSystems;

/// <summary>
/// Système racine fait de couches superposées, comme les montre overlayfs : un élément cache ceux du même nom dans les couches du
/// dessous, deux dossiers se complètent, un périphérique 0:0 retire, un dossier « opaque » repart de zéro.
/// </summary>
internal sealed class LayeredRoot : LinuxRoot
{
    /// <summary>Dossiers gardés ; au-delà, tout est relu à la demande.</summary>
    private const int MaxDirectories = 8192;

    /// <summary>Plus long chemin de Linux (<c>PATH_MAX</c>).</summary>
    private const int MaxPath = 4096;

    private readonly IReadOnlyList<ImageFileSystem> _layers;
    private readonly IReadOnlyList<IDisposable> _owned;
    private readonly ConcurrentDictionary<string, Folder> _folders = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(ImageFileSystem Layer, long Id), string> _places = [];
    private readonly LinuxEntry _root;

    /// <param name="layers">Couches, de la plus basse à la plus haute.</param>
    /// <param name="owned">Ressources à fermer avec la racine, dans cet ordre, après les couches.</param>
    public LayeredRoot(IReadOnlyList<ImageFileSystem> layers, params IReadOnlyList<IDisposable> owned)
    {
        (_layers, _owned) = (layers, owned);
        _root = layers[^1].Root.ToEntry();
    }

    protected override LinuxEntry? FindDirect(string path)
    {
        if (path == "/")
        {
            return _root;
        }

        return FindItem(path)?.Entry;
    }

    protected override IReadOnlyList<LinuxEntry> ListDirect(string directory) => Open(directory)?.Entries ?? [];

    protected override Stream OpenDirect(string path) => FindItem(path) is { } item
        ? item.Stack[0].Layer.OpenRead(item.Stack[0].Node)
        : throw new FileNotFoundException("Fichier absent de l'image.", path);

    protected override void Dispose(bool disposing)
    {
        foreach (var layer in _layers)
        {
            layer.Dispose();
        }

        foreach (var item in _owned)
        {
            item.Dispose();
        }
    }

    private Item? FindItem(string path)
    {
        var slash = path.LastIndexOf('/');
        return Open(slash == 0 ? "/" : path[..slash])?.Items.GetValueOrDefault(path[(slash + 1)..]);
    }

    private Folder? Open(string path)
    {
        if (_folders.TryGetValue(path, out var known))
        {
            return known;
        }

        List<Place> stack;
        if (path == "/")
        {
            stack = [.. _layers.Reverse().Select(l => new Place(l, l.Root))];
        }
        else if (path.Length <= MaxPath && FindItem(path) is { Entry.Type: LinuxEntryType.Directory } item)
        {
            stack = item.Stack;
        }
        else
        {
            return null;
        }

        foreach (var (layer, node) in stack)
        {
            // Un dossier à deux endroits serait sans fin.
            if (_places.GetOrAdd((layer, node.Id), path) != path)
            {
                throw ImageFileSystem.Damaged("dossier en boucle");
            }
        }

        var folder = Merge(stack);
        if (_folders.Count >= MaxDirectories)
        {
            _folders.Clear();
        }

        _folders[path] = folder;
        return folder;
    }

    private static Folder Merge(List<Place> stack)
    {
        var items = new Dictionary<string, Item>(StringComparer.Ordinal);
        for (var i = 0; i < stack.Count; i++)
        {
            var (layer, _) = stack[i];
            var isLast = i == stack.Count - 1;
            foreach (var node in layer.List(stack[i].Node))
            {
                if (node.Name.Length == 0 || node.Name is "." or ".." || node.Name.Contains('/'))
                {
                    throw ImageFileSystem.Damaged("nom impossible");
                }

                var isDirectory = node.Type == LinuxEntryType.Directory;
                if (!items.TryGetValue(node.Name, out var item))
                {
                    item = new Item(node.ToEntry()) { IsRemoved = node.IsWhiteout };
                    items.Add(node.Name, item);
                }
                else if (item.IsClosed || !isDirectory)
                {
                    item.IsClosed = true;
                    continue;
                }

                item.Stack.Add(new Place(layer, node));
                item.IsClosed = !isDirectory || isLast || node.IsOpaque;
            }
        }

        return new Folder(items.Values.Where(i => !i.IsRemoved).ToDictionary(i => i.Entry.Name, StringComparer.Ordinal));
    }

    private readonly record struct Place(ImageFileSystem Layer, ImageNode Node);

    /// <summary>Élément visible et, pour un dossier, ce qui le compose dans chaque couche, de la plus haute à la plus basse.</summary>
    private sealed class Item(LinuxEntry entry)
    {
        public LinuxEntry Entry { get; } = entry;

        public List<Place> Stack { get; } = new(1);

        public bool IsRemoved { get; init; }

        /// <summary>Les couches du dessous ne comptent plus.</summary>
        public bool IsClosed { get; set; }
    }

    private sealed class Folder(Dictionary<string, Item> items)
    {
        public Dictionary<string, Item> Items { get; } = items;

        public IReadOnlyList<LinuxEntry> Entries { get; } = items.Values.Select(i => i.Entry).OrderBy(e => e.Name, StringComparer.Ordinal).ToList();
    }
}
