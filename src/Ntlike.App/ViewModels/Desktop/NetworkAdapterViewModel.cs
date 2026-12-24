using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Carte réseau (<c>additions.networkAdapters</c>).</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Desktop.NetworkAdapterView</c>.</remarks>
public sealed class NetworkAdapterViewModel : AdditionRowViewModel
{
    private const string FirstCard = "Première carte connectée";

    private readonly NetworkAdapterAddition _item;

    public NetworkAdapterViewModel(NetworkAdapterAddition item, AdditionServices services)
        : base(services)
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        Match = Field("match", "Carte", () => _item.Match, v => _item.Match = v, FirstCard, toolTip: "Nom, motif ou adresse MAC");
        Computers = List("computers", "Postes", () => _item.Computers, "Tous", "Nom, numéro de série ou adresse MAC ; motifs acceptés", byWord: false);
        Addresses = List("addresses", "Adresses fixes", () => _item.Addresses, "192.168.1.10/24");
        Gateways = List("gateways", "Passerelles", () => _item.Gateways, "192.168.1.1");
        DnsServers = List("dnsServers", "Serveurs DNS", () => _item.DnsServers, "192.168.1.2");
        DnsSuffix = Field("dnsSuffix", "Suffixe DNS", () => _item.DnsSuffix, v => _item.DnsSuffix = v, "contoso.com");
        NewName = Field("newName", "Nouveau nom", () => _item.NewName, v => _item.NewName = v);
        Metric = Number("metric", "Métrique", () => _item.Metric, v => _item.Metric = v, "Automatique");
        Mtu = Number("mtu", "MTU", () => _item.Mtu, v => _item.Mtu = v, "1500");
        Vlan = Number("vlan", "VLAN", () => _item.Vlan, v => _item.Vlan = v, "Aucun");
    }

    /// <summary>Cas courants.</summary>
    public static IReadOnlyList<Choice<Func<object>>> Templates { get; } =
    [
        new(() => new NetworkAdapterAddition { Dhcp = false, Addresses = { "192.168.1.10/24" }, Gateways = { "192.168.1.1" }, DnsServers = { "192.168.1.1" } }, "Adresse fixe"),
        new(() => new NetworkAdapterAddition { Category = NetworkCategoryKind.Private }, "Réseau privé"),
        new(() => new NetworkAdapterAddition { Match = "*", DisableIpv6 = true }, "Sans IPv6"),
        new(() => new NetworkAdapterAddition { Match = "*", DisableNetBios = true }, "Sans NetBIOS"),
        new(() => new NetworkAdapterAddition { Match = "*", WakeOnLan = true }, "Réveil par le réseau"),
    ];

    public IReadOnlyList<Choice<NetworkCategoryKind>> Categories { get; } = Choices.ForEnum<NetworkCategoryKind>(c => c switch
    {
        NetworkCategoryKind.Private => "Privé",
        NetworkCategoryKind.Public => "Public",
        _ => "Inchangé",
    });

    public override object Model => _item;

    public override bool IsEnabled
    {
        get => _item.Enabled;
        set => Set(_item.Enabled, value, v => _item.Enabled = v);
    }

    /// <summary>« Automatique », ou les adresses fixes.</summary>
    public override string Kind => (_item.Dhcp, _item.Addresses.Count) switch
    {
        (true, 0) => "Automatique",
        (true, _) => "Automatique, " + string.Join(", ", _item.Addresses),
        (false, 0) => "Aucune",
        _ => string.Join(", ", _item.Addresses),
    };

    public override string Extra => _item.Computers.Count == 0 ? "Tous" : string.Join(", ", _item.Computers);

    public TextFieldViewModel Match { get; }

    public TextFieldViewModel Computers { get; }

    public bool Dhcp
    {
        get => _item.Dhcp;
        set => Set(_item.Dhcp, value, v => _item.Dhcp = v);
    }

    public TextFieldViewModel Addresses { get; }

    public TextFieldViewModel Gateways { get; }

    public TextFieldViewModel DnsServers { get; }

    public TextFieldViewModel DnsSuffix { get; }

    public TextFieldViewModel NewName { get; }

    public TextFieldViewModel Metric { get; }

    public TextFieldViewModel Mtu { get; }

    public TextFieldViewModel Vlan { get; }

    public NetworkCategoryKind Category
    {
        get => _item.Category;
        set => Set(_item.Category, value, v => _item.Category = v);
    }

    public bool DisableIpv6
    {
        get => _item.DisableIpv6;
        set => Set(_item.DisableIpv6, value, v => _item.DisableIpv6 = v);
    }

    public bool DisableNetBios
    {
        get => _item.DisableNetBios;
        set => Set(_item.DisableNetBios, value, v => _item.DisableNetBios = v);
    }

    public bool WakeOnLan
    {
        get => _item.WakeOnLan;
        set => Set(_item.WakeOnLan, value, v => _item.WakeOnLan = v);
    }

    protected override string? NameText => string.IsNullOrWhiteSpace(_item.Match) ? FirstCard : _item.Match;

    protected override string? SearchText => string.Join(' ', _item.DnsServers.Append(_item.NewName).Append(_item.DnsSuffix));

    public override object CloneModel() => NtlikeJson.Clone(_item);

    /// <summary>La carte à sa place : les autres lignes, la jonction et les fragments du fichier de réponses comptent.</summary>
    internal override AdditionQuery CreateQuery()
    {
        var preset = Services.Session.Preset;
        var cards = preset.Additions.NetworkAdapters;
        var index = cards.IndexOf(_item);
        return new AdditionQuery(
            new Preset
            {
                Unattend = preset.Unattend,
                Domain = preset.Domain,
                Additions = { NetworkAdapters = [.. index < 0 ? [_item] : cards.Select(NtlikeJson.Clone)] },
            },
            FormattableString.Invariant($"additions.networkAdapters[{Math.Max(index, 0)}]"));
    }

    protected override void OnEdited()
    {
        foreach (var property in new[] { nameof(Dhcp), nameof(Category), nameof(DisableIpv6), nameof(DisableNetBios), nameof(WakeOnLan) })
        {
            OnPropertyChanged(property);
        }

        base.OnEdited();
    }

    private TextFieldViewModel Number(string property, string label, Func<int?> read, Action<int?> write, string placeholder) =>
        Track(property, LinuxFields.Number(label, read, write, OnEdited, placeholder));

    /// <summary>Champ de plusieurs valeurs, séparées par des virgules ou des points-virgules ; par des espaces aussi pour des adresses.</summary>
    private TextFieldViewModel List(string property, string label, Func<List<string>> list, string placeholder, string? toolTip = null, bool byWord = true) => Field(
        property,
        label,
        () => string.Join(" ; ", list()),
        text =>
        {
            char[] separators = byWord ? [',', ';', '\r', '\n', ' '] : [',', ';', '\r', '\n'];
            list().Clear();
            list().AddRange((text ?? string.Empty).Split(separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase));
        },
        placeholder,
        toolTip: toolTip);
}
