using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Security;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Règle du pare-feu (<c>linux.security.firewall.rules</c>).</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.LinuxFirewallRuleView</c>.</remarks>
public sealed class LinuxFirewallRuleViewModel : LinuxRowViewModel<LinuxFirewallRule>
{
    public LinuxFirewallRuleViewModel(LinuxFirewallRule item, AdditionServices services)
        : base(item, services, "linux.security.firewall.rules")
    {
        Port = Field("port", "Port", () => Item.Port, v => Item.Port = v ?? string.Empty, "22", toolTip: "Port, plage (6000-6010) ou service (ssh)");
        Source = Field("source", "Origine", () => Item.Source, v => Item.Source = v, "Toutes", toolTip: "Adresse ou réseau, ex. 192.168.1.0/24");
        ProtocolIssue = Slot("protocol");
        string?[] known = [null, "tcp", "udp"];
        Protocols = [.. (known.Contains(item.Protocol?.ToLowerInvariant()) ? known : [.. known, item.Protocol]).Select(p => new Choice<string?>(p, ProtocolName(p)))];
    }

    /// <summary>Règles courantes.</summary>
    public static IReadOnlyList<Choice<Func<object>>> Templates { get; } =
    [
        Template("SSH", "22", "tcp"),
        Template("Serveur web (HTTP)", "80", "tcp"),
        Template("Serveur web (HTTPS)", "443", null),
        Template("Bureau à distance (RDP)", "3389", "tcp"),
        Template("VNC", "5900-5910", "tcp"),
        Template("Partage de fichiers (SMB)", "445", "tcp"),
        Template("NFS", "2049", "tcp"),
        Template("Impression (CUPS)", "631", "tcp"),
        Template("Découverte (mDNS)", "5353", "udp"),
        Template("Cockpit", "9090", "tcp"),
    ];

    public IReadOnlyList<Choice<string?>> Protocols { get; }

    public IReadOnlyList<Choice<bool>> Actions { get; } = [new(false, "Autoriser"), new(true, "Bloquer")];

    public override string Kind => Item.Block ? "Bloquer" : "Autoriser";

    public override string Extra => string.Join(", ", new[] { ProtocolName(Item.Protocol), Item.Source }.Where(t => !string.IsNullOrWhiteSpace(t)));

    public TextFieldViewModel Port { get; }

    /// <summary>Choix entier : une liste déroulante ne sait pas chercher une valeur null.</summary>
    public Choice<string?> Protocol
    {
        get => Protocols.First(p => string.Equals(p.Value, Item.Protocol, StringComparison.OrdinalIgnoreCase));
        set => Set(Item.Protocol, value is null ? Item.Protocol : value.Value, v => Item.Protocol = v);
    }

    public IssueSlot ProtocolIssue { get; }

    public TextFieldViewModel Source { get; }

    public bool Block
    {
        get => Item.Block;
        set => Set(Item.Block, value, v => Item.Block = v);
    }

    protected override string? NameText => Item.Port;

    protected override void Put(LinuxOptions options, LinuxFirewallRule item) => options.Security.Firewall.Rules.Add(item);

    private static string ProtocolName(string? protocol) => protocol is null ? "TCP et UDP" : protocol.ToUpperInvariant();

    private static Choice<Func<object>> Template(string name, string port, string? protocol) => new(() => new LinuxFirewallRule { Port = port, Protocol = protocol }, name);
}
