using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security;
using Ntlike.Core.Presets;

namespace Ntlike.App.Services.Desktop;

/// <summary>Réglages réseau de l'ordinateur qui exécute NTLike, sous la forme de ceux du preset.</summary>
public interface ILocalNetwork
{
    /// <summary>Cartes connectées, à câble et Wi-Fi.</summary>
    IReadOnlyList<NetworkAdapterAddition> ReadCards();

    /// <summary>Proxy de l'utilisateur ; null s'il n'y en a pas.</summary>
    ProxyAddition? ReadProxy();

    /// <summary>Lecteurs réseau de l'utilisateur.</summary>
    IReadOnlyList<NetworkDriveAddition> ReadDrives();
}

/// <summary>Lit Windows ; les cartes sont lues aussi sur un autre système. Rien n'est modifié.</summary>
public sealed class LocalNetwork : ILocalNetwork
{
    private const string InternetSettings = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

    public IReadOnlyList<NetworkAdapterAddition> ReadCards() => Try<IReadOnlyList<NetworkAdapterAddition>>([], () => NetworkInterface.GetAllNetworkInterfaces()
        .Where(c => c.OperationalStatus == OperationalStatus.Up && c.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.Wireless80211)
        .Select(Read)
        .ToList());

    public ProxyAddition? ReadProxy() => Try<ProxyAddition?>(null, () =>
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using var policy = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\CurrentVersion\Internet Settings");
        var machine = policy?.GetValue("ProxySettingsPerUser") is 0;
        using var key = (machine ? Microsoft.Win32.Registry.LocalMachine : Microsoft.Win32.Registry.CurrentUser).OpenSubKey(InternetSettings);
        return key is null
            ? null
            : ToProxy(key.GetValue("ProxyEnable") is 1 ? key.GetValue("ProxyServer") as string : null, key.GetValue("ProxyOverride") as string, key.GetValue("AutoConfigURL") as string);
    });

    /// <summary>Lecteurs reconnectés à chaque session, puis ceux de cette session seulement.</summary>
    public IReadOnlyList<NetworkDriveAddition> ReadDrives() => Try<IReadOnlyList<NetworkDriveAddition>>([], () =>
    {
        var drives = new SortedDictionary<char, NetworkDriveAddition>();
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Network");
        foreach (var name in key?.GetSubKeyNames() ?? [])
        {
            using var drive = key!.OpenSubKey(name);
            if (name.Length == 1 && drive?.GetValue("RemotePath") is string { Length: > 0 } path)
            {
                Add(name[0], path, drive.GetValue("UserName") as string);
            }
        }

        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Network))
        {
            var path = new char[1024];
            var length = path.Length;
            if (WNetGetConnection(drive.Name[..2], path, ref length) == 0)
            {
                Add(drive.Name[0], new string(path).TrimEnd('\0'), account: null);
            }
        }

        return [.. drives.Values];

        void Add(char letter, string path, string? account) => drives.TryAdd(
            char.ToUpperInvariant(letter),
            new NetworkDriveAddition { Letter = char.ToUpperInvariant(letter).ToString(), Path = path, Account = string.IsNullOrWhiteSpace(account) ? null : account });
    });

    /// <summary>Proxy lu dans les réglages Internet ; null s'il n'y a rien.</summary>
    internal static ProxyAddition? ToProxy(string? server, string? exceptions, string? script) =>
        string.IsNullOrWhiteSpace(server) && string.IsNullOrWhiteSpace(script)
            ? null
            : new ProxyAddition
            {
                Server = string.IsNullOrWhiteSpace(server) ? null : server.Trim(),
                AutoConfigUrl = string.IsNullOrWhiteSpace(script) ? null : script.Trim(),
                Exceptions = string.IsNullOrWhiteSpace(server) ? [] : [.. (exceptions ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
            };

    private static NetworkAdapterAddition Read(NetworkInterface card)
    {
        var properties = card.GetIPProperties();
        var addresses = properties.UnicastAddresses
            // Windows ne garde que les adresses saisies : celles du serveur DHCP et du routeur sont redonnées à chaque poste.
            .Where(a => !a.Address.IsIPv6LinkLocal && !(OperatingSystem.IsWindows() && a is not { PrefixOrigin: PrefixOrigin.Manual }))
            .Select(a => $"{a.Address}/{a.PrefixLength.ToString(CultureInfo.InvariantCulture)}")
            .ToList();
        var dhcp = OperatingSystem.IsWindows() && card.Supports(NetworkInterfaceComponent.IPv4) && properties.GetIPv4Properties()?.IsDhcpEnabled == true;
        return Create(
            card.Name,
            card.GetPhysicalAddress().GetAddressBytes(),
            dhcp,
            addresses,
            properties.GatewayAddresses.Select(g => g.Address).Where(g => !dhcp || g.AddressFamily == AddressFamily.InterNetworkV6).Select(g => g.ToString().Split('%')[0]).Where(g => g is not ("0.0.0.0" or "::")).ToList(),
            FixedServers(card.Id),
            dhcp ? null : properties.DnsSuffix);
    }

    /// <summary>
    /// Ligne du preset. Avec une adresse fixe, la carte est désignée par son adresse MAC : les autres postes ne la prendront pas.
    /// </summary>
    internal static NetworkAdapterAddition Create(string name, byte[] mac, bool dhcp, List<string> addresses, List<string> gateways, List<string> servers, string? suffix) => new()
    {
        Match = addresses.Count > 0 && mac.Length == 6 ? string.Join('-', mac.Select(b => b.ToString("X2", CultureInfo.InvariantCulture))) : name,
        Dhcp = dhcp,
        Addresses = addresses,
        Gateways = addresses.Count > 0 ? gateways : [],
        DnsServers = servers,
        DnsSuffix = string.IsNullOrWhiteSpace(suffix) ? null : suffix,
    };

    /// <summary>Serveurs DNS choisis à la main ; ceux que donne le serveur DHCP n'en font pas partie.</summary>
    private static List<string> FixedServers(string id)
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        var servers = new List<string>();
        foreach (var service in new[] { "Tcpip", "Tcpip6" })
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{service}\Parameters\Interfaces\{id}");
            servers.AddRange((key?.GetValue("NameServer") as string ?? string.Empty).Split([',', ' '], StringSplitOptions.RemoveEmptyEntries));
        }

        return servers;
    }

    private static T Try<T>(T fallback, Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is NetworkInformationException or SecurityException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return fallback;
        }
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode, EntryPoint = "WNetGetConnectionW", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WNetGetConnection(string localName, [Out] char[] remoteName, ref int length);
}
