using System.Buffers.Binary;
using System.Text;
using Ntlike.Core.Linux.Images.Disks;
using Ntlike.Core.Linux.Images.FileSystems;

namespace Ntlike.Core.Linux.Images;

/// <summary>Noms utilisés pour lire l'arborescence.</summary>
public enum IsoNaming
{
    /// <summary>Noms ISO 9660 seuls (majuscules, « ;1 » retiré).</summary>
    Plain,

    /// <summary>Extension Joliet (UCS-2).</summary>
    Joliet,

    /// <summary>Extension Rock Ridge : noms, droits et liens symboliques d'origine.</summary>
    RockRidge,
}

/// <summary>Nature d'un élément.</summary>
public enum IsoEntryKind
{
    File,
    Directory,
    SymbolicLink,
    Other,
}

/// <summary>Élément de l'image. <see cref="Path"/> commence par « / ».</summary>
public sealed record IsoEntry
{
    public required string Path { get; init; }

    public required IsoEntryKind Kind { get; init; }

    /// <summary>Taille des données, tous morceaux compris ; 0 pour un dossier ou un lien.</summary>
    public long Size { get; init; }

    /// <summary>Droits et type POSIX (Rock Ridge), sinon null.</summary>
    public uint? Mode { get; init; }

    public string? LinkTarget { get; init; }

    public DateTimeOffset? Modified { get; init; }

    /// <summary>Morceaux du fichier : position et longueur en octets dans l'image (utile à <c>unsquashfs -o</c> ou à <c>losetup --offset</c>).</summary>
    public IReadOnlyList<(long Offset, long Length)> Extents { get; init; } = [];

    /// <summary>Fichier compressé par zisofs, que NTLike ne lit pas.</summary>
    public bool IsCompressed { get; init; }

    public string Name => Path[(Path.LastIndexOf('/') + 1)..];
}

/// <summary>Image d'amorçage du catalogue El Torito.</summary>
/// <param name="Platform">0 : BIOS ; 0xEF : UEFI.</param>
public sealed record IsoBootImage(byte Platform, bool Bootable, long Offset, int LoadSectors);

/// <summary>
/// Lecture d'une image ISO 9660 (Rock Ridge, Joliet, fichiers en plusieurs morceaux, El Torito) sans montage, sans outil et sans droits.
/// </summary>
/// <remarks>Le contenu vient d'un fichier non fiable : positions, longueurs, profondeur et boucles sont contrôlées.</remarks>
public sealed class Iso9660Image : IDisposable
{
    private const int Sector = 2048;
    private const int MaxDirectorySize = 64 * 1024 * 1024;
    private const int MaxDepth = 128;
    private const int MaxLinks = 40;

    private readonly ImageSource _source;
    private readonly bool _leaveOpen;
    private readonly DirectoryRef _root;
    private readonly int _susSkip;
    private readonly int _blockSize;

    private Iso9660Image(ImageSource source, bool leaveOpen)
    {
        _source = source;
        _leaveOpen = leaveOpen;

        byte[]? primary = null, joliet = null;
        for (var sector = 16; sector < 16 + 64 && (sector + 1L) * Sector <= source.Length; sector++)
        {
            var d = ReadBytes((long)sector * Sector, Sector);
            if (!d.AsSpan(1, 5).SequenceEqual("CD001"u8))
            {
                break;
            }

            switch (d[0])
            {
                case 1:
                    primary ??= d;
                    break;
                case 2 when d[88] == '%' && d[89] == '/' && d[90] is (byte)'@' or (byte)'C' or (byte)'E':
                    joliet ??= d;
                    break;
                case 255:
                    sector = int.MaxValue - 1;
                    break;
            }
        }

        if (primary is null)
        {
            throw new InvalidDataException("Ce fichier n'est pas une image ISO 9660.");
        }

        _blockSize = BinaryPrimitives.ReadUInt16LittleEndian(primary.AsSpan(128));
        if (_blockSize is not (512 or 1024 or 2048))
        {
            throw new InvalidDataException("Taille de bloc ISO 9660 inconnue.");
        }

        VolumeId = Text(primary, 40, 32);
        SystemId = Text(primary, 8, 32);
        PublisherId = Text(primary, 318, 128);
        PreparerId = Text(primary, 446, 128);
        ApplicationId = Text(primary, 574, 128);
        ApplicationUse = primary[883..1395];
        Created = LongDate(primary.AsSpan(813, 17));
        Modified = LongDate(primary.AsSpan(830, 17));
        VolumeSize = (long)BinaryPrimitives.ReadUInt32LittleEndian(primary.AsSpan(80)) * _blockSize;
        IsTruncated = VolumeSize > source.Length;
        _root = RootOf(primary);

        // Rock Ridge s'annonce dans le premier enregistrement (« . ») de la racine : entrée SP, puis PX, NM…
        var self = ReadRecord(ReadBytes(_root.Offset, Sector), 0) ?? throw new InvalidDataException("Racine ISO 9660 illisible.");
        var sus = self.SystemUse;
        if (sus.Length >= 7 && sus.Span[0] == 'S' && sus.Span[1] == 'P' && sus.Span[4] == 0xBE && sus.Span[5] == 0xEF)
        {
            _susSkip = sus.Span[6];
            Naming = ReadSystemUse(sus).HasRockRidge ? IsoNaming.RockRidge : IsoNaming.Plain;
        }

        if (Naming != IsoNaming.RockRidge && joliet is not null)
        {
            Naming = IsoNaming.Joliet;
            _root = RootOf(joliet);
        }

        BootImages = BootImagesOf(source);
    }

    public string VolumeId { get; }

    public string SystemId { get; }

    public string PublisherId { get; }

    public string PreparerId { get; }

    public string ApplicationId { get; }

    /// <summary>Zone libre du descripteur (512 octets) : c'est là que <c>implantisomd5</c> écrit sa somme.</summary>
    public byte[] ApplicationUse { get; }

    public DateTimeOffset? Created { get; }

    /// <summary>Date de modification : c'est l'UUID que Linux montre pour l'image (AAAA-MM-JJ-HH-MM-SS-CC).</summary>
    public DateTimeOffset? Modified { get; }

    public long VolumeSize { get; }

    /// <summary>Le fichier est plus court que le volume annoncé : téléchargement ou copie incomplets.</summary>
    public bool IsTruncated { get; }

    public IsoNaming Naming { get; }

    public IReadOnlyList<IsoBootImage> BootImages { get; }

    /// <summary>Partitions déclarées dans l'image (amorçage depuis une clé USB, partition EFI ajoutée après le volume).</summary>
    public IReadOnlyList<DiskPartition> Partitions => PartitionTable.Read(_source);

    /// <exception cref="InvalidDataException">Le fichier n'est pas une image ISO 9660, ou elle est abîmée.</exception>
    public static Iso9660Image Open(string path)
    {
        var source = new FileSource(path);
        try
        {
            return new Iso9660Image(source, leaveOpen: false);
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    /// <summary>Vrai si le fichier commence comme une image ISO 9660.</summary>
    public static bool IsIso(string path)
    {
        using var source = new FileSource(path);
        return IsIso(source);
    }

    /// <summary>Vrai si l'image n'a qu'un système UDF, que NTLike ne lit pas.</summary>
    public static bool IsUdfOnly(string path)
    {
        using var source = new FileSource(path);
        return !IsIso(source) && HasUdf(source);
    }

    internal static Iso9660Image Open(ImageSource source, bool leaveOpen = false) => new(source, leaveOpen);

    internal static bool IsIso(ImageSource source) => source.Length >= 17 * Sector && source.Read((16 * Sector) + 1, 5).AsSpan().SequenceEqual("CD001"u8);

    /// <summary>
    /// Images d'amorçage du catalogue El Torito, trouvées comme le micrologiciel les trouve : par l'enregistrement d'amorçage, que la norme place
    /// au secteur 17. Une image amorçable qui n'a que l'UDF le garde sans arborescence ISO 9660.
    /// </summary>
    internal static IReadOnlyList<IsoBootImage> BootImagesOf(ImageSource source)
    {
        long catalog = 0;
        for (var sector = 16; sector < 16 + 64 && (sector + 1L) * Sector <= source.Length; sector++)
        {
            var d = source.Read((long)sector * Sector, Sector);
            var isDescriptor = d.AsSpan(1, 5).SequenceEqual("CD001"u8);
            if (isDescriptor && d[0] == 0 && d.AsSpan(7, 23).SequenceEqual("EL TORITO SPECIFICATION"u8))
            {
                catalog = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(0x47));
            }
            else if (sector > 16 && (!isDescriptor || d[0] == 255))
            {
                break;
            }
        }

        return catalog == 0 || (catalog + 1) * Sector > source.Length ? [] : ReadBootCatalog(source, catalog * Sector);
    }

    internal static bool HasUdf(ImageSource source)
    {
        for (var sector = 16; sector < 16 + 64 && (sector + 1L) * Sector <= source.Length; sector++)
        {
            var id = source.Read(((long)sector * Sector) + 1, 5).AsSpan();
            if (id.SequenceEqual("NSR02"u8) || id.SequenceEqual("NSR03"u8))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Tous les éléments, dossiers avant leur contenu, dans l'ordre de l'image.</summary>
    public IEnumerable<IsoEntry> Walk() => Walk("", _root, [], 0);

    /// <summary>Contenu direct d'un dossier.</summary>
    public IReadOnlyList<IsoEntry> List(string path)
    {
        var node = Locate(path, followLast: true) ?? throw new DirectoryNotFoundException(path);
        if (node.Directory is null)
        {
            throw new IOException($"{path} n'est pas un dossier.");
        }

        return [.. ReadDirectory(node.Directory, node.Path).Select(n => n.Entry)];
    }

    /// <summary>Cherche un élément ; les liens symboliques sont suivis dans l'image seulement.</summary>
    public IsoEntry? Find(string path, bool followLinks = true) => Locate(path, followLinks)?.Entry;

    /// <summary>Ouvre un fichier en lecture, sans le charger en mémoire.</summary>
    public Stream OpenRead(IsoEntry entry)
    {
        if (entry.Kind != IsoEntryKind.File)
        {
            throw new IOException($"{entry.Path} n'est pas un fichier.");
        }

        if (entry.IsCompressed)
        {
            throw new NotSupportedException($"{entry.Path} est compressé dans l'image (zisofs).");
        }

        if (entry.Extents.Any(e => e.Offset > _source.Length - e.Length))
        {
            throw ImageSource.Truncated();
        }

        return new ExtentStream(_source, entry.Extents);
    }

    /// <summary>Lit un petit fichier ; null s'il est absent.</summary>
    public byte[]? ReadBytes(string path, int maxSize = 4 * 1024 * 1024)
    {
        var entry = Find(path);
        if (entry is not { Kind: IsoEntryKind.File })
        {
            return null;
        }

        if (entry.Size > maxSize)
        {
            throw new IOException($"{path} dépasse {maxSize} octets.");
        }

        var data = new byte[entry.Size];
        using var stream = OpenRead(entry);
        stream.ReadExactly(data);
        return data;
    }

    public string? ReadText(string path, int maxSize = 4 * 1024 * 1024) => ReadBytes(path, maxSize) is { } data ? Encoding.UTF8.GetString(data) : null;

    public void Dispose()
    {
        if (!_leaveOpen)
        {
            _source.Dispose();
        }
    }

    private IEnumerable<IsoEntry> Walk(string parent, DirectoryRef directory, HashSet<long> open, int depth)
    {
        if (depth > MaxDepth || !open.Add(directory.Offset))
        {
            throw new InvalidDataException("Arborescence ISO 9660 en boucle ou trop profonde.");
        }

        foreach (var node in ReadDirectory(directory, parent))
        {
            yield return node.Entry;
            if (node.Directory is not null)
            {
                foreach (var child in Walk(node.Path, node.Directory, open, depth + 1))
                {
                    yield return child;
                }
            }
        }

        open.Remove(directory.Offset);
    }

    private Node? Locate(string path, bool followLast)
    {
        var parts = new LinkedList<string>(path.Split('/', StringSplitOptions.RemoveEmptyEntries));
        var stack = new List<Node> { Root() };
        var links = 0;
        while (parts.First is { } first)
        {
            parts.RemoveFirst();
            if (first.Value == ".")
            {
                continue;
            }

            if (first.Value == "..")
            {
                if (stack.Count > 1)
                {
                    stack.RemoveAt(stack.Count - 1);
                }

                continue;
            }

            var current = stack[^1];
            if (current.Directory is null)
            {
                return null;
            }

            var children = ReadDirectory(current.Directory, current.Path);
            var found = children.FirstOrDefault(n => n.Entry.Name == first.Value)
                ?? (Naming == IsoNaming.RockRidge ? null : children.FirstOrDefault(n => n.Entry.Name.Equals(first.Value, StringComparison.OrdinalIgnoreCase)));
            if (found is null)
            {
                return null;
            }

            if (found.Entry is { Kind: IsoEntryKind.SymbolicLink, LinkTarget: { } target } && (followLast || parts.Count > 0))
            {
                if (++links > MaxLinks)
                {
                    return null;
                }

                if (target.StartsWith('/'))
                {
                    stack.RemoveRange(1, stack.Count - 1);
                }

                foreach (var part in target.Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse())
                {
                    parts.AddFirst(part);
                }

                continue;
            }

            stack.Add(found);
        }

        return stack[^1];
    }

    private Node Root() => new(new IsoEntry { Path = "/", Kind = IsoEntryKind.Directory }, "", _root);

    private List<Node> ReadDirectory(DirectoryRef directory, string parent)
    {
        if (directory.Length is < 0 or > MaxDirectorySize)
        {
            throw new InvalidDataException("Dossier ISO 9660 trop grand.");
        }

        var data = ReadBytes(directory.Offset, (int)directory.Length);
        var nodes = new List<Node>();
        Pending? pending = null;
        for (var position = 0; position < data.Length;)
        {
            if (ReadRecord(data, position) is not { } record)
            {
                // Un enregistrement ne passe jamais d'un secteur à l'autre : la fin du secteur est à zéro.
                position = (position / Sector + 1) * Sector;
                continue;
            }

            position += record.Length;
            if (record.Name.Length == 1 && record.Name.Span[0] <= 1 || (record.Flags & 0x04) != 0)
            {
                continue; // « . », « .. » et fichiers associés (Mac)
            }

            var extent = ((long)record.Extent * _blockSize, (long)record.Size);
            if (pending is not null && pending.Record.Name.Span.SequenceEqual(record.Name.Span))
            {
                pending.Extents.Add(extent);
            }
            else
            {
                pending = new Pending(record, [extent]);
            }

            if ((record.Flags & 0x80) != 0)
            {
                continue; // la suite du fichier est dans l'enregistrement suivant
            }

            if (CreateNode(pending, parent) is { } node)
            {
                nodes.Add(node);
            }

            pending = null;
        }

        return nodes;
    }

    private Node? CreateNode(Pending pending, string parent)
    {
        var record = pending.Record;
        var rock = Naming == IsoNaming.RockRidge ? ReadSystemUse(record.SystemUse[Math.Min(_susSkip, record.SystemUse.Length)..]) : new SystemUse();
        if (rock.IsRelocated)
        {
            return null; // dossier déplacé (rr_moved) : il est rendu à sa vraie place par son entrée CL
        }

        var name = rock.Name.Length > 0 ? Decode(rock.Name) : RecordName(record);
        if (name.Length == 0 || name.Contains('/') || name is "." or "..")
        {
            throw new InvalidDataException("Nom de fichier invalide dans l'image ISO.");
        }

        var path = parent + "/" + name;
        DirectoryRef? directory = null;
        if (rock.ChildLink is { } child)
        {
            var offset = (long)child * _blockSize;
            var self = ReadRecord(ReadBytes(offset, Sector), 0) ?? throw new InvalidDataException("Dossier déplacé illisible.");
            directory = new DirectoryRef(offset, self.Size);
        }
        else if ((record.Flags & 0x02) != 0)
        {
            directory = new DirectoryRef(pending.Extents[0].Offset, pending.Extents[0].Length);
        }

        var kind = directory is not null ? IsoEntryKind.Directory : (rock.Mode & 0xF000) switch
        {
            0xA000 => IsoEntryKind.SymbolicLink,
            null or 0 or 0x8000 => rock.Link is null ? IsoEntryKind.File : IsoEntryKind.SymbolicLink,
            _ => IsoEntryKind.Other,
        };
        var isFile = kind == IsoEntryKind.File;
        return new Node(
            new IsoEntry
            {
                Path = path,
                Kind = kind,
                Size = isFile ? pending.Extents.Sum(e => e.Length) : 0,
                Mode = rock.Mode,
                LinkTarget = kind == IsoEntryKind.SymbolicLink ? rock.Link : null,
                Modified = rock.Modified ?? record.Date,
                Extents = isFile ? [.. pending.Extents.Where(e => e.Length > 0)] : [],
                IsCompressed = rock.IsCompressed,
            },
            path,
            directory);
    }

    private string RecordName(Record record)
    {
        var name = Naming == IsoNaming.Joliet ? Encoding.BigEndianUnicode.GetString(record.Name.Span) : Encoding.Latin1.GetString(record.Name.Span);
        var version = name.LastIndexOf(';');
        if (version > 0)
        {
            name = name[..version];
        }

        return Naming == IsoNaming.Plain && name.Length > 1 ? name.TrimEnd('.') : name;
    }

    /// <summary>Lit les entrées SUSP / Rock Ridge d'un enregistrement, suites (CE) comprises.</summary>
    private SystemUse ReadSystemUse(ReadOnlyMemory<byte> area)
    {
        var result = new SystemUse();
        var name = new List<byte>();
        var link = new StringBuilder();
        var hasLink = false;
        var joinNext = true;
        for (var hop = 0; hop < 64; hop++)
        {
            (long Offset, int Length)? next = null;
            while (area.Length >= 4)
            {
                var span = area.Span;
                int length = span[2];
                if (length < 4 || length > area.Length)
                {
                    break;
                }

                var body = span[4..length];
                switch ((span[0], span[1]))
                {
                    case ((byte)'C', (byte)'E') when body.Length >= 24:
                        next = (((long)BinaryPrimitives.ReadUInt32LittleEndian(body) * _blockSize) + BinaryPrimitives.ReadUInt32LittleEndian(body[8..]),
                            (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(body[16..]), 1 << 20));
                        break;
                    case ((byte)'S', (byte)'T'):
                        length = area.Length;
                        break;
                    case ((byte)'P', (byte)'X') when body.Length >= 32:
                        result.HasRockRidge = true;
                        result.Mode = BinaryPrimitives.ReadUInt32LittleEndian(body);
                        break;
                    case ((byte)'N', (byte)'M') when body.Length >= 1:
                        result.HasRockRidge = true;
                        name.AddRange(body[1..]);
                        break;
                    case ((byte)'S', (byte)'L') when body.Length >= 1:
                        hasLink = true;
                        ReadLinkComponents(body[1..], link, ref joinNext);
                        break;
                    case ((byte)'T', (byte)'F') when body.Length >= 1:
                        result.Modified = ReadModified(body) ?? result.Modified;
                        break;
                    case ((byte)'C', (byte)'L') when body.Length >= 8:
                        result.ChildLink = BinaryPrimitives.ReadUInt32LittleEndian(body);
                        break;
                    case ((byte)'R', (byte)'E'):
                        result.IsRelocated = true;
                        break;
                    case ((byte)'Z', (byte)'F'):
                        result.IsCompressed = true;
                        break;
                }

                area = area[length..];
            }

            if (next is not { } ce || ce.Length == 0)
            {
                break;
            }

            area = ReadBytes(ce.Offset, ce.Length);
        }

        result.Name = [.. name];
        result.Link = hasLink ? link.ToString() : null;
        return result;
    }

    private static void ReadLinkComponents(ReadOnlySpan<byte> data, StringBuilder link, ref bool joinNext)
    {
        // Indicateurs d'un composant : 1 continue dans le suivant, 2 « . », 4 « .. », 8 racine.
        while (data.Length >= 2)
        {
            var flags = data[0];
            var length = Math.Min(data[1], data.Length - 2); // genisoimage coupe les liens de plus de 250 caractères
            if (!joinNext && (link.Length == 0 || link[^1] != '/'))
            {
                link.Append('/');
            }

            link.Append((flags & 0x02) != 0 ? "." : (flags & 0x04) != 0 ? ".." : (flags & 0x08) != 0 ? "/" : Decode(data.Slice(2, length)));
            joinNext = (flags & 0x01) != 0;
            data = data[(2 + length)..];
        }
    }

    private static DateTimeOffset? ReadModified(ReadOnlySpan<byte> body)
    {
        // Bits : 0 création, 1 modification, … ; 7 = dates longues de 17 octets. Les dates suivent l'ordre des bits.
        var size = (body[0] & 0x80) != 0 ? 17 : 7;
        if ((body[0] & 0x02) == 0)
        {
            return null;
        }

        var offset = 1 + ((body[0] & 0x01) != 0 ? size : 0);
        return body.Length < offset + size ? null : size == 17 ? LongDate(body.Slice(offset, 17)) : ShortDate(body.Slice(offset, 7));
    }

    private Record? ReadRecord(byte[] data, int position)
    {
        int length = position < data.Length ? data[position] : 0;
        if (length < 34 || position + length > data.Length)
        {
            return null;
        }

        var span = data.AsSpan(position, length);
        int nameLength = span[32];
        if (33 + nameLength > length)
        {
            throw new InvalidDataException("Enregistrement de dossier ISO 9660 invalide.");
        }

        if (span[26] != 0 || span[27] != 0)
        {
            throw new NotSupportedException("Fichier entrelacé dans l'image ISO.");
        }

        var system = 33 + nameLength + (nameLength % 2 == 0 ? 1 : 0);
        return new Record(
            length,
            BinaryPrimitives.ReadUInt32LittleEndian(span[2..]) + span[1],
            BinaryPrimitives.ReadUInt32LittleEndian(span[10..]),
            span[25],
            ShortDate(span.Slice(18, 7)),
            data.AsMemory(position + 33, nameLength),
            system < length ? data.AsMemory(position + system, length - system) : default);
    }

    private DirectoryRef RootOf(byte[] descriptor)
    {
        var record = ReadRecord(descriptor, 156) ?? throw new InvalidDataException("Racine ISO 9660 absente.");
        return new DirectoryRef((long)record.Extent * _blockSize, record.Size);
    }

    private static List<IsoBootImage> ReadBootCatalog(ImageSource source, long offset)
    {
        // Entrée de validation, entrée par défaut, puis sections (0x90 : une autre suit ; 0x91 : la dernière).
        var data = source.Read(offset, Sector);
        var images = new List<IsoBootImage>();
        if (data[0] != 1 || data[30] != 0x55 || data[31] != 0xAA)
        {
            return images;
        }

        Add(data[1], 32);
        for (var position = 64; position + 32 <= data.Length && data[position] is 0x90 or 0x91;)
        {
            var platform = data[position + 1];
            var last = data[position] == 0x91;
            int count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position + 2));
            position += 32;
            for (var i = 0; i < count && position + 32 <= data.Length; i++, position += 32)
            {
                Add(platform, position);
            }

            if (last)
            {
                break;
            }
        }

        return images;

        void Add(byte platform, int at) => images.Add(new IsoBootImage(
            platform,
            data[at] == 0x88,
            (long)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 8)) * Sector,
            BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at + 6))));
    }

    private byte[] ReadBytes(long offset, int length) => _source.Read(offset, length);

    private static string Text(byte[] data, int offset, int length) => Encoding.UTF8.GetString(data, offset, length).TrimEnd(' ', '\0');

    private static string Decode(ReadOnlySpan<byte> name)
    {
        try
        {
            return StrictUtf8.GetString(name);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(name);
        }
    }

    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    private static DateTimeOffset? ShortDate(ReadOnlySpan<byte> d)
    {
        try
        {
            return new DateTimeOffset(1900 + d[0], d[1], d[2], d[3], d[4], d[5], TimeSpan.FromMinutes(15 * (sbyte)d[6]));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static DateTimeOffset? LongDate(ReadOnlySpan<byte> d)
    {
        var text = Encoding.ASCII.GetString(d[..16]);
        return DateTime.TryParseExact(text[..14] + text[14..] + "0", "yyyyMMddHHmmssfff", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)
            && Math.Abs((int)(sbyte)d[16]) <= 56
            ? new DateTimeOffset(date, TimeSpan.FromMinutes(15 * (sbyte)d[16]))
            : null;
    }

    private sealed record DirectoryRef(long Offset, long Length);

    private sealed record Node(IsoEntry Entry, string Path, DirectoryRef? Directory);

    private sealed record Record(int Length, uint Extent, uint Size, byte Flags, DateTimeOffset? Date, ReadOnlyMemory<byte> Name, ReadOnlyMemory<byte> SystemUse);

    private sealed record Pending(Record Record, List<(long Offset, long Length)> Extents);

    private sealed class SystemUse
    {
        public bool HasRockRidge;
        public bool IsRelocated;
        public bool IsCompressed;
        public byte[] Name = [];
        public string? Link;
        public uint? Mode;
        public uint? ChildLink;
        public DateTimeOffset? Modified;
    }

    /// <summary>Morceaux d'un fichier vus comme un seul flux.</summary>
    private sealed class ExtentStream(ImageSource image, IReadOnlyList<(long Offset, long Length)> extents) : ReadOnlySeekableStream
    {
        public override long Length { get; } = extents.Sum(e => e.Length);

        protected override int ReadAt(long position, Span<byte> buffer)
        {
            foreach (var (offset, length) in extents)
            {
                if (position < length)
                {
                    var count = (int)Math.Min(buffer.Length, length - position);
                    image.Read(offset + position, buffer[..count]);
                    return count;
                }

                position -= length;
            }

            throw ImageSource.Truncated();
        }
    }
}
