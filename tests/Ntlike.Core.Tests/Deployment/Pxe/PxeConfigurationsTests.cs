using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Tests.Deployment.Pxe;

/// <summary>Configurations ISC, Kea et dnsmasq, analysées par les vrais serveurs quand ils sont installés.</summary>
public sealed class PxeConfigurationsTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ntlike-pxe-");

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public void Isc_gives_each_type_its_file_and_ipxe_the_script()
    {
        var text = PxeConfigurations.IscInclude(PxeTests.Settings);

        Deploy.AssertLf(text);
        Assert.StartsWith("if exists user-class and option user-class = \"iPXE\" and not (", text);
        Assert.Contains("filename \"default.ipxe\";", text);
        foreach (var (architecture, file) in new[] { (0, "undionly.kkpxe"), (6, "i386-efi/snponly.efi"), (7, "secureboot/snponly-shimx64.efi"), (9, "secureboot/snponly-shimx64.efi"), (11, "secureboot/arm64-efi/snponly-shimaa64.efi") })
        {
            Assert.Matches($"(?s)PXEClient:Arch:{architecture:D5}\"[^{{]*\\{{\\s*next-server 10\\.99\\.0\\.1;\\s*filename \"{Regex.Escape(file)}\"", text);
        }
    }

    [Fact]
    public void Isc_complete_file_is_accepted_by_dhcpd()
    {
        var text = PxeConfigurations.IscConfiguration(PxeTests.Complete);
        Assert.NotNull(text);
        Assert.Contains("range 10.99.0.100 10.99.0.200;", text);
        Assert.Null(PxeConfigurations.IscConfiguration(PxeTests.Settings));
        if (PxeTests.Tool("dhcpd") is not { } dhcpd)
        {
            return;
        }

        AssertAccepted(dhcpd, "-t", "-cf", Save(text));

        // Extrait inclus à l'intérieur d'une étendue existante.
        var include = Save(PxeConfigurations.IscInclude(PxeTests.Complete));
        AssertAccepted(dhcpd, "-t", "-cf", Save($"subnet 10.99.0.0 netmask 255.255.255.0 {{\n range 10.99.0.100 10.99.0.200;\n include \"{include}\";\n}}\n"));
    }

    [Fact]
    public void Kea_file_is_accepted_by_kea()
    {
        var text = PxeConfigurations.KeaConfiguration(PxeTests.Complete);
        Assert.NotNull(text);
        var root = JsonNode.Parse(text)!["Dhcp4"]!;
        Assert.Equal("10.99.0.0/24", (string?)root["subnet4"]![0]!["subnet"]);
        var classes = root["client-classes"]!.AsArray();
        Assert.Equal(
            ["ntlike-ipxe", "ntlike-bios", "ntlike-uefi32", "ntlike-http-uefi32", "ntlike-uefi64", "ntlike-http-uefi64", "ntlike-arm64", "ntlike-http-arm64"],
            classes.Select(c => (string)c!["name"]!));
        Assert.Equal("default.ipxe", (string?)classes[0]!["boot-file-name"]);
        Assert.Equal("http://10.99.0.1/boot/secureboot/snponly-shimx64.efi", (string?)classes[5]!["boot-file-name"]);
        if (PxeTests.Tool("kea-dhcp4") is not { } kea)
        {
            return;
        }

        AssertAccepted(kea, "-t", Save(text));

        var include = Save(PxeConfigurations.KeaClientClasses(PxeTests.Settings));
        AssertAccepted(kea, "-t", Save("{ \"Dhcp4\": { \"interfaces-config\": { \"interfaces\": [] }, \"client-classes\": <?include \"" + include + "\"?>, \"subnet4\": [] } }"));
    }

    [Fact]
    public void Dnsmasq_file_is_accepted_by_dnsmasq()
    {
        var text = PxeConfigurations.DnsmasqProxy(PxeTests.Complete);

        Deploy.AssertLf(text);
        Assert.Contains("port=0\n", text);
        Assert.Contains("dhcp-range=10.99.0.0,proxy,255.255.255.0\n", text);
        Assert.Contains("pxe-service=tag:!ipxe,7,\"PXE\",secureboot/snponly-shimx64.efi,10.99.0.1\n", text);
        if (PxeTests.Tool("dnsmasq") is { } dnsmasq)
        {
            AssertAccepted(dnsmasq, "--test", "--conf-file=" + Save(text));
        }
    }

    [Fact]
    public void Types_without_file_are_left_out()
    {
        var settings = PxeTests.Settings with { BootFiles = new PxeBootFiles(null, null, "snponly.efi", null, null) };

        foreach (var text in new[] { PxeConfigurations.IscInclude(settings), PxeConfigurations.KeaClientClasses(settings), PxeConfigurations.DnsmasqProxy(settings) })
        {
            Assert.Contains("snponly.efi", text);
            Assert.DoesNotContain("Arch:00011", text);
            Assert.DoesNotContain("default.ipxe", text);
            Assert.DoesNotContain("undionly", text);
        }
    }

    [Fact]
    public void Names_with_separators_are_quoted_for_every_server()
    {
        var settings = PxeTests.Settings with { BootFiles = new PxeBootFiles(@"boot\x64\wds, n12.com", null, null, null, null) };
        if (PxeTests.Tool("dnsmasq") is { } dnsmasq)
        {
            AssertAccepted(dnsmasq, "--test", "--conf-file=" + Save(PxeConfigurations.DnsmasqProxy(settings)));
        }

        Assert.Contains(@"filename ""boot\\x64\\wds, n12.com"";", PxeConfigurations.IscInclude(settings));
        Assert.Equal(@"boot\x64\wds, n12.com", (string?)JsonNode.Parse(PxeConfigurations.KeaClientClasses(settings))![0]!["boot-file-name"]);
    }

    [Theory]
    [InlineData("192.168.10.37", "255.255.255.0", "192.168.10.0", 24)]
    [InlineData("10.1.2.3", "255.255.240.0", "10.1.0.0", 20)]
    [InlineData("10.1.2.3", "255.0.255.0", null, 0)]
    [InlineData("10.1.2.300", "255.255.255.0", null, 0)]
    [InlineData("10.1.2", "255.255.255.0", null, 0)]
    public void Network_comes_from_any_address_of_the_scope(string address, string mask, string? network, int prefix)
    {
        var result = PxeNetwork.Of(address, mask);

        Assert.Equal(network, result?.Network.ToString());
        if (result is not null)
        {
            Assert.Equal(prefix, result.PrefixLength);
            Assert.True(result.Contains(IPAddress.Parse(address)));
        }
    }

    [Fact]
    public void Server_defaults_to_fog()
    {
        var pxe = new PxeOptions();
        Assert.Null(PxeSettings.ServerOf(pxe, new FogOptions()));
        Assert.Equal("fog-server", PxeSettings.ServerOf(pxe, new FogOptions { Enabled = true }));
        Assert.Equal("10.0.0.5", PxeSettings.ServerOf(pxe, new FogOptions { ServerUrl = "https://10.0.0.5/fog" }));
        pxe.ServerAddress = " 10.0.0.6 ";
        Assert.Equal("10.0.0.6", PxeSettings.ServerOf(pxe, new FogOptions { Enabled = true }));
    }

    private static void AssertAccepted(string tool, params string[] arguments)
    {
        var (code, output) = PxeTests.Run(tool, arguments);
        Assert.True(code == 0, output);
    }

    private string Save(string content)
    {
        var path = Path.Combine(_directory.FullName, Guid.NewGuid().ToString("N") + ".conf");
        File.WriteAllText(path, content);
        return path;
    }
}
