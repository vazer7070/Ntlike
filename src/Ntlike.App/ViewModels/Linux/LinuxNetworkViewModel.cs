using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux.Devices;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Devices;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Linux.Security;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Réseau, partages, pare-feu, SSH et certificats (<c>linux.network</c>, <c>linux.shares</c>, <c>linux.security</c>).</summary>
public sealed partial class LinuxNetworkViewModel : AdditionPageViewModel
{
    private readonly LinuxSectionCheck _check;
    private readonly IReadOnlyList<StringListEditorViewModel> _texts;
    private readonly IReadOnlyList<TextFieldViewModel> _fields;
    private readonly AdditionServices _services;

    [ObservableProperty]
    private SecretInputViewModel _bootPassword;

    [ObservableProperty]
    private int _selectedTab;

    public LinuxNetworkViewModel(AdditionServices services, LinuxSectionChecker checker)
        : base(services.Session)
    {
        _services = services;
        _check = new LinuxSectionCheck(services.Session, checker);
        _bootPassword = CreateBootPassword();
        Interfaces = new AdditionListViewModel(
            "Cartes", "Adresse automatique", AdditionSource.Of(() => Network.Interfaces, i => new LinuxInterfaceViewModel(i, services)), OnChanged)
        {
            CanDisable = false,
            NameHeader = "Carte",
            KindHeader = "Adresse",
            Actions = [new("Ajouter", new RelayCommand(() => Interfaces!.Add([new LinuxInterface { Match = Interfaces.Count == 0 ? "en*" : string.Empty }])))],
        };
        Wifi = new AdditionListViewModel(
            "Wi-Fi", "Aucun réseau Wi-Fi", AdditionSource.Of(() => Network.Wifi, i => new LinuxWifiViewModel(i, services)), OnChanged)
        {
            CanDisable = false,
            NameHeader = "Réseau",
            KindHeader = "Sécurité",
            Actions = [new("Ajouter", new RelayCommand(() => Wifi!.Add([new LinuxWifi()])))],
        };
        Firewall = new AdditionListViewModel(
            "Pare-feu", "Aucune règle", AdditionSource.Of(() => Security.Firewall.Rules, i => new LinuxFirewallRuleViewModel(i, services)), OnChanged)
        {
            CanDisable = false,
            NameHeader = "Port",
            KindHeader = "Règle",
            ExtraHeader = "Protocole",
            Actions = [new("Ajouter", new RelayCommand(() => Firewall!.Add([new LinuxFirewallRule()])))],
            Templates = LinuxFirewallRuleViewModel.Templates,
            TemplatesText = "Règle courante…",
        };
        Shares = new AdditionListViewModel(
            "Partages", "Aucun partage", AdditionSource.Of(() => Session.Preset.Linux.Shares, s => new LinuxShareViewModel(s, services)), () => OnChanged(Shares!))
        {
            CanDisable = false,
            NameHeader = "Partage",
            KindHeader = "Dossier",
            ExtraHeader = "Accès",
            Actions = [new("Ajouter", new RelayCommand(() => Shares!.Add([new LinuxShareOptions()])))],
            Templates = LinuxShareViewModel.Templates,
            TemplatesText = "Modèles",
        };
        Lists = [Interfaces, Wifi, Firewall, Shares];

        DnsServers = Texts("Serveurs DNS", () => Network.DnsServers);
        SearchDomains = Texts("Domaines de recherche", () => Network.SearchDomains);
        Hosts = Texts("Lignes de /etc/hosts", () => Network.Hosts);
        ProxyExceptions = Texts("Sans proxy", () => Network.Proxy.Exceptions);
        SshAllow = Texts("Utilisateurs et @groupes acceptés", () => Security.Ssh.Allow, "Tous");
        Connections = Paths("Connexions importées", () => Network.Connections, services, "Connexions (*.nmconnection;*.yaml;*.conf;*.ovpn)|*.nmconnection;*.yaml;*.yml;*.conf;*.ovpn|" + AdditionServices.AllFiles);
        Authorities = Paths("Autorités de certification", () => Security.Authorities, services, "Certificats (*.crt;*.cer;*.pem;*.der;*.p7b)|*.crt;*.cer;*.pem;*.der;*.p7b|" + AdditionServices.AllFiles);
        _texts = [DnsServers, SearchDomains, Hosts, ProxyExceptions, SshAllow, Connections, Authorities];

        ProxyUrl = _check.Track("linux.network.proxy.url", new("Adresse", () => Network.Proxy.Url, TextFieldViewModel.Free(v => Network.Proxy.Url = v), OnChanged) { Placeholder = "http://proxy:3128" });
        ProxyScript = _check.Track(
            "linux.network.proxy.autoConfigUrl",
            new("Script de configuration", () => Network.Proxy.AutoConfigUrl, TextFieldViewModel.Free(v => Network.Proxy.AutoConfigUrl = v), OnChanged) { Placeholder = "http://proxy/proxy.pac", ToolTip = "Pour le bureau" });
        SshPort = _check.Track("linux.security.ssh.port", LinuxFields.Number("Port", () => Security.Ssh.Port, v => Security.Ssh.Port = v, OnChanged, "22"));
        _fields = [ProxyUrl, ProxyScript, SshPort];

        DnsIssue = _check.Slot("linux.network.dnsServers");
        DomainsIssue = _check.Slot("linux.network.searchDomains");
        HostsIssue = _check.Slot("linux.network.hosts");
        ConnectionsIssue = _check.Slot("linux.network.connections");
        ExceptionsIssue = _check.Slot("linux.network.proxy.exceptions");
        BootPasswordIssue = _check.Slot("linux.boot.password");
        BlockOutgoingIssue = _check.Slot("linux.security.firewall.blockOutgoing");
        RulesIssue = _check.Slot("linux.security.firewall.rules", items: false);
        AllowIssue = _check.Slot("linux.security.ssh.allow");
        PasswordsIssue = _check.Slot("linux.security.ssh.passwordAuthentication");
        AuthoritiesIssue = _check.Slot("linux.security.authorities");
        Load();
    }

    public override string Title => "Réseau et sécurité";

    public override string Glyph => "\uE774";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 60;

    public override PageSystems Systems => PageSystems.Linux;

    public AdditionListViewModel Interfaces { get; }

    public AdditionListViewModel Wifi { get; }

    public AdditionListViewModel Firewall { get; }

    public AdditionListViewModel Shares { get; }

    public IReadOnlyList<Choice<LinuxNetworkRenderer>> Renderers { get; } = Choices.ForEnum<LinuxNetworkRenderer>(r => r switch
    {
        LinuxNetworkRenderer.Networkd => "systemd-networkd",
        LinuxNetworkRenderer.NetworkManager => "NetworkManager",
        _ => "Celui de l'image",
    });

    public LinuxNetworkRenderer Renderer
    {
        get => Network.Renderer;
        set => Set(Network.Renderer, value, v => Network.Renderer = v);
    }

    public bool DisableIpv6
    {
        get => Network.DisableIpv6;
        set => Set(Network.DisableIpv6, value, v => Network.DisableIpv6 = v);
    }

    public StringListEditorViewModel DnsServers { get; }

    public StringListEditorViewModel SearchDomains { get; }

    public StringListEditorViewModel Hosts { get; }

    public PathListEditorViewModel Connections { get; }

    public TextFieldViewModel ProxyUrl { get; }

    public TextFieldViewModel ProxyScript { get; }

    public StringListEditorViewModel ProxyExceptions { get; }

    public IReadOnlyList<Choice<bool?>> FirewallStates { get; } = States("Actif", "Arrêté");

    public Choice<bool?> FirewallState
    {
        get => Find(FirewallStates, Security.Firewall.Enabled);
        set => Set(Security.Firewall.Enabled, value is null ? Security.Firewall.Enabled : value.Value, v => Security.Firewall.Enabled = v);
    }

    public bool BlockIncoming
    {
        get => Security.Firewall.BlockIncoming;
        set => Set(Security.Firewall.BlockIncoming, value, v => Security.Firewall.BlockIncoming = v);
    }

    public bool BlockOutgoing
    {
        get => Security.Firewall.BlockOutgoing;
        set => Set(Security.Firewall.BlockOutgoing, value, v => Security.Firewall.BlockOutgoing = v);
    }

    public IReadOnlyList<Choice<bool?>> SshStates { get; } = States("Installé et démarré", "Arrêté");

    public Choice<bool?> SshState
    {
        get => Find(SshStates, Security.Ssh.Enabled);
        set => Set(Security.Ssh.Enabled, value is null ? Security.Ssh.Enabled : value.Value, v => Security.Ssh.Enabled = v);
    }

    public TextFieldViewModel SshPort { get; }

    public IReadOnlyList<Choice<bool?>> Acceptances { get; } = States("Accepté", "Refusé");

    public Choice<bool?> SshPasswords
    {
        get => Find(Acceptances, Security.Ssh.PasswordAuthentication);
        set => Set(Security.Ssh.PasswordAuthentication, value is null ? Security.Ssh.PasswordAuthentication : value.Value, v => Security.Ssh.PasswordAuthentication = v);
    }

    public Choice<bool?> SshRoot
    {
        get => Find(Acceptances, Security.Ssh.RootLogin);
        set => Set(Security.Ssh.RootLogin, value is null ? Security.Ssh.RootLogin : value.Value, v => Security.Ssh.RootLogin = v);
    }

    public StringListEditorViewModel SshAllow { get; }

    public PathListEditorViewModel Authorities { get; }

    public IReadOnlyList<Choice<LinuxAccessControl>> AccessControls { get; } = Choices.ForEnum<LinuxAccessControl>(a => a switch
    {
        LinuxAccessControl.Enforcing => "Actif",
        LinuxAccessControl.Permissive => "Signale sans bloquer",
        LinuxAccessControl.Disabled => "Arrêté",
        _ => "Inchangé",
    });

    public LinuxAccessControl AccessControl
    {
        get => Security.AccessControl;
        set => Set(Security.AccessControl, value, v => Security.AccessControl = v);
    }

    public IssueSlot DnsIssue { get; }

    public IssueSlot DomainsIssue { get; }

    public IssueSlot HostsIssue { get; }

    public IssueSlot ConnectionsIssue { get; }

    public IssueSlot ExceptionsIssue { get; }

    public IssueSlot RulesIssue { get; }

    public IssueSlot BlockOutgoingIssue { get; }

    public IssueSlot BootPasswordIssue { get; }

    public IssueSlot PasswordsIssue { get; }

    public IssueSlot AllowIssue { get; }

    public IssueSlot AuthoritiesIssue { get; }

    internal override Task Inspection => Task.WhenAll(base.Inspection, _check.Completion);

    protected override IReadOnlyList<AdditionListViewModel> Lists { get; }

    private LinuxNetworkOptions Network => Session.Preset.Linux.Network;

    private LinuxSecurityOptions Security => Session.Preset.Linux.Security;

    public override void OnDeactivated()
    {
        base.OnDeactivated();
        _check.Cancel();
    }

    protected override void Load()
    {
        base.Load();
        foreach (var text in _texts)
        {
            text.Reload();
        }

        foreach (var field in _fields)
        {
            field.Reload();
        }

        BootPassword = CreateBootPassword();
        RefreshChoices();
        if (IsActive)
        {
            _ = _check.Start(TimeSpan.Zero);
        }
    }

    protected override void OnChanged()
    {
        base.OnChanged();
        if (IsActive)
        {
            _ = _check.Start(EditDelay);
        }
    }

    private static IReadOnlyList<Choice<bool?>> States(string on, string off) => [new(null, "Inchangé"), new(true, on), new(false, off)];

    /// <summary>Choix entier : une liste déroulante ne sait pas chercher une valeur null.</summary>
    private static Choice<bool?> Find(IReadOnlyList<Choice<bool?>> states, bool? value) => states.First(s => s.Value == value);

    private void Set<T>(T current, T value, Action<T> write)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            write(value);
            RefreshChoices();
            OnChanged();
        }
    }

    private void RefreshChoices()
    {
        foreach (var property in new[]
        {
            nameof(Renderer), nameof(DisableIpv6), nameof(FirewallState), nameof(BlockIncoming), nameof(BlockOutgoing), nameof(SshState), nameof(SshPasswords), nameof(SshRoot), nameof(AccessControl),
        })
        {
            OnPropertyChanged(property);
        }
    }

    private SecretInputViewModel CreateBootPassword() =>
        new("Mot de passe du menu de démarrage (root)", _services.Secrets, () => Session.Preset.Linux.Boot.Password, v => Session.Preset.Linux.Boot.Password = v, OnChanged);

    private StringListEditorViewModel Texts(string header, Func<List<string>> list, string empty = "Aucun") =>
        new(list, OnChanged, ignoreCase: false) { Header = header, EmptyText = empty };

    private PathListEditorViewModel Paths(string header, Func<List<string>> list, AdditionServices services, string filter) =>
        new(list, OnChanged, services.Dialogs, () => services.Paths.PresetDirectory) { Header = header, EmptyText = "Aucun fichier", AllowFolders = false, FileFilter = filter, DialogTitle = header };
}
