using System.Xml.Linq;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Unattend;

public class UnattendFragmentTests
{
    private static readonly XNamespace Ns = "urn:schemas-microsoft-com:unattend";
    private static readonly XNamespace Wcm = "http://schemas.microsoft.com/WMIConfig/2002/State";

    private static UnattendDocument Generate(UnattendOptions options, UnattendScenario scenario = UnattendScenario.MediaInstall) =>
        new UnattendGenerator().GenerateDocument(new UnattendRequest { Scenario = scenario, Options = options });

    private static UnattendOptions With(UnattendPass pass, string xml) => new() { Enabled = true, Fragments = [new UnattendFragment { Name = "Essai", Pass = pass, Xml = xml }] };

    private static XElement Component(UnattendDocument document, string pass, string name) =>
        Assert.Single(XDocument.Parse(document.Text).Root!.Elements(Ns + "settings").Where(s => (string?)s.Attribute("pass") == pass).Elements(Ns + "component"), c => (string?)c.Attribute("name") == name);

    [Fact]
    public void New_component_is_added_with_the_standard_attributes_and_the_wcm_prefix()
    {
        var document = Generate(With(UnattendPass.Specialize, """
            <?xml version="1.0"?>
            <component name="Microsoft-Windows-TerminalServices-LocalSessionManager">
              <fDenyTSConnections>false</fDenyTSConnections>
            </component>
            <component name="Networking-MPSSVC-Svc" processorArchitecture="arm64" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
              <FirewallGroups><FirewallGroup wcm:action="add" wcm:keyValue="rdp"><Active>true</Active></FirewallGroup></FirewallGroups>
            </component>
            """));

        Assert.DoesNotContain(document.Issues, i => i.Severity == IssueSeverity.Error);
        var component = Component(document, "specialize", "Microsoft-Windows-TerminalServices-LocalSessionManager");
        Assert.Equal("amd64", (string?)component.Attribute("processorArchitecture"));
        Assert.Equal("31bf3856ad364e35", (string?)component.Attribute("publicKeyToken"));
        Assert.Equal("false", (string?)component.Element(Ns + "fDenyTSConnections"));
        var firewall = Component(document, "specialize", "Networking-MPSSVC-Svc");
        Assert.Equal("arm64", (string?)firewall.Attribute("processorArchitecture"));
        Assert.Equal("add", (string?)firewall.Descendants(Ns + "FirewallGroup").Single().Attribute(Wcm + "action"));
        Assert.DoesNotContain("xmlns:wcm", firewall.ToString(SaveOptions.None).Split('>')[0].Replace(" xmlns:wcm=\"" + Wcm + "\"", string.Empty));
        Assert.Contains("xmlns:wcm=", document.Text.Split("<settings")[0]);
    }

    [Fact]
    public void Same_component_is_merged_and_the_fragment_wins()
    {
        var options = With(UnattendPass.OobeSystem, """
            <component name="Microsoft-Windows-Shell-Setup" xmlns="urn:schemas-microsoft-com:unattend">
              <OOBE><ProtectYourPC>1</ProtectYourPC><HideLocalAccountScreen>true</HideLocalAccountScreen></OOBE>
              <TimeZone>UTC</TimeZone>
            </component>
            """);
        options.TimeZone = "Romance Standard Time";
        options.LocalAccounts = [new LocalAccount { Name = "tech", Password = SecretValue.FromPlain("x") }];

        var component = Component(Generate(options), "oobeSystem", "Microsoft-Windows-Shell-Setup");

        var oobe = Assert.Single(component.Elements(Ns + "OOBE"));
        Assert.Equal("1", (string?)Assert.Single(oobe.Elements(Ns + "ProtectYourPC")));
        Assert.Equal("true", (string?)oobe.Element(Ns + "HideLocalAccountScreen"));
        Assert.True(oobe.Elements().Count() > 2);
        Assert.Equal("UTC", (string?)Assert.Single(component.Elements(Ns + "TimeZone")));
        Assert.Equal("tech", (string?)component.Descendants(Ns + "LocalAccount").Single().Element(Ns + "Name"));
    }

    [Fact]
    public void List_items_are_added_modified_or_removed()
    {
        var target = XElement.Parse("""
            <component xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
              <RunSynchronous>
                <RunSynchronousCommand wcm:action="add"><Order>1</Order><Path>a</Path></RunSynchronousCommand>
                <RunSynchronousCommand wcm:action="add"><Order>2</Order><Path>b</Path></RunSynchronousCommand>
              </RunSynchronous>
              <LocalAccounts>
                <LocalAccount wcm:action="add"><Name>un</Name><Group>Users</Group></LocalAccount>
                <LocalAccount wcm:action="add"><Name>deux</Name><Group>Users</Group></LocalAccount>
              </LocalAccounts>
            </component>
            """);
        var fragment = XElement.Parse("""
            <component xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
              <RunSynchronous>
                <RunSynchronousCommand wcm:action="add"><Order>1</Order><Path>c</Path></RunSynchronousCommand>
                <RunSynchronousCommand wcm:action="add"><Order>9</Order><Path>d</Path></RunSynchronousCommand>
                <RunSynchronousCommand wcm:action="add"><Order>4</Order><Path>a</Path></RunSynchronousCommand>
              </RunSynchronous>
              <LocalAccounts>
                <LocalAccount wcm:action="modify"><Name>UN</Name><Group>Administrators</Group></LocalAccount>
                <LocalAccount wcm:action="remove"><Name>deux</Name></LocalAccount>
              </LocalAccounts>
            </component>
            """);

        UnattendFragments.Merge(target, fragment);

        Assert.Equal(["1:a", "2:b", "3:c", "9:d"], target.Descendants(Ns + "RunSynchronousCommand").Select(c => $"{(string?)c.Element(Ns + "Order")}:{(string?)c.Element(Ns + "Path")}"));
        var account = Assert.Single(target.Descendants(Ns + "LocalAccount"));
        Assert.Equal("Administrators", (string?)Assert.Single(account.Elements(Ns + "Group")));
    }

    /// <summary>Retirer un réglage d'un groupe que NTLike n'écrit pas n'écrit ni ce groupe, ni l'ordre de retrait.</summary>
    [Fact]
    public void A_removal_inside_a_missing_group_writes_nothing()
    {
        const string Xml = "<component name=\"Microsoft-Windows-Shell-Setup\"><Themes><WindowColor wcm:action=\"remove\" /><ThemeName>Parc</ThemeName></Themes><Display><DPI wcm:action=\"remove\" /></Display></component>";

        var component = Component(Generate(With(UnattendPass.OobeSystem, Xml)), "oobeSystem", "Microsoft-Windows-Shell-Setup");

        Assert.Equal("ThemeName", Assert.Single(component.Element(Ns + "Themes")!.Elements()).Name.LocalName);
        Assert.Null(component.Element(Ns + "Display"));
    }

    [Theory]
    [InlineData("<component name=\"x\"><a></component>", "XML invalide, ligne 1")]
    [InlineData("\n<component name=\"x\">\n<a>&nbsp;</a></component>", "XML invalide, ligne 3")]
    [InlineData("<component><a>1</a></component>", "sans attribut name")]
    [InlineData("<OOBE/>", "élément inattendu « OOBE »")]
    [InlineData("", "aucun élément")]
    [InlineData("bonjour", "texte hors")]
    [InlineData("<settings pass=\"demarrage\"><component name=\"x\"/></settings>", "passe inconnue « demarrage »")]
    public void Invalid_fragments_are_clear_errors(string xml, string expected)
    {
        var issue = Assert.Single(Generate(With(UnattendPass.Specialize, xml)).Issues, i => i.Severity == IssueSeverity.Error);

        Assert.Equal((UnattendIssueCodes.FragmentInvalid, "unattend.fragments[0].xml"), (issue.Code, issue.Path));
        Assert.StartsWith("Fragment « Essai » : ", issue.Message);
        Assert.Contains(expected, issue.Message);
        Assert.InRange(issue.Message.Length, 1, 120);
    }

    [Fact]
    public void Complete_documents_keep_their_own_passes()
    {
        const string Xml = """
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="windowsPE"><component name="Contoso-PE"><A>1</A></component></settings>
              <settings pass="oobeSystem"><component name="Contoso-Oobe"><B>2</B></component></settings>
            </unattend>
            """;

        var media = Generate(With(UnattendPass.Specialize, Xml));
        Component(media, "windowsPE", "Contoso-PE");
        Component(media, "oobeSystem", "Contoso-Oobe");

        var embedded = Generate(With(UnattendPass.Specialize, Xml), UnattendScenario.ImageEmbedded);
        Assert.DoesNotContain("Contoso-PE", embedded.Text);
        Assert.Contains("Contoso-Oobe", embedded.Text);
        Assert.Contains("Contoso-PE", Generate(With(UnattendPass.Specialize, Xml), UnattendScenario.WdsClient).Text);
    }

    [Fact]
    public void Password_in_a_fragment_makes_the_file_sensitive()
    {
        var options = With(UnattendPass.OobeSystem, "<component name=\"Microsoft-Windows-Shell-Setup\"><AutoLogon><Password><Value>x</Value></Password></AutoLogon></component>");

        Assert.True(Generate(options).ContainsSecrets);
        options.Fragments[0].Enabled = false;
        Assert.False(Generate(options).ContainsSecrets);
    }

    /// <summary>La mise en forme d'un fragment n'est pas un caractère interdit.</summary>
    [Fact]
    public void Layout_of_a_fragment_is_not_a_removed_character()
    {
        var document = Generate(With(UnattendPass.Specialize, "<component name=\"Contoso-A\">\r\n  <Group>\r\n    <A> </A>\r\n  </Group>\r\n</component>"));

        Assert.DoesNotContain(document.Issues, i => i.Code == "NTL-UNATT-087");
        Assert.Equal(" ", (string?)XDocument.Parse(document.Text, LoadOptions.PreserveWhitespace).Descendants(Ns + "A").Single());
    }
}
