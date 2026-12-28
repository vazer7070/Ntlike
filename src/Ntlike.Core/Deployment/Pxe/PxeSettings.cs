using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Linux.Deployment.Network;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Deployment.Pxe;

/// <summary>Réseau IPv4 d'une étendue DHCP.</summary>
/// <param name="Network">Adresse du réseau.</param>
/// <param name="Mask">Masque.</param>
public sealed record PxeNetwork(IPAddress Network, IPAddress Mask)
{
    /// <summary>Longueur du préfixe (24 pour 255.255.255.0).</summary>
    public int PrefixLength => (int)uint.PopCount(ToUInt32(Mask));

    public bool Contains(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork && (ToUInt32(address) & ToUInt32(Mask)) == ToUInt32(Network);

    /// <summary>Réseau qui contient <paramref name="address"/>, ou null si l'adresse ou le masque n'est pas valide.</summary>
    public static PxeNetwork? Of(string? address, string? mask)
    {
        if (ParseIPv4(address) is not { } ip || ParseIPv4(mask) is not { } netmask || !IsMask(netmask))
        {
            return null;
        }

        return new PxeNetwork(FromUInt32(ToUInt32(ip) & ToUInt32(netmask)), netmask);
    }

    /// <summary>Adresse IPv4 écrite en quatre nombres décimaux, ou null.</summary>
    public static IPAddress? ParseIPv4(string? value)
    {
        var parts = value?.Trim().Split('.');
        return parts is { Length: 4 }
            && parts.All(p => p.Length is > 0 and <= 3 && p.All(char.IsAsciiDigit) && (p.Length == 1 || p[0] != '0') && int.Parse(p, CultureInfo.InvariantCulture) <= 255)
            ? IPAddress.Parse(value!.Trim())
            : null;
    }

    /// <summary>Masque continu, de /1 à /31.</summary>
    public static bool IsMask(IPAddress mask)
    {
        var inverted = ~ToUInt32(mask);
        return inverted != 0 && inverted != uint.MaxValue && (inverted & (inverted + 1)) == 0;
    }

    internal static uint ToUInt32(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
    }

    private static IPAddress FromUInt32(uint value) => new([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);
}

/// <summary>Plage d'adresses d'une configuration DHCP complète.</summary>
public sealed record PxeRange(IPAddress Start, IPAddress End, IPAddress? Gateway, IReadOnlyList<IPAddress> DnsServers);

/// <summary>Paramètres des configurations DHCP, sans dépendance au preset.</summary>
/// <param name="Server">Adresse IPv4 du serveur TFTP, ou son nom s'il reste à résoudre (<see cref="IsResolved"/>).</param>
/// <param name="BootFiles">Fichiers de démarrage.</param>
public sealed record PxeSettings(string Server, PxeBootFiles BootFiles)
{
    /// <summary>Texte laissé à la place de l'adresse d'un serveur à résoudre.</summary>
    public const string ServerPlaceholder = "SERVEUR_PXE";

    /// <summary>Texte laissé à la place du réseau, déduit de l'adresse d'un serveur à résoudre.</summary>
    public const string NetworkPlaceholder = "RESEAU_PXE";

    /// <summary>Étendue ; null = toutes.</summary>
    public PxeNetwork? Network { get; init; }

    /// <summary>Masque du réseau déduit du serveur quand <see cref="Network"/> est null.</summary>
    public string Mask { get; init; } = "255.255.255.0";

    public PxeRange? Range { get; init; }

    /// <summary>Adresse web du démarrage HTTP, terminée par <c>/</c>, ou null.</summary>
    public string? HttpBootUrl { get; init; }

    /// <summary>iPXE servi par WDS ; null sans preset entier.</summary>
    public PxeWdsSettings? Wds { get; init; }

    /// <summary>Le serveur est donné par son adresse.</summary>
    public bool IsResolved => PxeNetwork.ParseIPv4(Server) is not null;

    /// <summary>Adresse écrite dans les fichiers.</summary>
    internal string ServerText => IsResolved ? Server : ServerPlaceholder;

    /// <summary>Réseau écrit dans la configuration proxyDHCP.</summary>
    internal string NetworkText => Network?.Network.ToString()
        ?? (IsResolved ? PxeNetwork.Of(Server, Mask)?.Network.ToString() : null)
        ?? NetworkPlaceholder;

    /// <summary>
    /// Serveur PXE du preset : <c>deployment.pxe.serverAddress</c>, sinon l'hôte de FOG s'il est activé ou si son adresse a été
    /// changée ; null s'il est inconnu.
    /// </summary>
    public static string? ServerOf(PxeOptions options, FogOptions? fog)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!string.IsNullOrWhiteSpace(options.ServerAddress))
        {
            return options.ServerAddress.Trim();
        }

        return fog is not null && FogServerAddress.TryParse(fog.ServerUrl, out var server)
            && (fog.Enabled || !string.Equals(server.Host, "fog-server", StringComparison.OrdinalIgnoreCase))
            ? server.Host
            : null;
    }

    /// <summary>
    /// Serveur PXE du preset ; pour WDS seul, qui donne ses propres fichiers, l'hôte du script iPXE suffit : celui de l'adresse choisie, ou de
    /// l'image Linux.
    /// </summary>
    internal static string? ServerOf(Preset preset)
    {
        var pxe = preset.Deployment.Pxe;
        var server = ServerOf(pxe, preset.Deployment.Fog);
        if (server is not null || pxe.DhcpServers != DhcpServerKinds.Wds)
        {
            return server;
        }

        var script = pxe.IpxeBootFile?.Trim() == PxeBootFiles.FogIpxe && LinuxNetworkSettings.IsRequested(preset) ? pxe.Linux.Url : pxe.IpxeBootFile;
        return IsHttpUrl(script) && new Uri(script!.Trim()) is { HostNameType: UriHostNameType.Dns or UriHostNameType.IPv4 } address ? address.Host : null;
    }

    /// <summary>Paramètres du preset, ou null si le serveur est inconnu.</summary>
    public static PxeSettings? FromPreset(PxeOptions options, FogOptions? fog) => ServerOf(options, fog) is { } server ? Create(options, server) : null;

    private static PxeSettings Create(PxeOptions options, string server)
    {
        var network = PxeNetwork.Of(options.Subnet, options.SubnetMask);
        PxeRange? range = null;
        if (network is not null && PxeNetwork.ParseIPv4(options.RangeStart) is { } start && PxeNetwork.ParseIPv4(options.RangeEnd) is { } end)
        {
            range = new PxeRange(start, end, PxeNetwork.ParseIPv4(options.Gateway), (options.DnsServers ?? []).Select(PxeNetwork.ParseIPv4).OfType<IPAddress>().ToList());
        }

        var http = IsHttpUrl(options.HttpBootUrl) ? options.HttpBootUrl!.Trim().TrimEnd('/') + "/" : null;
        return new PxeSettings(server, PxeBootFiles.FromPreset(options))
        {
            Network = network,
            Mask = PxeNetwork.ParseIPv4(options.SubnetMask) is { } mask && PxeNetwork.IsMask(mask) ? mask.ToString() : "255.255.255.0",
            Range = range,
            HttpBootUrl = http,
        };
    }

    /// <summary>
    /// Paramètres du preset ; sans serveur FOG, le script d'une image Linux installée par le réseau (<c>deployment.pxe.linux</c>) remplace la
    /// seconde étape par défaut, qui est celle de FOG.
    /// </summary>
    public static PxeSettings? FromPreset(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var (pxe, fog) = (preset.Deployment.Pxe, preset.Deployment.Fog);
        if (ServerOf(preset) is not { } server)
        {
            return null;
        }

        var settings = Create(pxe, server);
        if (!fog.Enabled && LinuxNetworkSettings.IsRequested(preset) && pxe.IpxeBootFile?.Trim() == PxeBootFiles.FogIpxe
            && LinuxNetworkSettings.FromPreset(preset, string.Empty, p => p) is { } linux)
        {
            settings = settings with { BootFiles = settings.BootFiles with { Ipxe = linux.ScriptUrl } };
        }

        return settings with { Wds = PxeWdsSettings.FromPreset(preset, settings) };
    }

    internal static bool IsHttpUrl(string? value) =>
        Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && uri.Host.Length > 0 && uri.Query.Length == 0 && value!.Trim().All(c => c is > ' ' and <= '~' and not '"' and not '\\');

    /// <summary>
    /// Nom de fichier de démarrage représentable : 1 à 255 caractères imprimables, sans guillemet double (les trois formats de
    /// configuration l'écrivent entre guillemets).
    /// </summary>
    internal static bool IsBootFile(string value) => value.Trim() is { Length: > 0 and <= 255 } text && !text.Any(c => char.IsControl(c) || c == '"');
}
