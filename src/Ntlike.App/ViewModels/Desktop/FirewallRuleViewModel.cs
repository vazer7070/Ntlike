using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Règle du pare-feu Windows.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Desktop.FirewallRuleView</c>.</remarks>
public sealed class FirewallRuleViewModel : AdditionRowViewModel
{
    private readonly FirewallRuleAddition _item;

    public FirewallRuleViewModel(FirewallRuleAddition item, AdditionServices services)
        : base(services)
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        RuleName = Field("name", "Nom", () => _item.Name, v => _item.Name = v ?? string.Empty);
        LocalPorts = Field("localPorts", "Ports locaux", () => _item.LocalPorts, v => _item.LocalPorts = v, "Tous", toolTip: "Ex. 3389 ou 5000-5010,8080");
        RemotePorts = Field("remotePorts", "Ports distants", () => _item.RemotePorts, v => _item.RemotePorts = v, "Tous", toolTip: "Ex. 443 ou 5000-5010,8080");
        RemoteAddresses = Field("remoteAddresses", "Adresses distantes", () => _item.RemoteAddresses, v => _item.RemoteAddresses = v, "Toutes", toolTip: "Ex. 192.168.0.0/16, LocalSubnet");
        Program = Field("program", "Programme", () => _item.Program, v => _item.Program = v, "Tous", toolTip: @"Ex. %ProgramFiles%\Contoso\app.exe");
        Service = Field("service", "Service", () => _item.Service, v => _item.Service = v, "Tous", toolTip: "Nom court, ex. TermService");
        ProfilesIssue = Slot("profiles");
        Update();
    }

    /// <summary>Règles courantes.</summary>
    public static IReadOnlyList<Choice<Func<object>>> Templates { get; } =
    [
        Template("Bureau à distance", FirewallProtocol.Tcp, "3389"),
        Template("Ping (IPv4)", FirewallProtocol.IcmpV4, null),
        Template("Ping (IPv6)", FirewallProtocol.IcmpV6, null),
        Template("Partage de fichiers (SMB)", FirewallProtocol.Tcp, "445"),
        Template("Gestion à distance (WinRM)", FirewallProtocol.Tcp, "5985,5986"),
        Template("SSH", FirewallProtocol.Tcp, "22"),
        Template("Serveur web", FirewallProtocol.Tcp, "80,443"),
        Template("VNC", FirewallProtocol.Tcp, "5900"),
        new(() => new FirewallRuleAddition { Name = "Bloquer un programme", Direction = FirewallDirection.Outbound, Action = FirewallAction.Block, Protocol = FirewallProtocol.Any }, "Bloquer un programme"),
    ];

    public static IReadOnlyList<Choice<FirewallDirection>> Directions { get; } =
        Choices.ForEnum<FirewallDirection>(d => d == FirewallDirection.Outbound ? "Sortant" : "Entrant");

    public static IReadOnlyList<Choice<FirewallAction>> Actions { get; } = Choices.ForEnum<FirewallAction>(a => a == FirewallAction.Block ? "Bloquer" : "Autoriser");

    public static IReadOnlyList<Choice<FirewallProtocol>> Protocols { get; } = Choices.ForEnum<FirewallProtocol>(ProtocolName);

    public override object Model => _item;

    public override bool IsEnabled
    {
        get => _item.Enabled;
        set => Set(_item.Enabled, value, v => _item.Enabled = v);
    }

    /// <summary>« Entrant, autoriser ».</summary>
    public override string Kind => (_item.Direction == FirewallDirection.Outbound ? "Sortant, " : "Entrant, ") + (_item.Action == FirewallAction.Block ? "bloquer" : "autoriser");

    /// <summary>« TCP 3389 ».</summary>
    public override string Extra => string.Join(' ', new[] { ProtocolName(_item.Protocol), _item.LocalPorts ?? _item.RemotePorts }.Where(t => !string.IsNullOrWhiteSpace(t)));

    public TextFieldViewModel RuleName { get; }

    public FirewallDirection Direction
    {
        get => _item.Direction;
        set => Set(_item.Direction, value, v => _item.Direction = v);
    }

    public FirewallAction Action
    {
        get => _item.Action;
        set => Set(_item.Action, value, v => _item.Action = v);
    }

    public FirewallProtocol Protocol
    {
        get => _item.Protocol;
        set => Set(_item.Protocol, value, v => _item.Protocol = v);
    }

    public TextFieldViewModel LocalPorts { get; }

    public TextFieldViewModel RemotePorts { get; }

    public TextFieldViewModel RemoteAddresses { get; }

    public TextFieldViewModel Program { get; }

    public TextFieldViewModel Service { get; }

    public bool OnDomain
    {
        get => _item.Profiles.HasFlag(FirewallProfiles.Domain);
        set => SetProfile(FirewallProfiles.Domain, value);
    }

    public bool OnPrivate
    {
        get => _item.Profiles.HasFlag(FirewallProfiles.Private);
        set => SetProfile(FirewallProfiles.Private, value);
    }

    public bool OnPublic
    {
        get => _item.Profiles.HasFlag(FirewallProfiles.Public);
        set => SetProfile(FirewallProfiles.Public, value);
    }

    public IssueSlot ProfilesIssue { get; }

    protected override string? NameText => _item.Name;

    protected override string? SearchText => string.Join(' ', _item.Program, _item.Service, _item.RemoteAddresses, _item.RemotePorts);

    public override object CloneModel() => NtlikeJson.Clone(_item);

    internal override AdditionQuery CreateQuery()
    {
        var item = NtlikeJson.Clone(_item);
        item.Enabled = true;
        return new AdditionQuery(new Preset { Additions = { FirewallRules = { item } } }, "additions.firewallRules[0]");
    }

    protected override void OnEdited()
    {
        Update();
        foreach (var property in new[] { nameof(Direction), nameof(Action), nameof(Protocol), nameof(OnDomain), nameof(OnPrivate), nameof(OnPublic) })
        {
            OnPropertyChanged(property);
        }

        base.OnEdited();
    }

    private static string? ProtocolName(FirewallProtocol protocol) => protocol switch
    {
        FirewallProtocol.Any => "Tous",
        FirewallProtocol.Tcp => "TCP",
        FirewallProtocol.Udp => "UDP",
        FirewallProtocol.IcmpV4 => "ICMPv4",
        FirewallProtocol.IcmpV6 => "ICMPv6",
        _ => null,
    };

    private static Choice<Func<object>> Template(string name, FirewallProtocol protocol, string? ports) =>
        new(() => new FirewallRuleAddition { Name = name, Protocol = protocol, LocalPorts = ports }, name);

    private void SetProfile(FirewallProfiles profile, bool value) =>
        Set(_item.Profiles, value ? _item.Profiles | profile : _item.Profiles & ~profile, v => _item.Profiles = v);

    /// <summary>Les ports n'existent qu'en TCP et en UDP ; ceux déjà écrits restent visibles.</summary>
    private void Update()
    {
        var hasPorts = _item.Protocol is FirewallProtocol.Tcp or FirewallProtocol.Udp;
        LocalPorts.IsVisible = hasPorts || _item.LocalPorts is not null;
        RemotePorts.IsVisible = hasPorts || _item.RemotePorts is not null;
    }
}
