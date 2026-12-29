using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.SecureBoot;

/// <summary>
/// Fichier exécutable (PE), lu pour ce que Secure Boot en regarde : empreinte Authenticode, signatures, sections et ressources. Toute position vient
/// d'un fichier qui peut être abîmé : elle est contrôlée.
/// </summary>
internal sealed class PortableExecutable
{
    private const int MaxSections = 96;

    private readonly byte[] _data;
    private readonly int _checksum;
    private readonly int _directories;
    private readonly int _directoryCount;
    private readonly int _headersSize;
    private readonly List<Section> _sections = [];

    private PortableExecutable(byte[] data)
    {
        _data = data;
        var pe = (int)UInt32(0x3C);
        if (!Bytes(0, 2).SequenceEqual("MZ"u8) || !Bytes(pe, 4).SequenceEqual("PE\0\0"u8))
        {
            throw new InvalidDataException("Ce fichier n'est pas un exécutable.");
        }

        Machine = UInt16(pe + 4);
        var sections = UInt16(pe + 6);
        var optional = pe + 24;
        var optionalSize = UInt16(pe + 20);
        var is64 = UInt16(optional) switch
        {
            0x10B => false,
            0x20B => true,
            _ => throw new InvalidDataException("Exécutable d'un format inconnu."),
        };
        _checksum = optional + 64;
        Subsystem = UInt16(optional + 68);
        _headersSize = (int)Math.Min(UInt32(optional + 60), (uint)data.Length);
        _directories = optional + (is64 ? 112 : 96);
        _directoryCount = (int)Math.Min(UInt32(_directories - 4), 16);
        if (sections > MaxSections)
        {
            throw new InvalidDataException("Exécutable abîmé.");
        }

        var strings = UInt32(pe + 12) + (UInt32(pe + 16) * 18L);
        for (var i = 0; i < sections; i++)
        {
            var at = optional + optionalSize + (i * 40);
            _sections.Add(new Section(
                SectionName(at, strings), UInt32(at + 8), UInt32(at + 12), UInt32(at + 16), UInt32(at + 20)));
        }
    }

    public ushort Machine { get; }

    public ushort Subsystem { get; }

    /// <summary>Application, pilote ou microprogramme EFI.</summary>
    public bool IsEfi => Subsystem is >= 10 and <= 13;

    public ImageArchitecture Architecture => Machine switch
    {
        0x8664 => ImageArchitecture.Amd64,
        0xAA64 => ImageArchitecture.Arm64,
        0x014C => ImageArchitecture.X86,
        _ => ImageArchitecture.Unknown,
    };

    /// <summary>Lit un exécutable ; null si ce n'en est pas un ou s'il est abîmé.</summary>
    public static PortableExecutable? Read(byte[] data)
    {
        try
        {
            return new PortableExecutable(data);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>
    /// Empreinte Authenticode : tout le fichier, sauf la somme de contrôle, l'emplacement des signatures et les signatures. C'est le calcul du
    /// micrologiciel (sections dans l'ordre du fichier, puis ce qui les suit).
    /// </summary>
    public byte[] Hash(HashAlgorithmName algorithm)
    {
        using var hash = IncrementalHash.CreateHash(algorithm);
        var (tableOffset, tableSize) = Directory(4);
        hash.AppendData(Bytes(0, _checksum));
        if (_directoryCount > 4)
        {
            hash.AppendData(Range(_checksum + 4, _directories + 32));
            hash.AppendData(Range(_directories + 40, _headersSize));
        }
        else
        {
            hash.AppendData(Range(_checksum + 4, _headersSize));
        }

        long done = _headersSize;
        foreach (var section in _sections.Where(s => s.RawSize > 0).OrderBy(s => s.RawOffset))
        {
            hash.AppendData(Bytes(section.RawOffset, section.RawSize));
            done += section.RawSize;
        }

        var end = tableOffset > 0 && tableSize > 0 ? _data.Length - (long)tableSize : _data.Length;
        if (end > done)
        {
            hash.AppendData(Bytes(done, end - done));
        }

        return hash.GetHashAndReset();
    }

    /// <summary>Messages PKCS#7 de la table des signatures, dans leur ordre.</summary>
    public IReadOnlyList<byte[]> Signatures()
    {
        var found = new List<byte[]>();
        var (offset, size) = Directory(4);
        for (long at = offset, end = (long)offset + size; size > 0 && at + 8 <= end && end <= _data.Length;)
        {
            var length = UInt32(at);
            if (length < 8 || at + length > end)
            {
                break;
            }

            // WIN_CERT_TYPE_PKCS_SIGNED_DATA : la seule forme que le micrologiciel accepte dans un fichier signé.
            if (UInt16(at + 6) == 2)
            {
                found.Add(Bytes(at + 8, length - 8).ToArray());
            }

            at += (length + 7) & ~7L;
        }

        return found;
    }

    /// <summary>Contenu d'une section ; vide si elle est absente.</summary>
    public ReadOnlySpan<byte> SectionData(string name) =>
        _sections.Find(s => s.Name == name) is { } section
            ? Bytes(section.RawOffset, section.VirtualSize > 0 ? Math.Min(section.RawSize, section.VirtualSize) : section.RawSize)
            : [];

    /// <summary>Ressource d'un type donné, dans sa première langue ; vide si elle est absente.</summary>
    /// <param name="type">Type.</param>
    /// <param name="name">Nom ; null pour la première.</param>
    public ReadOnlySpan<byte> Resource(int type, string? name)
    {
        var (root, size) = Directory(2);
        if (root == 0 || size == 0 || FileOffset(root) is not { } start)
        {
            return [];
        }

        if (Child(start, 0, e => (e & 0x8000_0000) == 0 && e == type) is not { IsFolder: true } types
            || Child(start, types.Offset, e => name is null || ((e & 0x8000_0000) != 0 && Text(start + (e & 0x7FFF_FFFF)) == name)) is not { IsFolder: true } names
            || Child(start, names.Offset, _ => true) is not { IsFolder: false } data)
        {
            return [];
        }

        var entry = start + data.Offset;
        return FileOffset(UInt32(entry)) is { } at ? Bytes(at, UInt32(entry + 4)) : [];
    }

    /// <summary>Texte de la ressource de version (« OriginalFilename ») ; vide s'il est absent.</summary>
    public string VersionText(string name)
    {
        const int VersionResource = 16;
        ReadOnlySpan<byte> data;
        try
        {
            data = Resource(VersionResource, null);
        }
        catch (InvalidDataException)
        {
            return string.Empty;
        }

        var key = Encoding.Unicode.GetBytes(name + "\0");

        // Structure String : taille, taille de la valeur, type, clé, zéros jusqu'à un multiple de quatre, valeur.
        if (data.IndexOf(key) is not (>= 6 and var at) || BinaryPrimitives.ReadUInt16LittleEndian(data[(at - 4)..]) == 0)
        {
            return string.Empty;
        }

        var value = data[Math.Min(data.Length, (at + key.Length + 3) & ~3)..];
        var text = Encoding.Unicode.GetString(value[..(Math.Min(value.Length, 512) & ~1)]);
        return text.IndexOf('\0', StringComparison.Ordinal) is >= 0 and var end ? text[..end] : text;
    }

    /// <summary>Un nom de plus de huit caractères est « /position » dans la table de noms (chargeurs de Linux).</summary>
    private string SectionName(long at, long strings)
    {
        var name = Encoding.ASCII.GetString(Bytes(at, 8)).TrimEnd('\0');
        if (!name.StartsWith('/') || !int.TryParse(name.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var position) || strings + position >= _data.Length)
        {
            return name;
        }

        var text = _data.AsSpan((int)(strings + position));
        return Encoding.ASCII.GetString(text[..Math.Max(0, text[..Math.Min(text.Length, 64)].IndexOf((byte)0))]);
    }

    private (long Offset, bool IsFolder)? Child(long start, long folder, Func<uint, bool> matches)
    {
        var count = UInt16(start + folder + 12) + UInt16(start + folder + 14);
        for (var i = 0; i < count; i++)
        {
            var at = start + folder + 16 + (i * 8);
            if (matches(UInt32(at)))
            {
                var target = UInt32(at + 4);
                return (target & 0x7FFF_FFFF, (target & 0x8000_0000) != 0);
            }
        }

        return null;
    }

    private string Text(long at) => Encoding.Unicode.GetString(Bytes(at + 2, UInt16(at) * 2));

    private (uint Offset, uint Size) Directory(int index) =>
        index < _directoryCount ? (UInt32(_directories + (index * 8)), UInt32(_directories + (index * 8) + 4)) : (0, 0);

    private long? FileOffset(uint address) =>
        _sections.Find(s => address >= s.Address && address < s.Address + Math.Max(s.VirtualSize, s.RawSize)) is { } section
            ? section.RawOffset + (address - section.Address)
            : null;

    private ReadOnlySpan<byte> Range(long from, long to) => Bytes(from, to - from);

    private ReadOnlySpan<byte> Bytes(long offset, long length) =>
        offset >= 0 && length >= 0 && offset <= _data.Length - length
            ? _data.AsSpan((int)offset, (int)length)
            : throw new InvalidDataException("Exécutable abîmé.");

    private ushort UInt16(long offset) => BinaryPrimitives.ReadUInt16LittleEndian(Bytes(offset, 2));

    private uint UInt32(long offset) => BinaryPrimitives.ReadUInt32LittleEndian(Bytes(offset, 4));

    private sealed record Section(string Name, uint VirtualSize, uint Address, uint RawSize, uint RawOffset);
}
