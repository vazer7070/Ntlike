using System.Buffers.Binary;
using System.Text;

namespace Ntlike.Tests.Shared;

/// <summary>Image ISO 9660 d'essai avec les noms de Rock Ridge : <c>new TestIso("Debian 13").File("live/filesystem.squashfs", …).Save(chemin)</c>.</summary>
internal sealed class TestIso(string label)
{
    private const int Sector = 2048;

    private readonly SortedDictionary<string, byte[]?> _items = new(StringComparer.Ordinal);

    public string Label => label;

    /// <summary>Noms de Joliet au lieu de ceux de Rock Ridge.</summary>
    public bool IsJoliet { get; init; }

    /// <summary>Fichier donné au micrologiciel UEFI (El Torito).</summary>
    public string? UefiBoot { get; init; }

    public TestIso File(string path, string content = "") => File(path, Encoding.UTF8.GetBytes(content));

    public TestIso File(string path, byte[] content)
    {
        for (var slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1))
        {
            _items.TryAdd(path[..slash], null);
        }

        _items[path] = content;
        return this;
    }

    public TestIso Files(params string[] paths) => paths.Aggregate(this, (iso, path) => iso.File(path, "x"));

    /// <summary>Extrait l'image dans un dossier.</summary>
    public void Extract(string directory)
    {
        foreach (var (path, content) in _items)
        {
            var full = Path.Combine([directory, .. path.Split('/')]);
            if (content is null)
            {
                Directory.CreateDirectory(full);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                System.IO.File.WriteAllBytes(full, content);
            }
        }
    }

    public string Save(string path)
    {
        System.IO.File.WriteAllBytes(path, ToArray());
        return path;
    }

    public byte[] ToArray()
    {
        var folders = _items.Where(i => i.Value is null).Select(i => i.Key).Prepend(string.Empty).ToList();
        var places = new Dictionary<string, (int Sector, int Length)>(StringComparer.Ordinal);
        var next = 20;
        foreach (var folder in folders)
        {
            // La taille d'un dossier ne dépend pas des places qu'il donne.
            var length = Folder(folder, places).Length;
            places[folder] = (next, length);
            next += length / Sector;
        }

        foreach (var (path, content) in _items.Where(i => i.Value is not null))
        {
            places[path] = (next, content!.Length);
            next += (content.Length + Sector - 1) / Sector;
        }

        var image = new byte[next * Sector];
        Descriptor(image.AsSpan(16 * Sector, Sector), 1, next, places[string.Empty]);
        if (IsJoliet)
        {
            Descriptor(image.AsSpan(17 * Sector, Sector), 2, next, places[string.Empty]);
        }

        var last = IsJoliet ? 18 : 17;
        if (UefiBoot is not null)
        {
            // Descripteur d'amorçage, puis un catalogue d'une seule image, dans le secteur libre avant les dossiers.
            var boot = image.AsSpan(last++ * Sector, Sector);
            "CD001"u8.CopyTo(boot[1..]);
            boot[6] = 1;
            "EL TORITO SPECIFICATION"u8.CopyTo(boot[7..]);
            BinaryPrimitives.WriteInt32LittleEndian(boot[0x47..], 19);
            var catalog = image.AsSpan(19 * Sector, Sector);
            (catalog[0], catalog[1], catalog[30], catalog[31], catalog[32]) = (1, 0xEF, 0x55, 0xAA, 0x88);
            BinaryPrimitives.WriteInt32LittleEndian(catalog[40..], places[UefiBoot].Sector);
        }

        var end = image.AsSpan(last * Sector, Sector);
        end[0] = 255;
        "CD001"u8.CopyTo(end[1..]);
        end[6] = 1;
        foreach (var folder in folders)
        {
            Folder(folder, places).CopyTo(image, places[folder].Sector * Sector);
        }

        foreach (var (path, content) in _items.Where(i => i.Value is not null))
        {
            content!.CopyTo(image, places[path].Sector * Sector);
        }

        return image;
    }

    private void Descriptor(Span<byte> data, byte type, int sectors, (int Sector, int Length) root)
    {
        data[0] = type;
        "CD001"u8.CopyTo(data[1..]);
        data[6] = 1;
        data.Slice(8, 64).Fill((byte)' ');
        Encoding.UTF8.GetBytes(label).CopyTo(data[40..]);
        Both(data[80..], sectors);
        if (type == 2)
        {
            "%/E"u8.CopyTo(data[88..]);
        }

        data[120] = data[124] = 1;
        data[123] = data[127] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(data[128..], Sector);
        BinaryPrimitives.WriteUInt16BigEndian(data[130..], Sector);
        Record([0], true, root, []).CopyTo(data[156..]);
        data[881] = 1;
    }

    private byte[] Folder(string folder, Dictionary<string, (int Sector, int Length)> places)
    {
        var data = new MemoryStream();
        var parent = folder.LastIndexOf('/') is > 0 and var i ? folder[..i] : string.Empty;
        Add(Record([0], true, places.GetValueOrDefault(folder), IsJoliet ? [] : [.. "SP"u8, 7, 1, 0xBE, 0xEF, 0, .. Attributes(true)]));
        Add(Record([1], true, places.GetValueOrDefault(parent), IsJoliet ? [] : Attributes(true)));
        var number = 0;
        foreach (var (path, content) in _items.Where(e => (e.Key.LastIndexOf('/') is > 0 and var slash ? e.Key[..slash] : string.Empty) == folder))
        {
            number++;
            var name = path[(path.LastIndexOf('/') + 1)..];
            var text = Encoding.UTF8.GetBytes(name);
            var isFolder = content is null;
            Add(IsJoliet
                ? Record(Encoding.BigEndianUnicode.GetBytes(isFolder ? name : name + ";1"), isFolder, places.GetValueOrDefault(path), [])
                : Record(Encoding.ASCII.GetBytes($"F{number:D7}" + (isFolder ? "" : ".;1")), isFolder, places.GetValueOrDefault(path), [.. "NM"u8, (byte)(5 + text.Length), 1, 0, .. text, .. Attributes(isFolder)]));
        }

        data.Write(new byte[(Sector - (data.Length % Sector)) % Sector]);
        return data.ToArray();

        void Add(byte[] record)
        {
            // Un enregistrement ne passe jamais d'un secteur à l'autre.
            var left = Sector - (int)(data.Length % Sector);
            data.Write(left < record.Length ? new byte[left] : []);
            data.Write(record);
        }
    }

    private static byte[] Attributes(bool isFolder)
    {
        var data = new byte[36];
        "PX"u8.CopyTo(data);
        (data[2], data[3]) = (36, 1);
        Both(data.AsSpan(4), isFolder ? 0x41ED : 0x81A4);
        Both(data.AsSpan(12), 1);
        return data;
    }

    private static byte[] Record(byte[] name, bool isFolder, (int Sector, int Length) place, byte[] system)
    {
        var start = 33 + name.Length + (name.Length % 2 == 0 ? 1 : 0);
        var length = start + system.Length + (system.Length % 2);
        var data = new byte[length];
        data[0] = (byte)length;
        Both(data.AsSpan(2), place.Sector);
        Both(data.AsSpan(10), place.Length);
        new byte[] { 126, 8, 26, 12, 0, 0, 0 }.CopyTo(data.AsSpan(18));
        data[25] = (byte)(isFolder ? 2 : 0);
        data[28] = data[31] = 1;
        data[32] = (byte)name.Length;
        name.CopyTo(data, 33);
        system.CopyTo(data, start);
        return data;
    }

    private static void Both(Span<byte> data, int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(data, value);
        BinaryPrimitives.WriteInt32BigEndian(data[4..], value);
    }
}
