namespace Ntlike.Core.Linux.Images.FileSystems;

/// <summary>Ouvre des couches d'après leur contenu, et non d'après leur nom.</summary>
internal static class LayerOpener
{
    /// <summary>Blocs décompressés gardés par racine.</summary>
    private const long CacheSize = 64 * 1024 * 1024;

    /// <summary>Système de fichiers enfermé dans un squashfs par les images live jusqu'à Fedora 41 et openSUSE.</summary>
    private static readonly string[] Nested = ["rootfs.img", "ext3fs.img"];

    /// <summary>Système que forment les couches, de la plus basse à la plus haute.</summary>
    /// <param name="layers">Couches.</param>
    /// <param name="open">Octets d'une couche ; fermés avec la racine.</param>
    /// <param name="owned">Autres ressources à fermer avec la racine.</param>
    public static LinuxRoot Open(IReadOnlyList<LinuxLayer> layers, Func<LinuxLayer, ImageSource> open, params IReadOnlyList<IDisposable> owned)
    {
        var blocks = new BlockCache<byte[]>(CacheSize, b => b.Length);
        var systems = new List<ImageFileSystem>();
        var sources = new List<IDisposable>();
        try
        {
            foreach (var layer in layers)
            {
                var source = open(layer);
                sources.Add(source);
                systems.Add(OpenSystem(source, blocks, sources));
            }

            return new LayeredRoot(systems, [.. sources.AsEnumerable().Reverse(), .. owned]);
        }
        catch
        {
            foreach (var item in systems.AsEnumerable<IDisposable>().Concat(sources.AsEnumerable().Reverse()).Concat(owned))
            {
                item.Dispose();
            }

            throw;
        }
    }

    /// <summary>Système de fichiers d'une couche ; <paramref name="owned"/> reçoit ce qu'il faudra fermer après lui.</summary>
    private static ImageFileSystem OpenSystem(ImageSource source, BlockCache<byte[]> blocks, List<IDisposable> owned)
    {
        ImageFileSystem system;
        if (Erofs.IsErofs(source))
        {
            system = new Erofs(source, blocks);
        }
        else if (SquashFsInfo.Read(source) is not null)
        {
            system = new SquashFs(source, blocks);
        }
        else if (Ext4.IsExt(source))
        {
            return new Ext4(source, blocks);
        }
        else
        {
            throw new NotSupportedException("Système de fichiers non pris en charge : squashfs, erofs et ext4 seulement.");
        }

        if (FindNested(system) is not { } image)
        {
            return system;
        }

        var nested = new StreamSource(system.OpenRead(image));
        owned.Add(system);
        owned.Add(nested);
        return OpenSystem(nested, blocks, owned);
    }

    /// <summary>Format d'une couche, lu dans son en-tête.</summary>
    public static LinuxLayerFormat FormatOf(ImageSource source)
    {
        if (Erofs.IsErofs(source))
        {
            return LinuxLayerFormat.Erofs;
        }

        try
        {
            if (SquashFsInfo.Read(source) is null)
            {
                return Ext4.IsExt(source) ? LinuxLayerFormat.FileSystem : LinuxLayerFormat.SquashFs;
            }

            using var system = new SquashFs(source, new BlockCache<byte[]>(CacheSize, b => b.Length));
            return FindNested(system) is null ? LinuxLayerFormat.SquashFs : LinuxLayerFormat.FileSystem;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            return LinuxLayerFormat.SquashFs;
        }
    }

    private static ImageNode? FindNested(ImageFileSystem system) =>
        system.List(system.Root).FirstOrDefault(n => n.Name == "LiveOS" && n.Type == LinuxEntryType.Directory) is { } folder
            ? system.List(folder).FirstOrDefault(n => n.Type == LinuxEntryType.File && Nested.Contains(n.Name, StringComparer.Ordinal))
            : null;

    /// <summary>Flux utilisé comme source ; une lecture à la fois.</summary>
    private sealed class StreamSource(Stream stream) : ImageSource
    {
        private readonly Lock _lock = new();

        public override long Length { get; } = stream.Length;

        public override void Read(long offset, Span<byte> buffer)
        {
            Check(offset, buffer.Length);
            lock (_lock)
            {
                stream.Position = offset;
                stream.ReadExactly(buffer);
            }
        }

        protected override void Dispose(bool disposing) => stream.Dispose();
    }
}
