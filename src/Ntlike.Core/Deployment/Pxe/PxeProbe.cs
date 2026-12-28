using System.Net;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Deployment.Pxe;

/// <summary>Poste simulé par le diagnostic.</summary>
/// <param name="Name">Libellé.</param>
/// <param name="Architecture">Option 93.</param>
/// <param name="IsIpxe">Seconde étape : iPXE déjà chargé.</param>
/// <param name="Http">Démarrage HTTP.</param>
public sealed record PxeProbeClient(string Name, int Architecture, bool IsIpxe = false, bool Http = false)
{
    public static PxeProbeClient Bios { get; } = new("BIOS", 0);

    public static PxeProbeClient UefiX64 { get; } = new("UEFI x64", 7);

    public static PxeProbeClient UefiX86 { get; } = new("UEFI 32 bits", 6);

    public static PxeProbeClient UefiArm64 { get; } = new("UEFI ARM64", 11);

    public static PxeProbeClient Ipxe { get; } = new("iPXE", 7, IsIpxe: true);

    public static PxeProbeClient HttpX64 { get; } = new("HTTP x64", 16, Http: true);

    /// <summary>Type de poste.</summary>
    public PxeClientKind Kind => IsIpxe ? PxeClientKind.Ipxe : PxeClientType.FromArchitecture(Architecture)?.Kind ?? PxeClientKind.UefiX64;
}

/// <summary>Paramètres du diagnostic.</summary>
public sealed record PxeProbeOptions
{
    /// <summary>Postes simulés.</summary>
    public IReadOnlyList<PxeProbeClient> Clients { get; init; } = [PxeProbeClient.Bios, PxeProbeClient.UefiX64, PxeProbeClient.Ipxe];

    /// <summary>Serveur TFTP attendu (nom ou adresse) ; null = celui que le DHCP annonce.</summary>
    public string? ExpectedServer { get; init; }

    /// <summary>Script web de FOG ; null = celui que nomme <c>default.ipxe</c>.</summary>
    public Uri? BootScript { get; init; }

    /// <summary>Empreinte SHA-256 de l'autorité de FOG, acceptée en plus des autorités du système.</summary>
    public string? PinnedCaFingerprint { get; init; }

    /// <summary>Attente des réponses DHCP.</summary>
    public TimeSpan DhcpTimeout { get; init; } = TimeSpan.FromSeconds(6);

    /// <summary>Durée maximale de la lecture d'un fichier.</summary>
    public TimeSpan TransferTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Paramètres d'après le preset : types de poste proposés, serveur, page <c>boot.php</c> de FOG.</summary>
    public static PxeProbeOptions FromPreset(DeploymentOptions deployment)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        var pxe = deployment.Pxe;
        var files = PxeBootFiles.FromPreset(pxe);
        var clients = new List<PxeProbeClient>();
        foreach (var client in (PxeProbeClient[])[PxeProbeClient.Bios, PxeProbeClient.UefiX64, PxeProbeClient.UefiX86, PxeProbeClient.UefiArm64, PxeProbeClient.Ipxe])
        {
            if (files.For(client.Kind) is not null)
            {
                clients.Add(client);
            }
        }

        if (pxe.Enabled && pxe.HttpBootUrl is not null && files.UefiX64 is not null)
        {
            clients.Add(PxeProbeClient.HttpX64);
        }

        var fog = deployment.Fog;
        return new PxeProbeOptions
        {
            Clients = clients,

            // WDS envoie son propre fichier : le serveur du preset n'est alors que celui du script iPXE.
            ExpectedServer = pxe.Enabled && pxe.DhcpServers.HasFlag(DhcpServerKinds.Wds) ? null : PxeSettings.ServerOf(pxe, fog),
            BootScript = fog.Enabled && Fog.FogServerAddress.TryParse(fog.ServerUrl, out var server) ? new Uri(server.WebRootUri.AbsoluteUri.TrimEnd('/') + "/service/ipxe/boot.php") : null,
            PinnedCaFingerprint = string.IsNullOrWhiteSpace(fog.CaFingerprint) ? null : fog.CaFingerprint,
        };
    }
}

/// <summary>Réponse DHCP reçue par un poste simulé.</summary>
/// <param name="Client">Poste.</param>
/// <param name="From">Adresse de l'expéditeur.</param>
/// <param name="Packet">Message.</param>
public sealed record PxeOffer(PxeProbeClient Client, IPAddress From, DhcpPacket Packet)
{
    /// <summary>Serveur, tel qu'il se nomme (option 54), sinon l'expéditeur.</summary>
    public string Server => (Packet.ServerIdentifier ?? From).ToString();
}

/// <summary>Résultat d'une lecture de fichier (TFTP ou HTTP).</summary>
/// <param name="Source">Adresse du fichier.</param>
public sealed record PxeFileResult(string Source)
{
    public long Size { get; init; }

    public TimeSpan Duration { get; init; }

    /// <summary>Taille de bloc TFTP négociée.</summary>
    public int BlockSize { get; init; }

    /// <summary>Début du fichier.</summary>
    public byte[] Head { get; init; } = [];

    /// <summary>Motif de l'échec, ou null.</summary>
    public string? Error { get; init; }

    /// <summary>Aucune réponse du serveur.</summary>
    public bool TimedOut { get; init; }

    /// <summary>Code HTTP, ou 0.</summary>
    public int StatusCode { get; init; }

    /// <summary>Fin de validité du certificat du serveur.</summary>
    public DateTimeOffset? CertificateExpires { get; init; }

    /// <summary>Le certificat vient d'une autorité inconnue du système.</summary>
    public bool PrivateCertificate { get; init; }

    public bool Succeeded => Error is null && !TimedOut;
}

/// <summary>Accès réseau du diagnostic : sockets réels, ou réponses simulées dans les tests.</summary>
public interface IPxeProbeNetwork
{
    /// <summary>Diffuse une demande par poste et rend toutes les réponses reçues dans le délai.</summary>
    Task<IReadOnlyList<PxeOffer>> DiscoverAsync(IReadOnlyList<PxeProbeClient> clients, TimeSpan timeout, CancellationToken cancellationToken);

    /// <summary>Interroge le port 4011 d'un proxyDHCP ; null sans réponse.</summary>
    Task<PxeOffer?> RequestBootServerAsync(PxeOffer offer, TimeSpan timeout, CancellationToken cancellationToken);

    Task<PxeFileResult> ReadTftpAsync(string server, string file, TimeSpan timeout, CancellationToken cancellationToken);

    Task<PxeFileResult> ReadHttpAsync(Uri address, string? pinnedCaFingerprint, TimeSpan timeout, CancellationToken cancellationToken);

    Task<IReadOnlyList<IPAddress>> ResolveAsync(string server, CancellationToken cancellationToken);
}

/// <summary>
/// Diagnostic du démarrage réseau depuis l'ordinateur de l'administrateur : joue le rôle de chaque type de poste, sans jamais
/// demander d'adresse ni modifier un serveur, et rend un verdict par point vérifié.
/// </summary>
public sealed class PxeProbe(PxeProbeOptions options, IPxeProbeNetwork? network = null)
{
    private readonly IPxeProbeNetwork _network = network ?? new PxeProbeNetwork();

    /// <summary>Lance toutes les vérifications ; <paramref name="progress"/> reçoit chaque verdict dès qu'il est connu.</summary>
    public async Task<PxeReport> RunAsync(IProgress<PxeCheck>? progress = null, CancellationToken cancellationToken = default)
    {
        var checks = new List<PxeCheck>();
        void Add(IEnumerable<PxeCheck> items)
        {
            foreach (var item in items)
            {
                checks.Add(item);
                progress?.Report(item);
            }
        }

        IReadOnlyList<IPAddress> expected = options.ExpectedServer is { } name ? await _network.ResolveAsync(name, cancellationToken).ConfigureAwait(false) : [];
        if (options.ExpectedServer is not null && expected.Count == 0)
        {
            Add([PxeDiagnostic.Unresolved(options.ExpectedServer)]);
        }

        List<PxeOffer>? all = null;
        try
        {
            var offers = await _network.DiscoverAsync(options.Clients, options.DhcpTimeout, cancellationToken).ConfigureAwait(false);
            all = offers.ToList();
            var unreachable = new HashSet<IPAddress>();
            foreach (var proxy in offers.Where(o => o.Packet is { AnnouncesBootServer: true, BootFile: null } && !o.Client.Http))
            {
                try
                {
                    if (await _network.RequestBootServerAsync(proxy, TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false) is { } answer)
                    {
                        all.Add(answer);
                    }
                }
                catch (System.Net.Sockets.SocketException ex)
                {
                    // Ce serveur répond à chaque poste simulé : une ligne suffit, et les autres réponses comptent toujours.
                    if (unreachable.Add(proxy.From))
                    {
                        Add([PxeDiagnostic.ProxyUnavailable(proxy.From, ex.Message)]);
                    }
                }
            }
        }
        catch (System.Net.NetworkInformation.NetworkInformationException ex)
        {
            Add([PxeDiagnostic.InterfacesUnavailable(ex.Message)]);
            return new PxeReport(checks, all ?? []);
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            Add([ex.SocketErrorCode is System.Net.Sockets.SocketError.AccessDenied or System.Net.Sockets.SocketError.AddressAlreadyInUse
                ? PxeDiagnostic.PortUnavailable(ex.Message)
                : PxeDiagnostic.NetworkUnavailable(ex.Message)]);
            return new PxeReport(checks, []);
        }

        Add(PxeDiagnostic.Servers(all, options.Clients));
        var targets = options.Clients.Select(c => PxeBootTarget.Select(c, all)).ToList();
        var chained = await FollowAutoexecAsync(targets, cancellationToken).ConfigureAwait(false);
        Add(PxeDiagnostic.Targets(targets, expected.Select(a => a.ToString()).ToList(), options.ExpectedServer));

        var script = options.BootScript;
        PxeFileResult? secureChain = null;
        foreach (var group in targets.Where(t => t.File is not null && t.Server is not null).GroupBy(t => (t.Server, t.File)))
        {
            var target = group.First();
            PxeFileResult file;
            if (target.HttpAddress is { } http)
            {
                file = await _network.ReadHttpAsync(http, options.PinnedCaFingerprint, options.TransferTimeout, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                file = await _network.ReadTftpAsync(target.Server!, target.File!, options.TransferTimeout, cancellationToken).ConfigureAwait(false);
            }

            Add(PxeDiagnostic.File(target, file));
            if (target == chained && PxeDiagnostic.ChainedAddress(file.Head) is { } next)
            {
                Add(PxeDiagnostic.File(target with { File = next.AbsoluteUri }, await _network.ReadHttpAsync(next, options.PinnedCaFingerprint, options.TransferTimeout, cancellationToken).ConfigureAwait(false)));
            }

            if (target.Client.IsIpxe && file.Succeeded)
            {
                script = PxeDiagnostic.ScriptAddress(file.Head) ?? script;
            }

            if (target.File!.Replace('\\', '/').Contains("secureboot/", StringComparison.OrdinalIgnoreCase) && file.Succeeded)
            {
                secureChain = file;
            }
        }

        if (script is not null)
        {
            var page = await _network.ReadHttpAsync(script, options.PinnedCaFingerprint, options.TransferTimeout, cancellationToken).ConfigureAwait(false);
            Add(PxeDiagnostic.Script(page, secureChain is not null, DateTimeOffset.UtcNow));
        }

        return new PxeReport(checks, all);
    }

    /// <summary>
    /// WDS donne le même programme à tous, iPXE compris : iPXE lit alors <c>autoexec.ipxe</c> à côté de lui, ou à la racine. Remplace dans
    /// <paramref name="targets"/> le fichier du poste iPXE par ce script, s'il existe, et rend ce poste.
    /// </summary>
    private async Task<PxeBootTarget?> FollowAutoexecAsync(List<PxeBootTarget> targets, CancellationToken cancellationToken)
    {
        var index = targets.FindIndex(t => t is { Client: { IsIpxe: true, Architecture: not 0 }, File: not null, Server: not null, HttpAddress: null }
            && targets.Any(o => !o.Client.IsIpxe && string.Equals(o.File, t.File, StringComparison.OrdinalIgnoreCase)));
        if (index < 0)
        {
            return null;
        }

        var target = targets[index];

        // iPXE ne sépare les dossiers que sur « / ».
        var folder = target.File![..(target.File!.LastIndexOf('/') + 1)];
        foreach (var file in new[] { folder + DeploymentLayout.PxeAutoexecFileName, DeploymentLayout.PxeAutoexecFileName }.Distinct(StringComparer.Ordinal))
        {
            var result = await _network.ReadTftpAsync(target.Server!, file, options.TransferTimeout, cancellationToken).ConfigureAwait(false);
            if (result.Succeeded && PxeDiagnostic.StartsWithIpxe(result.Head))
            {
                return targets[index] = target with { File = file };
            }
        }

        return null;
    }
}

/// <summary>Résultat du diagnostic.</summary>
/// <param name="Checks">Verdicts, dans l'ordre des vérifications.</param>
/// <param name="Offers">Toutes les réponses reçues.</param>
public sealed record PxeReport(IReadOnlyList<PxeCheck> Checks, IReadOnlyList<PxeOffer> Offers)
{
    /// <summary>Aucune vérification en échec.</summary>
    public bool Succeeded => Checks.All(c => c.Status != PxeCheckStatus.Error);
}
