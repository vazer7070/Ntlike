using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Ntlike.Core.Deployment.Pxe;

/// <summary>Type d'un paquet TFTP (RFC 1350, 2347).</summary>
public enum TftpOperation
{
    Read = 1,
    Data = 3,
    Acknowledge = 4,
    Error = 5,
    OptionAcknowledge = 6,
}

/// <summary>Paquets TFTP d'une lecture, sans réseau.</summary>
public static class TftpPacket
{
    /// <summary>Demande de lecture binaire avec les options <c>tsize</c> et <c>blksize</c>.</summary>
    public static byte[] ReadRequest(string file, int blockSize)
    {
        ArgumentException.ThrowIfNullOrEmpty(file);
        var fields = string.Join('\0', file, "octet", "tsize", "0", "blksize", blockSize.ToString(CultureInfo.InvariantCulture)) + "\0";
        return [0, (byte)TftpOperation.Read, .. Encoding.UTF8.GetBytes(fields)];
    }

    public static byte[] Acknowledge(ushort block) => [0, (byte)TftpOperation.Acknowledge, (byte)(block >> 8), (byte)block];

    /// <summary>Fin volontaire de la lecture (code 8 : options refusées, ou lecture suffisante).</summary>
    public static byte[] Abort() => [0, (byte)TftpOperation.Error, 0, 8, 0];

    /// <summary>Type du paquet, ou null s'il n'est pas valide.</summary>
    public static TftpOperation? OperationOf(ReadOnlySpan<byte> data) => data switch
    {
        [0, 6, ..] => TftpOperation.OptionAcknowledge,
        [0, 3 or 4 or 5, _, _, ..] => (TftpOperation)data[1],
        _ => null,
    };

    public static ushort Block(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt16BigEndian(data[2..]);

    /// <summary>Code et texte d'un paquet d'erreur.</summary>
    public static (int Code, string Message) Error(ReadOnlySpan<byte> data)
    {
        var text = data[4..];
        var end = text.IndexOf((byte)0);
        return (Block(data), Encoding.UTF8.GetString(end < 0 ? text : text[..end]));
    }

    /// <summary>Options acceptées par le serveur.</summary>
    public static IReadOnlyDictionary<string, string> Options(ReadOnlySpan<byte> data)
    {
        var parts = Encoding.ASCII.GetString(data[2..]).Split('\0');
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i + 1 < parts.Length; i += 2)
        {
            options[parts[i]] = parts[i + 1];
        }

        return options;
    }
}
