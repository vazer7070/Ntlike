using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Network;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Carte réseau (<c>linux.network.interfaces</c>).</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.LinuxInterfaceView</c>.</remarks>
public sealed class LinuxInterfaceViewModel : LinuxRowViewModel<LinuxInterface>
{
    public LinuxInterfaceViewModel(LinuxInterface item, AdditionServices services)
        : base(item, services, "linux.network.interfaces")
    {
        Match = Field("match", "Carte", () => Item.Match, v => Item.Match = v ?? string.Empty, "en*", toolTip: "Nom, motif ou adresse MAC");
        Addresses = Words("addresses", "Adresses fixes", () => Item.Addresses, "192.168.1.10/24");
        Gateways = Words("gateways", "Passerelles", () => Item.Gateways, "192.168.1.1");
        DnsServers = Words("dnsServers", "Serveurs DNS", () => Item.DnsServers, "192.168.1.2");
        SearchDomains = Words("searchDomains", "Domaines de recherche", () => Item.SearchDomains, "contoso.com");
        Mtu = Number("mtu", "MTU", () => Item.Mtu, v => Item.Mtu = v, "1500");
        Vlan = Number("vlan", "VLAN", () => Item.Vlan, v => Item.Vlan = v, "Aucun");
    }

    /// <summary>« Automatique », ou les adresses fixes.</summary>
    public override string Kind => (Item.Dhcp, Item.Addresses.Count) switch
    {
        (true, 0) => "Automatique",
        (true, _) => "Automatique, " + string.Join(", ", Item.Addresses),
        (false, 0) => "Aucune",
        _ => string.Join(", ", Item.Addresses),
    };

    public override string Extra => Item.Vlan is { } vlan ? $"VLAN {vlan}" : string.Empty;

    public TextFieldViewModel Match { get; }

    public bool Dhcp
    {
        get => Item.Dhcp;
        set => Set(Item.Dhcp, value, v => Item.Dhcp = v);
    }

    public TextFieldViewModel Addresses { get; }

    public TextFieldViewModel Gateways { get; }

    public TextFieldViewModel DnsServers { get; }

    public TextFieldViewModel SearchDomains { get; }

    public TextFieldViewModel Mtu { get; }

    public TextFieldViewModel Vlan { get; }

    public bool WakeOnLan
    {
        get => Item.WakeOnLan;
        set => Set(Item.WakeOnLan, value, v => Item.WakeOnLan = v);
    }

    protected override string? NameText => Item.Match;

    protected override void Put(LinuxOptions options, LinuxInterface item) => options.Network.Interfaces.Add(item);
}
