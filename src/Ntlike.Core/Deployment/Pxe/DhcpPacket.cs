using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace Ntlike.Core.Deployment.Pxe;

/// <summary>Type d'un message DHCP (option 53).</summary>
public enum DhcpMessageType
{
    None = 0,
    Discover = 1,
    Offer = 2,
    Request = 3,
    Acknowledge = 5,
    Refuse = 6,
}

/// <summary>Message DHCPv4 (RFC 2131) avec les options du démarrage PXE. Lecture et écriture, sans réseau.</summary>
public sealed class DhcpPacket
{
    private const int HeaderLength = 236;
    private const int MaxLength = 1472;
    private static readonly byte[] MagicCookie = [99, 130, 83, 99];

    /// <summary>Le message est une réponse de serveur.</summary>
    public bool IsReply { get; init; }

    public uint TransactionId { get; init; }

    public byte[] HardwareAddress { get; init; } = new byte[6];

    /// <summary>Adresse déjà détenue par le poste (<c>ciaddr</c>).</summary>
    public IPAddress ClientAddress { get; init; } = IPAddress.Any;

    /// <summary>Adresse proposée (<c>yiaddr</c>) ; 0.0.0.0 pour un proxyDHCP.</summary>
    public IPAddress YourAddress { get; init; } = IPAddress.Any;

    /// <summary>Serveur suivant (<c>siaddr</c>).</summary>
    public IPAddress NextServer { get; init; } = IPAddress.Any;

    /// <summary>Champ <c>sname</c>.</summary>
    public string ServerNameField { get; init; } = string.Empty;

    /// <summary>Champ <c>file</c>.</summary>
    public string FileField { get; init; } = string.Empty;

    public IReadOnlyDictionary<byte, byte[]> Options { get; init; } = new Dictionary<byte, byte[]>();

    public DhcpMessageType MessageType => Options.TryGetValue(53, out var value) && value.Length == 1 ? (DhcpMessageType)value[0] : DhcpMessageType.None;

    /// <summary>Serveur DHCP qui répond (option 54).</summary>
    public IPAddress? ServerIdentifier => Address(54);

    /// <summary>Option 60.</summary>
    public string? VendorClass => Text(60);

    /// <summary>Option 66.</summary>
    public string? BootServerName => Text(66);

    /// <summary>Fichier de démarrage : option 67, sinon champ <c>file</c>.</summary>
    public string? BootFile => Text(67) is { Length: > 0 } option ? option : FileField.Length > 0 ? FileField : null;

    /// <summary>Le message ne donne pas d'adresse et se présente comme serveur PXE : proxyDHCP.</summary>
    public bool IsProxyOffer => YourAddress.Equals(IPAddress.Any) && AnnouncesBootServer;

    /// <summary>Le serveur se présente comme serveur PXE (option 60) : sans fichier, le poste l'interroge sur le port 4011.</summary>
    public bool AnnouncesBootServer => VendorClass?.StartsWith("PXEClient", StringComparison.Ordinal) == true;

    /// <summary>Serveur du fichier : <c>siaddr</c>, sinon option 66, sinon le serveur qui répond.</summary>
    public string? BootServer =>
        !NextServer.Equals(IPAddress.Any) ? NextServer.ToString()
        : BootServerName is { Length: > 0 } name ? name
        : ServerNameField.Length > 0 ? ServerNameField
        : ServerIdentifier?.ToString();

    /// <summary>Premier serveur du menu PXE (option 43, sous-option 9), ou null.</summary>
    public ushort? FirstBootItem
    {
        get
        {
            if (!Options.TryGetValue(43, out var vendor))
            {
                return null;
            }

            for (var i = 0; i + 1 < vendor.Length && vendor[i] != 255;)
            {
                if (vendor[i] == 0)
                {
                    i++;
                    continue;
                }

                var length = vendor[i + 1];
                if (vendor[i] == 9 && length >= 3 && i + 2 + length <= vendor.Length)
                {
                    return BinaryPrimitives.ReadUInt16BigEndian(vendor.AsSpan(i + 2));
                }

                i += 2 + length;
            }

            return null;
        }
    }

    /// <summary>Demande d'un poste PXE : options 60, 93, 94, 97 et, pour iPXE, 77.</summary>
    public static DhcpPacket ForClient(PxeProbeClient client, uint transactionId, byte[] hardwareAddress, DhcpMessageType type = DhcpMessageType.Discover)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(hardwareAddress);
        var architecture = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(architecture, (ushort)client.Architecture);
        var identifier = new byte[17];
        hardwareAddress.CopyTo(identifier, 11);
        var options = new Dictionary<byte, byte[]>
        {
            [53] = [(byte)type],
            [55] = [1, 3, 6, 12, 15, 43, 54, 60, 66, 67, 128, 129, 130, 131, 132, 133, 134, 135],
            [57] = [5, 192],
            [60] = Encoding.ASCII.GetBytes(PxeClientType.VendorClass(client.Architecture, client.Http) + (client.Architecture == 0 ? ":UNDI:002001" : ":UNDI:003016")),
            [93] = architecture,
            [94] = client.Architecture == 0 ? [1, 2, 1] : [1, 3, 16],
            [97] = identifier,
        };
        if (client.IsIpxe)
        {
            options[77] = "iPXE"u8.ToArray();
        }

        return new DhcpPacket { TransactionId = transactionId, HardwareAddress = hardwareAddress, Options = options };
    }

    /// <summary>Copie avec une adresse de poste et des options remplacées.</summary>
    public DhcpPacket With(IPAddress clientAddress, params (byte Code, byte[] Value)[] options)
    {
        var all = new Dictionary<byte, byte[]>(Options);
        foreach (var (code, value) in options)
        {
            all[code] = value;
        }

        return new DhcpPacket { TransactionId = TransactionId, HardwareAddress = HardwareAddress, ClientAddress = clientAddress, Options = all };
    }

    /// <summary>Forme binaire. La demande exige une réponse en diffusion : le poste simulé n'a pas d'adresse.</summary>
    public byte[] ToBytes()
    {
        var buffer = new byte[MaxLength];
        buffer[0] = IsReply ? (byte)2 : (byte)1;
        buffer[1] = 1;
        buffer[2] = 6;
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(4), TransactionId);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(10), ClientAddress.Equals(IPAddress.Any) ? (ushort)0x8000 : (ushort)0);
        ClientAddress.TryWriteBytes(buffer.AsSpan(12), out _);
        YourAddress.TryWriteBytes(buffer.AsSpan(16), out _);
        NextServer.TryWriteBytes(buffer.AsSpan(20), out _);
        HardwareAddress.AsSpan(0, Math.Min(16, HardwareAddress.Length)).CopyTo(buffer.AsSpan(28));
        Encoding.ASCII.GetBytes(ServerNameField.AsSpan(0, Math.Min(63, ServerNameField.Length)), buffer.AsSpan(44));
        Encoding.ASCII.GetBytes(FileField.AsSpan(0, Math.Min(127, FileField.Length)), buffer.AsSpan(108));
        MagicCookie.CopyTo(buffer, HeaderLength);
        var position = HeaderLength + MagicCookie.Length;
        foreach (var (code, value) in Options.OrderBy(o => o.Key == 53 ? -1 : o.Key))
        {
            buffer[position++] = code;
            buffer[position++] = (byte)value.Length;
            value.CopyTo(buffer, position);
            position += value.Length;
        }

        buffer[position++] = 255;

        // Certains serveurs ignorent les messages plus courts que les 300 octets de BOOTP.
        return buffer[..Math.Max(300, position)];
    }

    /// <summary>Lit un message ; faux si ce n'est pas un message DHCP valide.</summary>
    public static bool TryParse(ReadOnlySpan<byte> data, out DhcpPacket packet)
    {
        packet = new DhcpPacket();
        if (data.Length < HeaderLength + 4 || data[0] is not (1 or 2) || !data.Slice(HeaderLength, 4).SequenceEqual(MagicCookie))
        {
            return false;
        }

        var options = new Dictionary<byte, byte[]>();
        if (!ReadOptions(data[(HeaderLength + 4)..], options))
        {
            return false;
        }

        // Option 52 : les champs file et sname portent aussi des options.
        var overload = options.TryGetValue(52, out var value) && value.Length == 1 ? value[0] : 0;
        if (((overload & 1) != 0 && !ReadOptions(data.Slice(108, 128), options)) || ((overload & 2) != 0 && !ReadOptions(data.Slice(44, 64), options)))
        {
            return false;
        }

        packet = new DhcpPacket
        {
            IsReply = data[0] == 2,
            TransactionId = BinaryPrimitives.ReadUInt32BigEndian(data[4..]),
            HardwareAddress = data.Slice(28, Math.Min((int)data[2], 16)).ToArray(),
            ClientAddress = new IPAddress(data.Slice(12, 4)),
            YourAddress = new IPAddress(data.Slice(16, 4)),
            NextServer = new IPAddress(data.Slice(20, 4)),
            ServerNameField = (overload & 2) != 0 ? string.Empty : Terminated(data.Slice(44, 64)),
            FileField = (overload & 1) != 0 ? string.Empty : Terminated(data.Slice(108, 128)),
            Options = options,
        };
        return true;
    }

    private static bool ReadOptions(ReadOnlySpan<byte> data, Dictionary<byte, byte[]> options)
    {
        for (var i = 0; i < data.Length;)
        {
            var code = data[i++];
            if (code == 0)
            {
                continue;
            }

            if (code == 255)
            {
                break;
            }

            if (i >= data.Length || i + 1 + data[i] > data.Length)
            {
                return false;
            }

            var value = data.Slice(i + 1, data[i]).ToArray();
            i += 1 + value.Length;

            // Une option longue est découpée en plusieurs morceaux de même code (RFC 3396).
            options[code] = options.TryGetValue(code, out var previous) ? [.. previous, .. value] : value;
        }

        return true;
    }

    private IPAddress? Address(byte code) => Options.TryGetValue(code, out var value) && value.Length == 4 ? new IPAddress(value) : null;

    private string? Text(byte code) => Options.TryGetValue(code, out var value) ? Terminated(value) : null;

    private static string Terminated(ReadOnlySpan<byte> data)
    {
        var end = data.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? data : data[..end]);
    }
}
