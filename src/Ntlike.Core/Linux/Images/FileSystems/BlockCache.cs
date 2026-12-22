namespace Ntlike.Core.Linux.Images.FileSystems;

/// <summary>Derniers blocs décompressés, dans une limite de mémoire.</summary>
/// <param name="capacity">Octets gardés au plus.</param>
/// <param name="size">Taille d'un bloc.</param>
internal sealed class BlockCache<T>(long capacity, Func<T, int> size)
    where T : class
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(object Owner, long Position), LinkedListNode<Item>> _items = [];
    private readonly LinkedList<Item> _recent = [];
    private long _size;

    private sealed record Item((object Owner, long Position) Key, T Data);

    /// <summary>Bloc gardé, ou lu par <paramref name="read"/>. Deux fils peuvent lire le même bloc à la fois, sans autre conséquence.</summary>
    /// <param name="owner">Système de fichiers du bloc.</param>
    /// <param name="position">Position du bloc, unique pour ce système.</param>
    /// <param name="read">Lecture.</param>
    public T Get(object owner, long position, Func<long, T> read)
    {
        var key = (owner, position);
        lock (_lock)
        {
            if (_items.TryGetValue(key, out var known))
            {
                _recent.Remove(known);
                _recent.AddFirst(known);
                return known.Value.Data;
            }
        }

        var data = read(position);
        lock (_lock)
        {
            var node = new LinkedListNode<Item>(new Item(key, data));
            if (_items.TryAdd(key, node))
            {
                _recent.AddFirst(node);
                _size += size(data);
                while (_size > capacity && _recent.Last is { } oldest && _recent.Count > 1)
                {
                    _recent.Remove(oldest);
                    _items.Remove(oldest.Value.Key);
                    _size -= size(oldest.Value.Data);
                }
            }
        }

        return data;
    }
}
