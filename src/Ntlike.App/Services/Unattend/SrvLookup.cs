using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Ntlike.App.Services.Unattend;

/// <summary>Enregistrement DNS SRV : serveur qui rend un service.</summary>
public sealed record SrvRecord(int Priority, int Weight, int Port, string Target);

/// <summary>Recherche d'enregistrements SRV avec les serveurs DNS de l'ordinateur.</summary>
public interface ISrvLookup
{
    /// <summary>Enregistrements trouvés, dans l'ordre où les essayer ; vide si le nom n'existe pas.</summary>
    /// <exception cref="IOException">Aucun serveur DNS n'a répondu.</exception>
    Task<IReadOnlyList<SrvRecord>> LookupAsync(string name, CancellationToken cancellationToken = default);
}

/// <summary>Client DNS minimal (RFC 1035 et 2782) : .NET ne sait pas demander un enregistrement SRV.</summary>
public sealed class SrvLookup : ISrvLookup
{
    private const int SrvType = 33;

    private const int DnsPort = 53;

    private static readonly TimeSpan ServerTimeout = TimeSpan.FromSeconds(3);

    public async Task<IReadOnlyList<SrvRecord>> LookupAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var id = (ushort)RandomNumberGenerator.GetInt32(ushort.MaxValue + 1);
        var query = CreateQuery(id, name);
        foreach (var server in Servers())
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ServerTimeout);
            try
            {
                var endpoint = new IPEndPoint(server, DnsPort);
                var response = await AskUdpAsync(endpoint, query, timeout.Token).ConfigureAwait(false);
                if (IsTruncated(response))
                {
                    response = await AskTcpAsync(endpoint, query, timeout.Token).ConfigureAwait(false);
                }

                if (ReadResponse(response, id) is { } records)
                {
                    return records.OrderBy(r => r.Priority).ThenByDescending(r => r.Weight).ToList();
                }
            }
            catch (Exception ex) when (ex is SocketException or IOException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                // Serveur DNS suivant.
            }
        }

        throw new IOException("Aucun serveur DNS ne répond.");
    }

    /// <summary>Question SRV, avec récursion.</summary>
    internal static byte[] CreateQuery(ushort id, string name)
    {
        var bytes = new List<byte> { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var label in name.TrimEnd('.').Split('.'))
        {
            var ascii = Encoding.ASCII.GetBytes(label);
            if (ascii.Length is 0 or > 63)
            {
                throw new IOException("Nom de domaine invalide.");
            }

            bytes.Add((byte)ascii.Length);
            bytes.AddRange(ascii);
        }

        bytes.AddRange([0, 0, SrvType, 0, 1]);
        return [.. bytes];
    }

    /// <summary>Enregistrements d'une réponse ; vide si le nom n'existe pas ; null si la réponse est inutilisable.</summary>
    internal static IReadOnlyList<SrvRecord>? ReadResponse(ReadOnlySpan<byte> message, ushort id)
    {
        if (message.Length < 12 || BinaryPrimitives.ReadUInt16BigEndian(message) != id || (message[2] & 0x80) == 0)
        {
            return null;
        }

        var code = message[3] & 0x0F;
        if (code != 0)
        {
            // 3 : nom inexistant. Les autres codes sont des pannes du serveur.
            return code == 3 ? [] : null;
        }

        var records = new List<SrvRecord>();
        var questions = BinaryPrimitives.ReadUInt16BigEndian(message[4..]);
        var answers = BinaryPrimitives.ReadUInt16BigEndian(message[6..]);
        var position = 12;
        for (var i = 0; i < questions; i++)
        {
            if (ReadName(message, ref position) is null)
            {
                return null;
            }

            position += 4;
        }

        for (var i = 0; i < answers; i++)
        {
            if (ReadName(message, ref position) is null || position + 10 > message.Length)
            {
                return null;
            }

            var type = BinaryPrimitives.ReadUInt16BigEndian(message[position..]);
            var length = BinaryPrimitives.ReadUInt16BigEndian(message[(position + 8)..]);
            position += 10;
            if (position + length > message.Length)
            {
                return null;
            }

            if (type == SrvType && length > 6)
            {
                var data = message[position..];
                var target = position + 6;
                if (ReadName(message, ref target) is { Length: > 0 } host)
                {
                    records.Add(new SrvRecord(
                        BinaryPrimitives.ReadUInt16BigEndian(data),
                        BinaryPrimitives.ReadUInt16BigEndian(data[2..]),
                        BinaryPrimitives.ReadUInt16BigEndian(data[4..]),
                        host));
                }
            }

            position += length;
        }

        return records;
    }

    private static bool IsTruncated(byte[] message) => message.Length > 2 && (message[2] & 0x02) != 0;

    /// <summary>Nom DNS, renvois compris ; null si le message est mal formé.</summary>
    private static string? ReadName(ReadOnlySpan<byte> message, ref int position)
    {
        var labels = new List<string>();
        var current = position;
        var jumped = false;
        for (var steps = 0; steps < 128; steps++)
        {
            if (current >= message.Length)
            {
                return null;
            }

            var length = message[current];
            if (length == 0)
            {
                position = jumped ? position : current + 1;
                return string.Join('.', labels);
            }

            if ((length & 0xC0) == 0xC0)
            {
                if (current + 1 >= message.Length)
                {
                    return null;
                }

                position = jumped ? position : current + 2;
                jumped = true;
                current = ((length & 0x3F) << 8) | message[current + 1];
                continue;
            }

            if (length > 63 || current + 1 + length > message.Length)
            {
                return null;
            }

            labels.Add(Encoding.ASCII.GetString(message.Slice(current + 1, length)));
            current += length + 1;
        }

        return null;
    }

    private static async Task<byte[]> AskUdpAsync(IPEndPoint server, byte[] query, CancellationToken cancellationToken)
    {
        using var client = new UdpClient(server.AddressFamily);
        client.Connect(server);
        await client.SendAsync(query, cancellationToken).ConfigureAwait(false);
        return (await client.ReceiveAsync(cancellationToken).ConfigureAwait(false)).Buffer;
    }

    private static async Task<byte[]> AskTcpAsync(IPEndPoint server, byte[] query, CancellationToken cancellationToken)
    {
        using var client = new TcpClient(server.AddressFamily);
        await client.ConnectAsync(server, cancellationToken).ConfigureAwait(false);
        var stream = client.GetStream();
        await stream.WriteAsync(new byte[] { (byte)(query.Length >> 8), (byte)query.Length }.Concat(query).ToArray(), cancellationToken).ConfigureAwait(false);
        var size = new byte[2];
        await stream.ReadExactlyAsync(size, cancellationToken).ConfigureAwait(false);
        var response = new byte[BinaryPrimitives.ReadUInt16BigEndian(size)];
        await stream.ReadExactlyAsync(response, cancellationToken).ConfigureAwait(false);
        return response;
    }

    private static List<IPAddress> Servers()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().DnsAddresses)
                .Where(a => !a.IsIPv6SiteLocal)
                .Distinct()
                .ToList();
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
        {
            return [];
        }
    }
}
