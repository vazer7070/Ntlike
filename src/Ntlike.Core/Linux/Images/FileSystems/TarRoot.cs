using System.Buffers;
using System.IO.Compression;
using Ntlike.Core.Linux.Images.Compression;
using ZstdSharp;

namespace Ntlike.Core.Linux.Images.FileSystems;

/// <summary>Archive tar d'un système racine (<c>.tar</c>, <c>.tar.gz</c>, <c>.tar.xz</c>, <c>.tar.zst</c>, <c>.wsl</c>).</summary>
/// <remarks>Une archive compressée est d'abord dépliée dans un fichier temporaire : on ne peut pas s'y déplacer autrement.</remarks>
internal sealed class TarRoot : LinuxRoot
{
    /// <summary>Un système complet a moins d'un million d'éléments.</summary>
    private const int MaxEntries = 8_000_000;

    private readonly Stream _tar;
    private readonly SourceLock _lock = new();
    private readonly Dictionary<string, Item> _items = new(StringComparer.Ordinal) { ["/"] = new Item(Folder("/")) };

    private TarRoot(Stream tar, CancellationToken cancellationToken)
    {
        _tar = tar;
        Index(cancellationToken);
    }

    /// <param name="path">Archive.</param>
    /// <param name="progress">Avancement, de 0 à 1.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static TarRoot Open(string path, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 128 * 1024);
        try
        {
            if (Decompress(file) is not { } content)
            {
                return new TarRoot(file, cancellationToken);
            }

            var raw = new FileStream(
                Path.Combine(Path.GetTempPath(), "ntlike-" + Path.GetRandomFileName()), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 128 * 1024, FileOptions.DeleteOnClose);
            try
            {
                using (content)
                {
                    Copy(content, raw, file, progress, cancellationToken);
                }

                raw.Position = 0;
                return new TarRoot(raw, cancellationToken);
            }
            catch
            {
                raw.Dispose();
                throw;
            }
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>Contenu déplié d'un fichier compressé, ou null s'il ne l'est pas. Ferme le fichier avec lui.</summary>
    /// <exception cref="NotSupportedException">Compression que NTLike ne lit pas.</exception>
    public static Stream? Decompress(Stream file)
    {
        Span<byte> head = stackalloc byte[6];
        head = head[..file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false)];
        file.Position = 0;
        return head switch
        {
            [0x1F, 0x8B, ..] => new GZipStream(file, CompressionMode.Decompress),
            [0xFD, (byte)'7', (byte)'z', (byte)'X', (byte)'Z', 0] => new XzStream(file),
            [0x28, 0xB5, 0x2F, 0xFD, ..] => new DecompressionStream(file, leaveOpen: false),
            [(byte)'B', (byte)'Z', (byte)'h', ..] => throw new NotSupportedException("Archive bzip2 non prise en charge : gzip, xz et zstd seulement."),
            _ => null,
        };
    }

    /// <summary>Chemin d'une entrée, absolu et sans « . » ; null si elle sort de l'archive.</summary>
    public static string? Normalize(string name)
    {
        var parts = name.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToList();
        return parts.Contains("..") ? null : "/" + string.Join('/', parts);
    }

    protected override LinuxEntry? FindDirect(string path) => _items.GetValueOrDefault(path)?.Entry;

    protected override IReadOnlyList<LinuxEntry> ListDirect(string directory) => _items.GetValueOrDefault(directory)?.Sorted() ?? [];

    protected override Stream OpenDirect(string path) =>
        _items.GetValueOrDefault(path) is { } item
            ? new PartStream(_tar, _lock, item.Parts ?? [new TarPart(0, item.Entry.Size, item.Offset)], item.Entry.Size)
            : throw new FileNotFoundException("Fichier absent de l'image.", path);

    protected override void Dispose(bool disposing) => _tar.Dispose();

    private static void Copy(Stream content, Stream raw, Stream file, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(1024 * 1024);
        try
        {
            for (int count; (count = content.Read(buffer)) > 0;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                raw.Write(buffer, 0, count);
                progress?.Report((double)file.Position / Math.Max(1, file.Length));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private void Index(CancellationToken cancellationToken)
    {
        var scanner = new TarScanner(_tar);
        while (scanner.Next() is { } entry)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Normalize(entry.Name) is not { } path || _items.Count > MaxEntries)
            {
                continue;
            }

            LinuxEntryType? type = entry.Type switch
            {
                '0' => LinuxEntryType.File,
                '5' => LinuxEntryType.Directory,
                '2' => LinuxEntryType.Link,
                '3' or '4' or '6' => LinuxEntryType.Other,
                _ => null,
            };
            if (entry.Type == '1')
            {
                // Même contenu et mêmes droits que l'élément déjà lu.
                if (Normalize(entry.LinkName) is { } original && _items.GetValueOrDefault(original) is { Entry.Type: not LinuxEntryType.Directory } known)
                {
                    Add(path, new Item(known.Entry with { Name = NameOf(path) }) { Offset = known.Offset, Parts = known.Parts });
                }
            }
            else if (type is { } kind)
            {
                Add(path, new Item(new LinuxEntry(NameOf(path), kind, kind == LinuxEntryType.File ? entry.Size : 0)
                {
                    Mode = entry.Mode,
                    Owner = entry.Owner,
                    Group = entry.Group,
                    Modified = entry.Modified,
                    LinkTarget = kind == LinuxEntryType.Link ? entry.LinkName : null,
                })
                { Offset = entry.Offset, Parts = entry.Parts });
            }
        }
    }

    private void Add(string path, Item item)
    {
        if (path == "/")
        {
            _items["/"].Entry = item.Entry with { Name = "/" };
            return;
        }

        if (_items.GetValueOrDefault(path) is { } known)
        {
            // Une entrée répétée remplace la précédente ; un dossier garde son contenu.
            if (known.Entry.Type == LinuxEntryType.Directory && item.Entry.Type == LinuxEntryType.Directory)
            {
                known.Entry = item.Entry;
                return;
            }

            Remove(path, known);
        }

        _items[path] = item;
        var slash = path.LastIndexOf('/');
        var parent = slash == 0 ? "/" : path[..slash];
        if (_items.GetValueOrDefault(parent) is not { Entry.Type: LinuxEntryType.Directory })
        {
            Add(parent, new Item(Folder(NameOf(parent))));
        }

        _items[parent].Children[item.Entry.Name] = item;
    }

    private void Remove(string path, Item item)
    {
        foreach (var (name, child) in item.Children)
        {
            Remove(path + "/" + name, child);
        }

        _items.Remove(path);
    }

    private static string NameOf(string path) => path == "/" ? path : path[(path.LastIndexOf('/') + 1)..];

    private static LinuxEntry Folder(string name) => new(name, LinuxEntryType.Directory, 0) { Mode = 0x1ED };

    private sealed class Item(LinuxEntry entry)
    {
        private IReadOnlyList<LinuxEntry>? _sorted;

        public LinuxEntry Entry { get; set; } = entry;

        public long Offset { get; init; }

        /// <summary>Morceaux d'un fichier creux ; null si le contenu est entier.</summary>
        public TarPart[]? Parts { get; init; }

        public Dictionary<string, Item> Children { get; } = new(0, StringComparer.Ordinal);

        public IReadOnlyList<LinuxEntry> Sorted() => _sorted ??= Children.Values.Select(c => c.Entry).OrderBy(e => e.Name, StringComparer.Ordinal).ToList();
    }

    private sealed class SourceLock;

    /// <summary>Contenu d'un fichier ; ce qui n'est dans aucun morceau vaut zéro.</summary>
    private sealed class PartStream(Stream tar, SourceLock gate, TarPart[] parts, long length) : ReadOnlySeekableStream
    {
        public override long Length => length;

        protected override int ReadAt(long position, Span<byte> buffer)
        {
            // Premier morceau qui finit après la position.
            var (low, high) = (0, parts.Length);
            while (low < high)
            {
                var middle = (low + high) / 2;
                (low, high) = parts[middle].Start + parts[middle].Length > position ? (low, middle) : (middle + 1, high);
            }

            var hole = (low == parts.Length ? length : parts[low].Start) - position;
            if (hole > 0)
            {
                buffer = buffer[..(int)Math.Min(buffer.Length, hole)];
                buffer.Clear();
                return buffer.Length;
            }

            var part = parts[low];
            lock (gate)
            {
                tar.Position = part.Offset + position - part.Start;
                return tar.Read(buffer[..(int)Math.Min(buffer.Length, part.Start + part.Length - position)]) is > 0 and var count ? count : throw ImageSource.Truncated();
            }
        }
    }
}
