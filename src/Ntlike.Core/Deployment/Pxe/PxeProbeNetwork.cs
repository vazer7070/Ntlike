using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Ntlike.Core.Deployment.Fog;

namespace Ntlike.Core.Deployment.Pxe;

/// <summary>Accès réseau réel du diagnostic (DHCP, TFTP, HTTP). Aucune adresse n'est demandée au serveur DHCP.</summary>
public sealed class PxeProbeNetwork : IPxeProbeNetwork
{
    private const int HeadLength = 65536;
    private const long MaxFileLength = 256L * 1024 * 1024;

    /// <summary>Taille de bloc demandée : la plus grande qui tient dans une trame Ethernet.</summary>
    private const int RequestedBlockSize = 1468;

    /// <summary>Port 68 ; modifiable pour les tests.</summary>
    internal int ClientPort { get; init; } = 68;

    internal int ServerPort { get; init; } = 67;

    internal int BootServerPort { get; init; } = 4011;

    internal int TftpPort { get; init; } = 69;

    /// <summary>Destination des demandes ; modifiable pour les tests.</summary>
    internal IPAddress Broadcast { get; init; } = IPAddress.Broadcast;

    public async Task<IReadOnlyList<PxeOffer>> DiscoverAsync(IReadOnlyList<PxeProbeClient> clients, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(clients);
        var sockets = new List<UdpClient>();
        var offers = new List<PxeOffer>();
        SocketException? failure = null;
        try
        {
            foreach (var address in LocalAddresses())
            {
                try
                {
                    sockets.Add(Open(address, ClientPort));
                }
                catch (SocketException ex)
                {
                    failure = ex;
                }
            }

            if (sockets.Count == 0)
            {
                throw failure ?? new SocketException((int)SocketError.NetworkDown);
            }

            var hardware = ProbeAddress();
            var first = (uint)Random.Shared.Next();
            var transactions = clients.Select((client, i) => (Id: unchecked(first + (uint)i), Client: client)).ToDictionary(t => t.Id, t => t.Client);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stop.CancelAfter(timeout);
            var sent = false;
            var receivers = sockets.Select(s => ReceiveAsync(s, transactions, offers, stop.Token)).ToList();

            // Un serveur DHCP peut ignorer la première demande (contrôle de conflit, port de commutateur qui s'ouvre) : deux envois.
            for (var attempt = 0; attempt < 2 && !stop.IsCancellationRequested; attempt++)
            {
                foreach (var (id, client) in transactions)
                {
                    var data = DhcpPacket.ForClient(client, id, hardware).ToBytes();
                    foreach (var socket in sockets)
                    {
                        try
                        {
                            await socket.SendAsync(data, new IPEndPoint(Broadcast, ServerPort), cancellationToken).ConfigureAwait(false);
                            sent = true;
                        }
                        catch (SocketException ex)
                        {
                            // Carte sans route de diffusion : les autres suffisent.
                            failure = ex;
                        }
                    }
                }

                await Task.Delay(timeout / 2, stop.Token).ContinueWith(static _ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).ConfigureAwait(false);
            }

            await Task.WhenAll(receivers).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return sent || failure is null ? offers : throw failure;
        }
        finally
        {
            foreach (var socket in sockets)
            {
                socket.Dispose();
            }
        }
    }

    public async Task<PxeOffer?> RequestBootServerAsync(PxeOffer offer, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(offer);
        var server = new IPEndPoint(offer.From, BootServerPort);
        using var socket = new UdpClient(AddressFamily.InterNetwork);
        socket.Connect(server);
        var local = ((IPEndPoint)socket.Client.LocalEndPoint!).Address;
        var request = DhcpPacket.ForClient(offer.Client, offer.Packet.TransactionId, ProbeAddress(), DhcpMessageType.Request)
            .With(local, offer.Packet.FirstBootItem is { } item ? [(43, [71, 4, (byte)(item >> 8), (byte)item, 0, 0, 255])] : []);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(timeout);
        try
        {
            await socket.SendAsync(request.ToBytes(), stop.Token).ConfigureAwait(false);
            while (true)
            {
                var received = await socket.ReceiveAsync(stop.Token).ConfigureAwait(false);
                if (DhcpPacket.TryParse(received.Buffer, out var packet) && packet.IsReply && packet.TransactionId == request.TransactionId)
                {
                    return new PxeOffer(offer.Client, received.RemoteEndPoint.Address, packet);
                }
            }
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public Task<PxeFileResult> ReadTftpAsync(string server, string file, TimeSpan timeout, CancellationToken cancellationToken) =>
        ReadTftpAsync(server, file, null, timeout, cancellationToken);

    /// <summary>Lit un fichier entier ; un échec est dans <see cref="PxeFileResult.Error"/> ou <see cref="PxeFileResult.TimedOut"/>.</summary>
    /// <param name="server">Serveur TFTP.</param>
    /// <param name="file">Fichier.</param>
    /// <param name="content">Reçoit le contenu ; null = seul le début est gardé.</param>
    /// <param name="timeout">Durée maximale.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task<PxeFileResult> ReadTftpAsync(string server, string file, Stream? content, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var result = new PxeFileResult($"tftp://{server}/{file.TrimStart('/')}");
        try
        {
            return await ReadTftpAsync(result, server, file, content, timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException ex)
        {
            // Aucune route vers ce serveur : les autres points restent vérifiés.
            return result with { Error = ex.Message };
        }
    }

    private async Task<PxeFileResult> ReadTftpAsync(PxeFileResult result, string server, string file, Stream? content, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var addresses = await ResolveAsync(server, cancellationToken).ConfigureAwait(false);
        if (addresses.Count == 0)
        {
            return result with { Error = "nom de serveur introuvable." };
        }

        using var socket = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        IgnoreUnreachable(socket);
        var remote = new IPEndPoint(addresses[0], TftpPort);
        var packet = TftpPacket.ReadRequest(file, RequestedBlockSize);
        var blockSize = 512;
        long size = 0;
        ushort expected = 1;
        var connected = false;
        var attempts = 0;
        var head = new MemoryStream();
        var clock = Stopwatch.StartNew();
        await socket.SendAsync(packet, remote, cancellationToken).ConfigureAwait(false);
        while (clock.Elapsed < timeout)
        {
            UdpReceiveResult received;
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                wait.CancelAfter(TimeSpan.FromSeconds(1));
                try
                {
                    received = await socket.ReceiveAsync(wait.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    if (++attempts >= 5)
                    {
                        return result with { TimedOut = true, Duration = clock.Elapsed };
                    }

                    await socket.SendAsync(packet, remote, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                catch (SocketException ex)
                {
                    return result with { Error = ex.Message, Duration = clock.Elapsed };
                }
            }

            // Le serveur répond depuis un port neuf, qui identifie le transfert.
            if (!received.RemoteEndPoint.Address.Equals(remote.Address) || (connected && received.RemoteEndPoint.Port != remote.Port))
            {
                continue;
            }

            switch (TftpPacket.OperationOf(received.Buffer))
            {
                case TftpOperation.Error:
                    var (code, message) = TftpPacket.Error(received.Buffer);
                    return result with { Error = $"erreur {code} {message}".TrimEnd(), Duration = clock.Elapsed };
                case TftpOperation.OptionAcknowledge when size == 0 && expected == 1:
                    if (TftpPacket.Options(received.Buffer).TryGetValue("blksize", out var text) && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var agreed) && agreed is >= 8 and <= RequestedBlockSize)
                    {
                        blockSize = agreed;
                    }

                    remote = received.RemoteEndPoint;
                    connected = true;
                    packet = TftpPacket.Acknowledge(0);
                    break;
                case TftpOperation.Data:
                    remote = received.RemoteEndPoint;
                    connected = true;
                    if (TftpPacket.Block(received.Buffer) != expected)
                    {
                        continue;
                    }

                    attempts = 0;
                    var data = received.Buffer.AsMemory(4);
                    size += data.Length;
                    if (content is not null)
                    {
                        await content.WriteAsync(data, cancellationToken).ConfigureAwait(false);
                    }

                    if (head.Length < HeadLength)
                    {
                        head.Write(data.Span[..(int)Math.Min(data.Length, HeadLength - head.Length)]);
                    }

                    packet = TftpPacket.Acknowledge(expected);
                    expected++;
                    if (data.Length < blockSize || size > MaxFileLength)
                    {
                        await socket.SendAsync(size > MaxFileLength ? TftpPacket.Abort() : packet, remote, cancellationToken).ConfigureAwait(false);
                        return result with { Size = size, Duration = clock.Elapsed, BlockSize = blockSize, Head = head.ToArray() };
                    }

                    break;
                default:
                    continue;
            }

            await socket.SendAsync(packet, remote, cancellationToken).ConfigureAwait(false);
        }

        await socket.SendAsync(TftpPacket.Abort(), remote, cancellationToken).ConfigureAwait(false);
        return size == 0
            ? result with { TimedOut = true, Duration = clock.Elapsed }
            : result with { Error = $"interrompu après {timeout.TotalSeconds.ToString("0", CultureInfo.InvariantCulture)} s.", Size = size, Duration = clock.Elapsed };
    }

    public async Task<PxeFileResult> ReadHttpAsync(Uri address, string? pinnedCaFingerprint, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);
        var result = new PxeFileResult(address.AbsoluteUri);
        DateTimeOffset? expires = null;
        var privateCertificate = false;
        RemoteCertificateValidationCallback? pinned = null;
        if (address.Scheme == Uri.UriSchemeHttps && FogCertificatePinning.TryNormalizeFingerprint(pinnedCaFingerprint, out var fingerprint))
        {
            // Un serveur ne présente pas sa racine : elle est lue sur FOG, puis comparée à l'empreinte.
            pinned = FogCertificatePinning.CreateCallback(fingerprint, await ReadRootAsync(address, fingerprint, timeout, cancellationToken).ConfigureAwait(false));
        }

        // Le certificat est noté, jamais accepté d'office : hors des autorités du système, seule l'empreinte de FOG l'autorise.
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (sender, certificate, chain, errors) =>
                {
                    if (certificate is X509Certificate2 leaf)
                    {
                        expires = leaf.NotAfter;
                    }

                    privateCertificate = errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors)
                        && chain?.ChainStatus.Any(s => s.Status is X509ChainStatusFlags.UntrustedRoot or X509ChainStatusFlags.PartialChain) == true;
                    return errors == SslPolicyErrors.None || pinned?.Invoke(sender, certificate, chain, errors) == true;
                },
            },
        };
        using var client = new HttpClient(handler) { Timeout = timeout };
        var clock = Stopwatch.StartNew();
        try
        {
            using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var head = new MemoryStream();
            var buffer = new byte[81920];
            long size = 0;
            int count;
            while (size < MaxFileLength && clock.Elapsed < timeout && (count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                size += count;
                if (head.Length < HeadLength)
                {
                    head.Write(buffer, 0, (int)Math.Min(count, HeadLength - head.Length));
                }
            }

            return result with
            {
                Size = size,
                Duration = clock.Elapsed,
                Head = head.ToArray(),
                StatusCode = (int)response.StatusCode,
                Error = response.IsSuccessStatusCode ? null : $"code HTTP {(int)response.StatusCode}.",
                CertificateExpires = expires,
                PrivateCertificate = privateCertificate,
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return result with { TimedOut = true, Duration = clock.Elapsed, CertificateExpires = expires, PrivateCertificate = privateCertificate };
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            var refused = ex.InnerException is SocketException;
            return result with
            {
                TimedOut = refused,
                Error = refused ? null : privateCertificate ? "certificat d'une autorité inconnue de ce poste." : (ex.InnerException ?? ex).Message,
                Duration = clock.Elapsed,
                CertificateExpires = expires,
                PrivateCertificate = privateCertificate,
            };
        }
    }

    /// <summary>Racine publiée par le FOG qui sert <paramref name="address"/>, ou null si elle est absente ou d'une autre empreinte.</summary>
    private static async Task<X509Certificate2?> ReadRootAsync(Uri address, string fingerprint, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var path = address.AbsolutePath;
        var service = path.IndexOf("/service/", StringComparison.OrdinalIgnoreCase);
        if (!FogServerAddress.TryParse(address.GetLeftPart(UriPartial.Authority) + (service > 0 ? path[..service] : string.Empty), out var server))
        {
            return null;
        }

        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = static (_, _, _, _) => true },
        };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            return await FogApiClient.DownloadPinnedCaAsync(server, fingerprint, handler, limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FogCertificateException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string server, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(server);
        if (IPAddress.TryParse(server, out var address))
        {
            return [address];
        }

        try
        {
            return await Dns.GetHostAddressesAsync(server, AddressFamily.InterNetwork, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException)
        {
            return [];
        }
    }

    private static async Task ReceiveAsync(UdpClient socket, Dictionary<uint, PxeProbeClient> transactions, List<PxeOffer> offers, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            UdpReceiveResult received;
            try
            {
                received = await socket.ReceiveAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }

            if (!DhcpPacket.TryParse(received.Buffer, out var packet) || !packet.IsReply || !transactions.TryGetValue(packet.TransactionId, out var client))
            {
                continue;
            }

            var offer = new PxeOffer(client, received.RemoteEndPoint.Address, packet);
            lock (offers)
            {
                if (!offers.Any(o => o.Client == client && o.Server == offer.Server && o.Packet.BootFile == packet.BootFile && o.Packet.BootServer == packet.BootServer))
                {
                    offers.Add(offer);
                }
            }
        }
    }

    private static UdpClient Open(IPAddress address, int port)
    {
        var client = new UdpClient { ExclusiveAddressUse = false, EnableBroadcast = true };
        try
        {
            // Le service client DHCP de Windows tient déjà ce port : l'adresse est partagée, et chacun reçoit les diffusions.
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            IgnoreUnreachable(client);
            client.Client.Bind(new IPEndPoint(address, port));
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>Windows signale un port fermé sur la réception suivante (WSAECONNRESET) : sans intérêt ici.</summary>
    private static void IgnoreUnreachable(UdpClient client)
    {
        if (OperatingSystem.IsWindows())
        {
            const int SioUdpConnectionReset = unchecked((int)0x9800000C);
            client.Client.IOControl(SioUdpConnectionReset, [0, 0, 0, 0], null);
        }
    }

    /// <summary>Une adresse par carte active ; hors Windows, une socket liée à une adresse ne reçoit pas les diffusions.</summary>
    private static IReadOnlyList<IPAddress> LocalAddresses()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [IPAddress.Any];
        }

        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(i => i.OperationalStatus == OperationalStatus.Up && i.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Select(i => i.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address)
            .OfType<IPAddress>()
            .ToList();
    }

    /// <summary>
    /// Adresse matérielle du poste simulé : dérivée de celle de ce poste et marquée « administrée localement », donc toujours la
    /// même. Le serveur DHCP propose ainsi une seule adresse, sans toucher au bail de ce poste.
    /// </summary>
    private static byte[] ProbeAddress()
    {
        var own = NetworkInterface.GetAllNetworkInterfaces()
            .Where(i => i.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(i => i.GetPhysicalAddress().GetAddressBytes())
            .FirstOrDefault(a => a.Length == 6 && a.Any(b => b != 0)) ?? [0, 0, 0, 0x4E, 0x54, 0x4C];
        return [(byte)((own[0] | 2) & 0xFE), .. own[1..5], (byte)(own[5] ^ 0x5A)];
    }
}
