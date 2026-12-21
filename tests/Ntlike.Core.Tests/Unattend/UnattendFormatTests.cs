using System.Text;
using System.Xml.Linq;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Tests.Unattend;

/// <summary>Mise en forme commune à tous les scénarios : octets ASCII, déclaration utf-8, CRLF, tabulations, espaces de noms.</summary>
public sealed class UnattendFormatTests
{
    public static TheoryData<UnattendScenario> Scenarios => new()
    {
        UnattendScenario.MediaInstall,
        UnattendScenario.ImageEmbedded,
        UnattendScenario.Sysprep,
        UnattendScenario.WdsClient,
    };

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void Bytes_are_ascii_with_utf8_declaration_crlf_and_tabs(UnattendScenario scenario)
    {
        var document = UnattendTestData.Generate(scenario, UnattendTestData.ReferenceOptions(), UnattendTestData.ReferenceDomain());
        var bytes = document.GetBytes();

        Assert.All(bytes, b => Assert.True(b < 0x80, $"Octet non ASCII 0x{b:X2}."));
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<unattend xmlns=\"urn:schemas-microsoft-com:unattend\"", document.Text, StringComparison.Ordinal);
        Assert.EndsWith("</unattend>\r\n", document.Text, StringComparison.Ordinal);
        Assert.Equal(document.Text, Encoding.ASCII.GetString(bytes));
        Assert.Equal(bytes, Encoding.UTF8.GetBytes(document.Text));
        Assert.Equal(TextFileEncoding.Utf8, UnattendDocument.FileEncoding);
        for (var i = 0; i < document.Text.Length; i++)
        {
            if (document.Text[i] == '\n')
            {
                Assert.Equal('\r', document.Text[i - 1]);
            }
        }

        var lines = document.Text.Split("\r\n");
        Assert.All(lines, line => Assert.False(line.StartsWith(' '), $"Indentation par espaces : « {line} »."));
        Assert.Contains(lines, line => line.StartsWith("\t\t<component ", StringComparison.Ordinal));
    }

    [Fact]
    public void Non_ascii_text_is_written_as_character_references()
    {
        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, UnattendTestData.ReferenceOptions());

        Assert.Contains("<RegisteredOrganization>Contoso &#xC9;quipe</RegisteredOrganization>", document.Text, StringComparison.Ordinal);
        Assert.Equal(
            "Contoso Équipe",
            document.RequiredComponent("specialize", "Microsoft-Windows-Shell-Setup").Value("RegisteredOrganization"));
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void Components_carry_the_standard_attributes(UnattendScenario scenario)
    {
        var document = UnattendTestData.Generate(scenario, UnattendTestData.ReferenceOptions(), UnattendTestData.ReferenceDomain(), architecture: ImageArchitecture.Arm64);
        var components = document.ToXDocument().Descendants(UnattendTestData.Ns + "component").ToList();

        Assert.NotEmpty(components);
        Assert.All(components, c =>
        {
            Assert.Equal(
                ["name", "processorArchitecture", "publicKeyToken", "language", "versionScope"],
                c.Attributes().Select(a => a.Name.LocalName));
            Assert.Equal("arm64", (string?)c.Attribute("processorArchitecture"));
            Assert.Equal("31bf3856ad364e35", (string?)c.Attribute("publicKeyToken"));
            Assert.Equal("neutral", (string?)c.Attribute("language"));
            Assert.Equal("nonSxS", (string?)c.Attribute("versionScope"));
        });
    }

    [Fact]
    public void Passes_follow_the_execution_order_and_components_are_sorted_by_name()
    {
        var options = UnattendTestData.ReferenceOptions();
        options.DisableUac = true;
        var document = UnattendTestData.Generate(UnattendScenario.MediaInstall, options, UnattendTestData.ReferenceDomain());
        var settings = document.ToXDocument().Root!.Elements(UnattendTestData.Ns + "settings").ToList();

        Assert.Equal(["windowsPE", "offlineServicing", "specialize", "oobeSystem"], settings.Select(s => (string?)s.Attribute("pass")));
        Assert.Equal(["windowsPE", "offlineServicing", "specialize", "oobeSystem"], document.Passes);
        Assert.All(settings, s =>
        {
            var names = s.Elements(UnattendTestData.Ns + "component").Select(c => (string)c.Attribute("name")!).ToList();
            Assert.Equal(names.Order(StringComparer.OrdinalIgnoreCase), names);
        });
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void No_empty_element_except_the_deliberate_product_key(UnattendScenario scenario)
    {
        var document = UnattendTestData.Generate(scenario, UnattendTestData.ReferenceOptions(), UnattendTestData.ReferenceDomain());
        var empty = document.ToXDocument().Descendants()
            .Where(e => !e.HasElements && !e.HasAttributes && e.Value.Length == 0)
            .Select(e => e.Name.LocalName)
            .ToList();

        Assert.All(empty, name => Assert.Equal("Key", name));
    }

    [Fact]
    public void Wcm_namespace_is_declared_only_when_used()
    {
        var withLists = UnattendTestData.Generate(UnattendScenario.MediaInstall, UnattendTestData.ReferenceOptions());
        var options = UnattendTestData.Minimal();
        options.HideEulaPage = true;
        var plain = UnattendTestData.Generate(UnattendScenario.Sysprep, options);

        Assert.Contains("xmlns:wcm=\"http://schemas.microsoft.com/WMIConfig/2002/State\"", withLists.Text, StringComparison.Ordinal);
        Assert.Contains("wcm:action=\"add\"", withLists.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("xmlns:wcm", plain.Text, StringComparison.Ordinal);
        Assert.Null(plain.ToXDocument().Root!.Attribute(XNamespace.Xmlns + "wcm"));
    }

    [Fact]
    public void Control_characters_are_removed_and_reported()
    {
        var options = UnattendTestData.Minimal();
        options.RegisteredOwner = "Service\u0007 informatique";

        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);

        Assert.Equal("Service informatique", document.RequiredComponent("specialize", "Microsoft-Windows-Shell-Setup").Value("RegisteredOwner"));
        Assert.Contains("NTL-UNATT-087", document.Issues.Codes());
    }

    [Fact]
    public void Unknown_scenario_is_rejected()
    {
        var generator = new UnattendGenerator();
        Assert.Throws<ArgumentOutOfRangeException>(() => generator.GenerateDocument(new UnattendRequest
        {
            Scenario = (UnattendScenario)42,
            Options = UnattendTestData.Minimal(),
        }));
        Assert.Throws<ArgumentNullException>(() => generator.GenerateDocument(null!));
    }

    [Fact]
    public void Document_summary_never_contains_the_content()
    {
        var document = UnattendTestData.Generate(UnattendScenario.MediaInstall, UnattendTestData.ReferenceOptions(), UnattendTestData.ReferenceDomain());

        Assert.DoesNotContain("J0in!", document.ToString(), StringComparison.Ordinal);
        Assert.Equal(document.Text, new UnattendGenerator().Generate(new UnattendRequest
        {
            Scenario = UnattendScenario.MediaInstall,
            Options = UnattendTestData.ReferenceOptions(),
            Domain = UnattendTestData.ReferenceDomain(),
        }));
    }
}
