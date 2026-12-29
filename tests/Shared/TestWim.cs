using System.Buffers.Binary;
using System.Text;

namespace Ntlike.Tests.Shared;

/// <summary>En-tête et description d'un .wim, sans contenu.</summary>
internal static class TestWim
{
    private const int HeaderSize = 208;

    public static byte[] Create(params (string Name, string EditionId, string Language, long Size)[] editions)
    {
        var images = editions.Select((e, i) => $"<IMAGE INDEX=\"{i + 1}\"><DIRCOUNT>1</DIRCOUNT><TOTALBYTES>{e.Size}</TOTALBYTES><WINDOWS><ARCH>9</ARCH><EDITIONID>{e.EditionId}</EDITIONID>"
            + $"<INSTALLATIONTYPE>Client</INSTALLATIONTYPE><LANGUAGES><LANGUAGE>{e.Language}</LANGUAGE><DEFAULT>{e.Language}</DEFAULT></LANGUAGES></WINDOWS><NAME>{e.Name}</NAME></IMAGE>");
        byte[] xml = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes($"<WIM><TOTALBYTES>1</TOTALBYTES>{string.Concat(images)}</WIM>")];
        var header = new byte[HeaderSize];
        "MSWIM\0\0\0"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), HeaderSize);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(72), xml.Length);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(80), HeaderSize);
        return [.. header, .. xml];
    }
}
