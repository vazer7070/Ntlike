using System.Text.Json;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Deployment.Pxe;

/// <summary>Fichiers de <c>{output}\PXE</c>, et script DHCP de Windows Server exécuté sur un serveur simulé.</summary>
public sealed class PxePlannerTests
{
    /// <summary>Rôle DHCP simulé : l'état tient en mémoire et sort en JSON à la fin du script.</summary>
    private const string FakeDhcp = """
        $global:S = @{ Classes = @{}; Policies = [ordered]@{}; Definitions = @{} }
        function Key($ScopeId, $Name) { return ([string]$ScopeId + '|' + $Name) }
        function Get-DhcpServerv4Scope { param($ScopeId, $ComputerName) [pscustomobject]@{ ScopeId = '10.0.0.0' } }
        function Get-DhcpServerv4Failover { param($ComputerName) }
        function Get-DhcpServerv4OptionValue { param($ScopeId, $ComputerName) if ($ScopeId) { [pscustomobject]@{ OptionId = 67; Value = @('ancien.0') } } }
        function Get-DhcpServerv4Class { param($Type, $ComputerName) $global:S.Classes.Values | Where-Object { $_.Type -eq $Type } }
        function Add-DhcpServerv4Class {
            param($Name, $Type, $Data, $Description, $ComputerName)
            if ($global:S.Classes.ContainsKey($Name)) { throw ('classe en double ' + $Name) }
            $global:S.Classes[$Name] = [pscustomobject]@{ Name = $Name; Type = $Type; AsciiData = $Data }
        }
        function Set-DhcpServerv4Class { param($Name, $Type, $Data, $ComputerName) $global:S.Classes[$Name].AsciiData = $Data }
        function Remove-DhcpServerv4Class {
            param($Name, $Type, $ComputerName)
            foreach ($p in $global:S.Policies.Values) { if (@($p.VendorClass; $p.UserClass) -contains ($Name + '*')) { throw ('classe employée ' + $Name) } }
            $global:S.Classes.Remove($Name)
        }
        function Get-DhcpServerv4Policy { param($ScopeId, $ComputerName) $global:S.Policies.Values | Where-Object { $_.ScopeId -eq [string]$ScopeId } }
        function Add-DhcpServerv4Policy {
            param($Name, $Description, $Condition, $ProcessingOrder, [string[]]$VendorClass, [string[]]$UserClass, $ScopeId, $ComputerName)
            $k = Key $ScopeId $Name
            if ($global:S.Policies.Contains($k)) { throw ('stratégie en double ' + $k) }
            foreach ($c in @($VendorClass; $UserClass)) { if ($c -and $c -notin 'EQ', 'NE' -and -not $global:S.Classes.ContainsKey($c.TrimEnd('*'))) { throw ('classe inconnue ' + $c) } }
            $global:S.Policies[$k] = [pscustomobject]@{ Name = $Name; ScopeId = [string]$ScopeId; VendorClass = $VendorClass; UserClass = $UserClass; Options = @{} }
        }
        function Remove-DhcpServerv4Policy { param($Name, $ScopeId, $ComputerName) $global:S.Policies.Remove((Key $ScopeId $Name)) }
        function Set-DhcpServerv4OptionValue {
            param($PolicyName, $OptionId, $Value, $ScopeId, $ComputerName)
            if ($OptionId -eq 60 -and -not $global:S.Definitions.ContainsKey('60')) { throw 'option 60 non définie' }
            $global:S.Policies[(Key $ScopeId $PolicyName)].Options[[string]$OptionId] = $Value
        }
        function Get-DhcpServerv4OptionDefinition { param($ComputerName) $global:S.Definitions.Values }
        function Add-DhcpServerv4OptionDefinition { param($OptionId, $Name, $Type, $Description, $ComputerName) $global:S.Definitions[[string]$OptionId] = [pscustomobject]@{ OptionId = $OptionId; Description = $Description } }
        function Remove-DhcpServerv4OptionDefinition { param($OptionId, $ComputerName) $global:S.Definitions.Remove([string]$OptionId) }

        """;

    [Fact]
    public void Nothing_without_option_or_server()
    {
        Assert.Empty(PxePlanner.CreateArtifacts(Deploy.Global(Deploy.Preset())));
        Assert.Empty(PxePlanner.CreateArtifacts(Deploy.Global(Deploy.Preset(p => p.Deployment.Pxe.Enabled = true))));
    }

    [Fact]
    public void Files_follow_the_chosen_servers()
    {
        var steps = Steps(p => p.DhcpServers = DhcpServerKinds.Windows | DhcpServerKinds.Isc | DhcpServerKinds.Kea | DhcpServerKinds.DnsmasqProxy);

        PlanAssert.WellFormed(steps);
        Assert.Equal(TextFileEncoding.Utf8Bom, steps.OutputFile(@"PXE\Set-NtlikePxeDhcp.ps1").Encoding);
        foreach (var name in new[] { "dhcpd-pxe.conf", "kea-client-classes.json", "dnsmasq-proxy.conf" })
        {
            Deploy.AssertLf(steps.OutputFile(@"PXE\" + name).Content);
        }

        Assert.Empty(steps.ActionsOf<PowerShellAction>());
        Assert.Empty(Steps(p => p.DhcpServers = DhcpServerKinds.None));
    }

    [Fact]
    public void Complete_files_replace_the_extracts()
    {
        var steps = Steps(p =>
        {
            p.DhcpServers = DhcpServerKinds.Isc | DhcpServerKinds.Kea;
            p.Subnet = "10.0.0.0";
            p.RangeStart = "10.0.0.100";
            p.RangeEnd = "10.0.0.200";
        });

        Assert.Contains("range 10.0.0.100 10.0.0.200;", steps.OutputFile(@"PXE\dhcpd.conf").Content);
        Assert.Contains("\"10.0.0.100 - 10.0.0.200\"", steps.OutputFile(@"PXE\kea-dhcp4.conf").Content);
    }

    [Fact]
    public void Server_name_is_resolved_during_the_build()
    {
        var root = Directory.CreateTempSubdirectory("ntlike-pxe-");
        try
        {
            var steps = Steps(p =>
            {
                p.ServerAddress = "localhost";
                p.DhcpServers = DhcpServerKinds.DnsmasqProxy | DhcpServerKinds.Windows;
            });
            var script = Assert.Single(steps.ActionsOf<PowerShellAction>()).Script;
            Deploy.AssertPowerShell51(("resolve", script));
            Assert.Contains("SERVEUR_PXE", steps.OutputFile(@"PXE\dnsmasq-proxy.conf").Content);
            Assert.Contains("$BootServer = 'localhost'", steps.OutputFile(@"PXE\Set-NtlikePxeDhcp.ps1").Content);
            if (!PwshRunner.IsAvailable)
            {
                return;
            }

            var file = Path.Combine(root.FullName, "dnsmasq-proxy.conf");
            File.WriteAllText(file, steps.OutputFile(@"PXE\dnsmasq-proxy.conf").Content);
            var result = PwshRunner.Run(script.Replace(@"C:\NTLike\Output\PXE\dnsmasq-proxy.conf", file, StringComparison.Ordinal));
            Assert.True(result.Succeeded, result.Output);
            var text = File.ReadAllText(file);
            Assert.Contains("dhcp-range=127.0.0.0,proxy,255.255.255.0", text);
            Assert.Contains("undionly.kkpxe,127.0.0.1", text);
            Assert.DoesNotContain("_PXE", text);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Windows_script_is_valid()
    {
        var script = PxePlanner.WindowsScript(PxeTests.Complete);
        Deploy.AssertCrlf(script);
        ScriptChecks.AssertPowerShell51(script);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Windows_script_configures_every_type_once_and_can_be_undone(bool scoped)
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var settings = scoped ? PxeTests.Complete with { Network = PxeNetwork.Of("10.0.0.0", "255.255.255.0") } : PxeTests.Complete with { Network = null };
        var body = "function Test-Generated {\n" + PxePlanner.WindowsScript(settings).Replace("#requires", "#", StringComparison.Ordinal) + "\n}\n";
        var result = PwshRunner.Run(FakeDhcp + body + """
            $ErrorActionPreference = 'Stop'
            Test-Generated 3>$null 6>$null
            $first = $global:S | ConvertTo-Json -Depth 6 -Compress
            Test-Generated -WarningVariable warnings 3>$null 6>$null
            $second = $global:S | ConvertTo-Json -Depth 6 -Compress
            'STATE|' + $second
            'SAME|' + ($first.Length -eq $second.Length)
            'WARN|' + @($warnings).Count
            Test-Generated -Remove 3>$null 6>$null
            'LEFT|' + ($global:S.Policies.Count + $global:S.Classes.Count + $global:S.Definitions.Count)
            """);
        Assert.True(result.Succeeded, result.Output);
        var lines = result.Output.Split('\n', StringSplitOptions.TrimEntries);
        Assert.Contains("WARN|1", lines);
        Assert.Contains("SAME|True", lines);
        Assert.Contains("LEFT|0", lines);

        using var state = JsonDocument.Parse(lines.Single(l => l.StartsWith("STATE|", StringComparison.Ordinal))["STATE|".Length..]);
        var policies = state.RootElement.GetProperty("Policies").EnumerateObject().Select(p => p.Value).ToList();
        var classes = state.RootElement.GetProperty("Classes");
        Assert.All(policies, p => Assert.Equal(scoped ? "10.0.0.0" : string.Empty, p.GetProperty("ScopeId").GetString()));

        // Décision du serveur : une seule stratégie par poste, qui donne le bon fichier.
        foreach (var (client, file) in new[]
        {
            (PxeProbeClient.Bios, "undionly.kkpxe"),
            (PxeProbeClient.UefiX64, "secureboot/snponly-shimx64.efi"),
            (new PxeProbeClient("x64 BC", 9), "secureboot/snponly-shimx64.efi"),
            (PxeProbeClient.UefiX86, "i386-efi/snponly.efi"),
            (PxeProbeClient.UefiArm64, "secureboot/arm64-efi/snponly-shimaa64.efi"),
            (PxeProbeClient.Ipxe, "default.ipxe"),
            (new PxeProbeClient("iPXE BIOS", 0, IsIpxe: true), "undionly.kkpxe"),
            (PxeProbeClient.HttpX64, "http://10.99.0.1/boot/secureboot/snponly-shimx64.efi"),
        })
        {
            var packet = DhcpPacket.ForClient(client, 1, [2, 0, 0, 0, 0, 1]);
            bool Matches(JsonElement policy, string criterion, string value)
            {
                if (policy.GetProperty(criterion).ValueKind != JsonValueKind.Array)
                {
                    return true;
                }

                var parts = policy.GetProperty(criterion).EnumerateArray().Select(e => e.GetString()!).ToList();
                var data = classes.GetProperty(parts[1].TrimEnd('*')).GetProperty("AsciiData").GetString()!;
                return value.StartsWith(data, StringComparison.Ordinal) == (parts[0] == "EQ");
            }

            var matching = policies.Where(p => Matches(p, "VendorClass", packet.VendorClass!) && Matches(p, "UserClass", client.IsIpxe ? "iPXE" : string.Empty)).ToList();
            var options = Assert.Single(matching).GetProperty("Options");
            Assert.Equal(file, options.GetProperty("67").GetString());
            Assert.Equal(client.Http, options.TryGetProperty("60", out _));
            Assert.Equal(!client.Http, options.TryGetProperty("66", out var server) && server.GetString() == "10.99.0.1");
        }
    }

    private static List<PlanStep> Steps(Action<PxeOptions> configure) =>
        PxePlanner.CreateArtifacts(Deploy.Global(Deploy.Preset(p =>
        {
            p.Deployment.Pxe.Enabled = true;
            p.Deployment.Pxe.ServerAddress = "10.0.0.5";
            configure(p.Deployment.Pxe);
        }))).ToList();
}
