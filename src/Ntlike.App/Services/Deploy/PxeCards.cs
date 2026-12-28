using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Ntlike.Core.Deployment.Pxe;

namespace Ntlike.App.Services.Deploy;

/// <summary>Carte réseau de cet ordinateur et son adresse IPv4.</summary>
public sealed record PxeCard(string Name, IPAddress Address)
{
    public string Label => $"{Name} ({Address})";
}

/// <summary>Cartes réseau du diagnostic PXE.</summary>
public class PxeCards(IPxeProbeNetwork network)
{
    /// <summary>Cartes actives qui ont une adresse IPv4.</summary>
    public virtual IReadOnlyList<PxeCard> List()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(c => c.OperationalStatus == OperationalStatus.Up && c.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .SelectMany(c => c.GetIPProperties().UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(a => new PxeCard(c.Name, a.Address)))
                .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    /// <summary>Accès réseau du diagnostic, limité à une carte ; null = toutes.</summary>
    public virtual IPxeProbeNetwork Open(PxeCard? card) => card is null ? network : new PxeCardNetwork(network, card.Address);
}

/// <summary>
/// Diagnostic par une seule carte : les demandes DHCP partent de son adresse. Les transferts suivent les routes du système. Aucune
/// adresse n'est demandée au serveur DHCP.
/// </summary>
internal sealed class PxeCardNetwork(IPxeProbeNetwork inner, IPAddress card) : IPxeProbeNetwork
{
    private const int ConnectionReset = unchecked((int)0x9800000C);

    /// <summary>Ports et destination, modifiables pour les tests.</summary>
    internal int ClientPort { get; init; } = 68;

    internal IPEndPoint Servers { get; init; } = new(IPAddress.Broadcast, 67);

    public async Task<IReadOnlyList<PxeOffer>> DiscoverAsync(IReadOnlyList<PxeProbeClient> clients, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(clients);
        using var socket = Open();
        var hardware = HardwareAddress();
        var first = (uint)Random.Shared.Next();
        var requests = clients.Select((client, i) => (Id: unchecked(first + (uint)i), Client: client)).ToDictionary(r => r.Id, r => r.Client);
        var offers = new List<PxeOffer>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(timeout);
        var receiving = ReceiveAsync(socket, requests, offers, stop.Token);

        // Deux envois : un serveur ou un commutateur peut perdre le premier.
        for (var attempt = 0; attempt < 2 && !stop.IsCancellationRequested; attempt++)
        {
            foreach (var (id, client) in requests)
            {
                await socket.SendAsync(DhcpPacket.ForClient(client, id, hardware).ToBytes(), Servers, cancellationToken).ConfigureAwait(false);
            }

            await Task.WhenAny(receiving, Task.Delay(timeout / 2, cancellationToken)).ConfigureAwait(false);
        }

        await receiving.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return offers;
    }

    public Task<PxeOffer?> RequestBootServerAsync(PxeOffer offer, TimeSpan timeout, CancellationToken cancellationToken) =>
        inner.RequestBootServerAsync(offer, timeout, cancellationToken);

    public Task<PxeFileResult> ReadTftpAsync(string server, string file, TimeSpan timeout, CancellationToken cancellationToken) =>
        inner.ReadTftpAsync(server, file, timeout, cancellationToken);

    public Task<PxeFileResult> ReadHttpAsync(Uri address, string? pinnedCaFingerprint, TimeSpan timeout, CancellationToken cancellationToken) =>
        inner.ReadHttpAsync(address, pinnedCaFingerprint, timeout, cancellationToken);

    public Task<IReadOnlyList<IPAddress>> ResolveAsync(string server, CancellationToken cancellationToken) => inner.ResolveAsync(server, cancellationToken);

    private UdpClient Open()
    {
        var socket = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        try
        {
            // Le client DHCP de Windows tient déjà ce port.
            socket.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            if (OperatingSystem.IsWindows())
            {
                // Un port fermé sur une machine ne doit pas interrompre l'écoute des autres.
                socket.Client.IOControl(ConnectionReset, [0, 0, 0, 0], null);
            }

            socket.Client.Bind(new IPEndPoint(card, ClientPort));
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task ReceiveAsync(UdpClient socket, Dictionary<uint, PxeProbeClient> requests, List<PxeOffer> offers, CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                var received = await socket.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                if (!DhcpPacket.TryParse(received.Buffer, out var packet) || !packet.IsReply || !requests.TryGetValue(packet.TransactionId, out var client))
                {
                    continue;
                }

                var offer = new PxeOffer(client, received.RemoteEndPoint.Address, packet);
                if (!offers.Any(o => o.Client == client && o.Server == offer.Server && o.Packet.BootFile == packet.BootFile && o.Packet.BootServer == packet.BootServer))
                {
                    offers.Add(offer);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException)
            {
                // Message d'erreur du réseau pour un envoi précédent : l'écoute continue.
            }
        }
    }

    /// <summary>
    /// Adresse du poste simulé : dérivée de celle de la carte et marquée « administrée localement ». Le bail de cet ordinateur
    /// n'est pas touché.
    /// </summary>
    private byte[] HardwareAddress()
    {
        // La boucle locale n’a pas d’adresse Ethernet. Employer directement la valeur de repli.
        var own = IPAddress.IsLoopback(card) ? null : NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(c => c.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(card)))?.GetPhysicalAddress().GetAddressBytes();
        own = own is { Length: 6 } ? own : [0, 0, 0, 0x4E, 0x54, 0x4C];
        return [(byte)((own[0] | 2) & 0xFE), .. own[1..5], (byte)(own[5] ^ 0x5A)];
    }
}
