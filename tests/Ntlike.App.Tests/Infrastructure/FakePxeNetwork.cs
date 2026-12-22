using System.Net;
using System.Text;
using Ntlike.Core.Deployment.Pxe;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>Réseau du démarrage PXE donné par le test ; sans réglage, personne ne répond.</summary>
public sealed class FakePxeNetwork : IPxeProbeNetwork
{
    /// <summary>Noms connus et leur adresse.</summary>
    public Dictionary<string, string> Names { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Réponse DHCP à un type de poste ; null = aucune.</summary>
    public Func<PxeProbeClient, PxeOffer?>? Offer { get; set; }

    /// <summary>Taille de chaque fichier TFTP ; un fichier absent n'est pas ici.</summary>
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

    /// <summary>Le serveur TFTP ne répond pas.</summary>
    public bool Silent { get; set; }

    /// <summary>Attente avant toute réponse.</summary>
    public Func<CancellationToken, Task>? Delay { get; set; }

    public List<string> Requests { get; } = [];

    /// <summary>Réponse d'un serveur DHCP.</summary>
    public static PxeOffer Answer(PxeProbeClient client, string server, string? file, string? next = null)
    {
        var options = new Dictionary<byte, byte[]> { [53] = [2], [54] = IPAddress.Parse(server).GetAddressBytes() };
        if (file is not null)
        {
            options[67] = Encoding.ASCII.GetBytes(file + "\0");
        }

        return new PxeOffer(client, IPAddress.Parse(server), new DhcpPacket
        {
            IsReply = true,
            YourAddress = IPAddress.Parse("192.168.1.150"),
            NextServer = IPAddress.Parse(next ?? "0.0.0.0"),
            Options = options,
        });
    }

    public async Task<IReadOnlyList<PxeOffer>> DiscoverAsync(IReadOnlyList<PxeProbeClient> clients, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Requests.Add("dhcp " + string.Join(',', clients.Select(c => c.Name)));
        await WaitAsync(cancellationToken);
        return clients.Select(c => Offer?.Invoke(c)).OfType<PxeOffer>().ToList();
    }

    public Task<PxeOffer?> RequestBootServerAsync(PxeOffer offer, TimeSpan timeout, CancellationToken cancellationToken) => Task.FromResult<PxeOffer?>(null);

    public async Task<PxeFileResult> ReadTftpAsync(string server, string file, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Requests.Add($"tftp {server} {file}");
        await WaitAsync(cancellationToken);
        var source = $"tftp://{server}/{file}";
        return Silent ? new PxeFileResult(source) { TimedOut = true }
            : Files.TryGetValue(file, out var content) ? new PxeFileResult(source) { Size = content.Length, Head = content, BlockSize = 1468, Duration = TimeSpan.FromMilliseconds(40) }
            : new PxeFileResult(source) { Error = "File not found" };
    }

    public Task<PxeFileResult> ReadHttpAsync(Uri address, string? pinnedCaFingerprint, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);
        Requests.Add("http " + address);
        return Task.FromResult(new PxeFileResult(address.AbsoluteUri) { Error = "Connexion refusée" });
    }

    public Task<IReadOnlyList<IPAddress>> ResolveAsync(string server, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<IPAddress>>(IPAddress.TryParse(server, out var address) ? [address] : Names.TryGetValue(server, out var known) ? [IPAddress.Parse(known)] : []);

    private Task WaitAsync(CancellationToken cancellationToken) => Delay?.Invoke(cancellationToken) ?? Task.CompletedTask;
}
