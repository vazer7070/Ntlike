using System.Buffers.Binary;

namespace Ntlike.Core.Inventory.Hives;

/// <summary>En-tête d'un fichier de ruche (« base block », 512 premiers octets) ou de sa copie dans un journal.</summary>
internal readonly record struct HiveBaseBlock
{
    /// <summary>Taille de l'en-tête dans un fichier de ruche ; les données commencent juste après.</summary>
    public const int Size = 4096;

    /// <summary>Partie utile, seule présente dans un journal.</summary>
    public const int SectorSize = 512;

    private const uint Signature = 0x66676572; // « regf »

    public uint PrimarySequence { get; init; }

    public uint SecondarySequence { get; init; }

    public long LastWritten { get; init; }

    public uint MinorVersion { get; init; }

    /// <summary>0 : ruche ; 1 ou 2 : journal ancien format ; 6 : journal nouveau format (Windows 8.1 et suivants).</summary>
    public uint FileType { get; init; }

    public uint RootOffset { get; init; }

    public uint DataSize { get; init; }

    public bool ChecksumValid { get; init; }

    /// <summary>La dernière écriture n'est pas allée à son terme.</summary>
    public bool IsDirty => !ChecksumValid || PrimarySequence != SecondarySequence;

    /// <summary>Lit un en-tête ; null sans la signature <c>regf</c>.</summary>
    public static HiveBaseBlock? TryRead(ReadOnlySpan<byte> sector)
    {
        if (sector.Length < SectorSize || BinaryPrimitives.ReadUInt32LittleEndian(sector) != Signature)
        {
            return null;
        }

        return new HiveBaseBlock
        {
            PrimarySequence = BinaryPrimitives.ReadUInt32LittleEndian(sector[4..]),
            SecondarySequence = BinaryPrimitives.ReadUInt32LittleEndian(sector[8..]),
            LastWritten = BinaryPrimitives.ReadInt64LittleEndian(sector[12..]),
            MinorVersion = BinaryPrimitives.ReadUInt32LittleEndian(sector[24..]),
            FileType = BinaryPrimitives.ReadUInt32LittleEndian(sector[28..]),
            RootOffset = BinaryPrimitives.ReadUInt32LittleEndian(sector[36..]),
            DataSize = BinaryPrimitives.ReadUInt32LittleEndian(sector[40..]),
            ChecksumValid = Checksum(sector) == BinaryPrimitives.ReadUInt32LittleEndian(sector[508..]),
        };
    }

    /// <summary>Somme de contrôle : OU exclusif des 508 premiers octets par mots de 32 bits, sans 0 ni 0xFFFFFFFF.</summary>
    public static uint Checksum(ReadOnlySpan<byte> sector)
    {
        uint sum = 0;
        for (var i = 0; i < 508; i += 4)
        {
            sum ^= BinaryPrimitives.ReadUInt32LittleEndian(sector[i..]);
        }

        return sum switch
        {
            0 => 1,
            uint.MaxValue => uint.MaxValue - 1,
            _ => sum,
        };
    }
}
