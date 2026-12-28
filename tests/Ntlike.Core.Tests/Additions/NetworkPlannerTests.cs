using System.Xml.Linq;
using Ntlike.Core.Additions;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Tests.Additions;

/// <summary>Cartes réseau, serveur mandataire et lecteurs réseau : ce qui est écrit dans l'image et dans le fichier de réponses.</summary>
public class NetworkPlannerTests
{
    private const string Mount = @"C:\NTLike\Mount\Install";

    private static readonly NetworkAdapterAddition Card = new()
    {
        Match = "00:11:22:33:44:aa",
        Dhcp = false,
        Addresses = { "192.168.1.10/24", "fd00::10/64" },
        Gateways = { "192.168.1.1" },
        DnsServers = { "192.168.1.2" },
        DnsSuffix = "contoso.com",
        Metric = 5,
    };

    private static (List<PlanAction> Actions, PlanContext Context) Plan(Preset preset)
    {
        var context = TestContexts.Create(preset, inputs: new InMemoryPlanInputs());
        var steps = AdditionsPlanner.Apply(context).ToList();
        PlanAssert.WellFormed(steps, context.Issues);
        Assert.All(context.Contributions.SetupCompleteHooks, h => ScriptChecks.AssertPowerShell51(h.PowerShell));
        Assert.All(context.Contributions.SetupCompleteHooks.Where(h => h.ContainsSecret), h => ScriptChecks.AssertNoAutomaticScriptLogging(h.PowerShell));
        return (steps.SelectMany(s => s.Actions).ToList(), context);
    }

    private static List<RegistryOperation> Registry(IEnumerable<PlanAction> actions) => actions.OfType<ApplyRegistryAction>().SelectMany(a => a.Operations).ToList();

    [Fact]
    public void Cards_are_a_script_run_right_after_the_computer_name()
    {
        var (actions, context) = Plan(new Preset { Additions = { NetworkAdapters = { Card, new() { Match = "Absente", Enabled = false }, new() { Match = "Wi-Fi", Metric = 0 } } } });

        var script = Assert.Single(actions.OfType<WriteTextFileAction>());
        Assert.Equal(Mount + @"\Windows\Setup\NTLike\Network\Adapters.ps1", script.Path);
        Assert.Equal(TextFileEncoding.Utf8Bom, script.Encoding);
        ScriptChecks.AssertPowerShell51(script.Content);
        Assert.Contains("Mac = '00-11-22-33-44-AA'; Match = $null", script.Content);
        Assert.Contains("Ipv4 = @('192.168.1.10 255.255.255.0'); Ipv6 = @('fd00::10/64')", script.Content);
        Assert.DoesNotContain("Absente", script.Content);
        Assert.DoesNotContain("Wi-Fi'", script.Content);
        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);
        Assert.Equal((PostSetupHookStage.Early, -90), (hook.Stage, hook.Order));
        Assert.Equal(["NTL-ADD-234"], context.Issues.Select(i => i.Code));
    }

    private static XDocument Answer(UnattendScenario scenario, DomainJoinMode mode, params NetworkAdapterAddition[] cards) => Answer(scenario, mode, [], cards);

    private static XDocument Answer(UnattendScenario scenario, DomainJoinMode mode, List<UnattendFragment> fragments, params NetworkAdapterAddition[] cards) => XDocument.Parse(new UnattendGenerator().Generate(new UnattendRequest
    {
        Scenario = scenario,
        Options = new UnattendOptions { Enabled = true, Fragments = fragments },
        Domain = new DomainJoinOptions { Mode = mode, Domain = "corp.contoso.local", Username = "jonction", Password = SecretValue.FromPlain("x") },
        NetworkAdapters = cards,
        ExtraSpecializeCommands = [new UnattendCommand { Order = -100, CommandLine = "pilotes.cmd" }],
        Wds = scenario == UnattendScenario.WdsClient ? new WdsClientSettings() : null,
    }));

    private static XElement? Component(XDocument document, string name) => document.Descendants(UnattendXml.Ns + "component").SingleOrDefault(c => (string?)c.Attribute("name") == name);

    private static List<string> Texts(XElement? component) => component is null ? [] : component.Descendants().Where(e => !e.HasElements).Select(e => $"{e.Name.LocalName}={e.Value}").ToList();

    [Theory]
    [InlineData(UnattendScenario.MediaInstall)]
    [InlineData(UnattendScenario.ImageEmbedded)]
    [InlineData(UnattendScenario.Sysprep)]
    public void Every_answer_file_runs_the_script_after_the_drivers(UnattendScenario scenario)
    {
        var document = Answer(scenario, DomainJoinMode.PostSetup, Card);
        var commands = Component(document, "Microsoft-Windows-Deployment")!.Descendants(UnattendXml.Ns + "Path").Select(p => p.Value).ToList();
        Assert.Equal(["pilotes.cmd", NetworkAdapters.Command], commands);
        Assert.InRange(NetworkAdapters.Command.Length, 1, UnattendValidation.MaxCommandPathLength);
        Assert.Null(Component(document, "Microsoft-Windows-TCPIP"));

        Assert.DoesNotContain("Adapters.ps1", Answer(scenario, DomainJoinMode.PostSetup, new NetworkAdapterAddition { Enabled = false }).ToString());
    }

    [Fact]
    public void The_wds_client_ignores_the_cards() =>
        Assert.DoesNotContain("Adapters.ps1", Answer(UnattendScenario.WdsClient, DomainJoinMode.Unattend, Card).ToString());

    /// <summary>Jonction faite par le fichier de réponses : les cartes nommées y reçoivent leur adresse.</summary>
    [Fact]
    public void A_join_by_the_answer_file_gets_its_addresses_there()
    {
        var document = Answer(
            UnattendScenario.ImageEmbedded,
            DomainJoinMode.Unattend,
            Card,
            new NetworkAdapterAddition { Match = "Ethernet 2", Computers = { "PC-1" }, Dhcp = false },
            new NetworkAdapterAddition { Match = "Intel*", Dhcp = false },
            new NetworkAdapterAddition { Match = "Ethernet", DnsServers = { "10.0.0.1", "10.0.0.2" } });

        Assert.Equal(
            [
                "DhcpEnabled=false", "Metric=5", "Identifier=00-11-22-33-44-AA", "IpAddress=192.168.1.10/24", "IpAddress=fd00::10/64",
                "Identifier=1", "NextHopAddress=192.168.1.1", "Prefix=0.0.0.0/0",
            ],
            Texts(Component(document, "Microsoft-Windows-TCPIP")));
        Assert.Equal(
            ["DNSDomain=contoso.com", "IpAddress=192.168.1.2", "Identifier=00-11-22-33-44-AA", "IpAddress=10.0.0.1", "IpAddress=10.0.0.2", "Identifier=Ethernet"],
            Texts(Component(document, "Microsoft-Windows-DNS-Client")));
    }

    [Fact]
    public void Ipv6_addresses_are_left_out_when_it_is_disabled()
    {
        var card = new NetworkAdapterAddition { Match = "Ethernet", DisableIpv6 = true, Addresses = { "192.168.1.10/24", "fd00::10/64" }, Gateways = { "fe80::1" }, DnsServers = { "fd00::2" } };
        var document = Answer(UnattendScenario.ImageEmbedded, DomainJoinMode.Unattend, card);
        Assert.Equal(["DhcpEnabled=true", "Identifier=Ethernet", "IpAddress=192.168.1.10/24"], Texts(Component(document, "Microsoft-Windows-TCPIP")));
        Assert.Null(Component(document, "Microsoft-Windows-DNS-Client"));
    }

    /// <summary>Une adresse fixe n'est sûre que pour un seul poste.</summary>
    [Theory]
    [InlineData("00-11-22-33-44-55", "", false)]
    [InlineData(null, "CAISSE-02", false)]
    [InlineData(null, "", true)]
    [InlineData(null, "CAISSE-*", true)]
    [InlineData(null, "CAISSE-01|CAISSE-02", true)]
    public void A_fixed_address_of_several_computers_is_reported(string? match, string computers, bool reported)
    {
        var card = new NetworkAdapterAddition { Match = match, Computers = [.. computers.Split('|', StringSplitOptions.RemoveEmptyEntries)], Addresses = { "10.0.0.1/8" } };
        Assert.Equal(reported ? ["NTL-ADD-235"] : [], AdditionChecks.Adapter(card, "p").Select(i => i.Code));
    }

    [Fact]
    public void A_fragment_wins_over_the_cards()
    {
        List<UnattendFragment> fragments =
        [
            new()
            {
                Name = "Carte",
                Xml = """
                    <component name="Microsoft-Windows-TCPIP"><Interfaces><Interface wcm:action="add"><Ipv4Settings><DhcpEnabled>true</DhcpEnabled></Ipv4Settings><Identifier>00-11-22-33-44-AA</Identifier></Interface></Interfaces></component>
                    <component name="Microsoft-Windows-NetBT"><Interfaces><Interface wcm:action="add"><NetbiosOptions>2</NetbiosOptions><Identifier>Ethernet</Identifier></Interface></Interfaces></component>
                    """,
            },
        ];
        var document = Answer(UnattendScenario.ImageEmbedded, DomainJoinMode.Unattend, fragments, Card);
        Assert.Equal(["DhcpEnabled=true", "Identifier=00-11-22-33-44-AA"], Texts(Component(document, "Microsoft-Windows-TCPIP")));

        var preset = new Preset { Unattend = { Enabled = true, Fragments = fragments }, Additions = { NetworkAdapters = { Card } } };
        var (actions, context) = Plan(preset);
        Assert.Contains("Addresses = @('00-11-22-33-44-AA'); Dns = @(); NetBios = @('Ethernet')", actions.OfType<WriteTextFileAction>().Single().Content);
        Assert.Equal(["NTL-ADD-239"], context.Issues.Select(i => i.Code));

        // Sans fichier de réponses écrit par NTLike, les fragments ne servent pas.
        preset.Unattend.Enabled = false;
        Assert.Contains("Addresses = @();", Plan(preset).Actions.OfType<WriteTextFileAction>().Single().Content);
    }

    [Fact]
    public void Proxy_of_the_computer_or_of_new_accounts()
    {
        const string Settings = @"\Microsoft\Windows\CurrentVersion\Internet Settings";
        var preset = new Preset { Additions = { Proxy = new() { Server = " proxy:3128 ", Exceptions = { "10.*", "<local>" } } } };
        var (actions, context) = Plan(preset);
        var registry = Registry(actions);
        foreach (var key in new[] { @"HKLM\NTLIKE_SOFTWARE" + Settings, @"HKLM\NTLIKE_SOFTWARE\WOW6432Node" + Settings })
        {
            Assert.Equal(["ProxyEnable=1", "ProxyServer=proxy:3128", "ProxyOverride=10.*;<local>"], registry.Where(o => o.Key == key).Select(o => $"{o.Name}={o.Data}"));
        }

        Assert.Contains(registry, o => o is { Name: "ProxySettingsPerUser", Data: "0" } && o.Key == @"HKLM\NTLIKE_SOFTWARE\Policies" + Settings);
        Assert.Equal(-80, Assert.Single(context.Contributions.SetupCompleteHooks).Order);

        preset.Additions.Proxy = new() { AutoConfigUrl = "http://proxy/proxy.pac", Scope = ProxyScope.NewAccounts };
        (actions, context) = Plan(preset);
        Assert.Equal(["ProxyEnable=0", "AutoConfigURL=http://proxy/proxy.pac"], Registry(actions).Select(o => $"{o.Name}={o.Data}"));
        Assert.All(Registry(actions), o => Assert.EndsWith(@"\Software" + Settings, o.Key));
        Assert.Empty(context.Contributions.SetupCompleteHooks);

        preset.Additions.Proxy = new() { Server = "a b" };
        (actions, context) = Plan(preset);
        Assert.Empty(actions);
        Assert.Equal(["NTL-ADD-240"], context.Issues.Select(i => i.Code));
    }

    [Theory]
    [InlineData("proxy", true)]
    [InlineData("http://proxy.contoso.com:3128/", true)]
    [InlineData("[fd00::1]:8080", true)]
    [InlineData("http=a:1;https=b:2;socks=c:3", true)]
    [InlineData("http=a:1 https=b:2", false)]
    [InlineData("proxy:port", false)]
    [InlineData("nom:mot@proxy:1", false)]
    public void Proxy_forms(string server, bool valid) => Assert.Equal(valid, !AdditionChecks.Proxy(new ProxyAddition { Server = server }, "p").Any());

    [Fact]
    public void Drives_are_a_task_of_each_session_and_their_password_stays_out_of_the_image()
    {
        var preset = new Preset
        {
            Additions =
            {
                NetworkDrives =
                {
                    new() { Letter = "s:", Path = @"\\srv\commun", Label = "Commun" },
                    new() { Letter = "S", Path = @"\\srv\double" },
                    new() { Letter = "T", Path = @"\\nas\lecture", Account = @"NAS\lecture", Password = SecretValue.FromPlain("p'wd") },
                },
            },
        };
        var (actions, context) = Plan(preset);

        var script = Assert.Single(actions.OfType<WriteTextFileAction>());
        ScriptChecks.AssertPowerShell51(script.Content);
        Assert.Equal((Mount + @"\Windows\Setup\NTLike\Network\Drives.ps1", false), (script.Path, script.Sensitive));
        Assert.Contains(@"Index = 0; Letter = 'S'; Path = '\\srv\commun'; Label = 'Commun'; Account = $null; Once = $false", script.Content);
        Assert.DoesNotContain("double", script.Content);
        Assert.DoesNotContain("p''wd", script.Content);
        var hooks = context.Contributions.SetupCompleteHooks;
        Assert.Equal([(true, 44), (false, 45)], hooks.Select(h => (h.ContainsSecret, h.Order)));
        Assert.Contains("Index = 1; Password = 'p''wd'", hooks[0].PowerShell);
        Assert.Contains("<GroupId>S-1-5-32-545</GroupId>", hooks[1].PowerShell);
        Assert.Equal(["NTL-ADD-248", "NTL-ADD-249"], context.Issues.Select(i => i.Code).Order());
    }

    [Theory]
    [InlineData(@"\\srv\partage", "srv")]
    [InlineData(@"\\srv.contoso.com\partage$\%USERNAME%", "srv.contoso.com")]
    [InlineData(@"\\srv@SSL@8443\DavWWWRoot\a", "srv@SSL@8443")]
    [InlineData("https://nuage.contoso.com/dav/", "nuage.contoso.com")]
    [InlineData(@"\\srv", null)]
    [InlineData(@"\\srv\a*", null)]
    [InlineData(@"%LOGONSERVER%\commun", null, true)]
    [InlineData("%HOMESHARE%", null, true)]
    [InlineData(@"%HOME", null)]
    [InlineData("//srv/partage", null)]
    [InlineData(@"C:\partage", null)]
    [InlineData("ftp://srv/a", null)]
    public void Drive_paths(string path, string? server, bool variable = false)
    {
        Assert.Equal(server is not null || variable, NetworkDrives.IsPath(path));
        Assert.Equal(server, NetworkDrives.Server(path));
    }

    [Theory]
    [InlineData("00:11:22:33:44:aa", "00-11-22-33-44-AA")]
    [InlineData("0011.2233.44aa", "00-11-22-33-44-AA")]
    [InlineData("00112233", null)]
    [InlineData("Ethernet", null)]
    public void Mac_forms(string text, string? expected) => Assert.Equal(expected, NetworkAdapters.Mac(text));
}
