using System.Net;
using System.Net.Sockets;
using System.Text;
using Ntlike.Core.Additions;
using Ntlike.Core.Catalog;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Additions;

/// <summary>Exécute les scripts des cartes et des lecteurs réseau avec des doublures des commandes de Windows.</summary>
public sealed class NetworkScriptTests : IDisposable
{
    /// <summary>Deux cartes à câble, dont une seule connectée, et une carte Wi-Fi ; l'heure n'avance que par <c>Start-Sleep</c>.</summary>
    private const string Windows = """
        $global:LASTEXITCODE = 0
        $global:Clock = [datetime]'2026-01-01'
        function Get-Date { param([string]$Format) if ($Format) { return $global:Clock.ToString($Format) } return $global:Clock }
        function Start-Sleep { param([int]$Seconds) $global:Clock = $global:Clock.AddSeconds($Seconds) }
        function Write-Call { Write-Host ('> ' + ($args -join ' ')) }
        function netsh.exe { $global:LASTEXITCODE = 0; Write-Call netsh @args; if ("$args" -match $env:NTL_FAIL) { $global:LASTEXITCODE = 1; 'refus de netsh' } }
        $global:Cards = @(
            [pscustomobject]@{ ifIndex = 3; Name = 'Wi-Fi'; InterfaceDescription = 'Intel(R) Wi-Fi 6'; MacAddress = '00-00-00-00-00-03'; Status = 'Up'; PhysicalMediaType = 'Native 802.11'; InterfaceGuid = '{3}'; HardwareInterface = $true }
            [pscustomobject]@{ ifIndex = 5; Name = 'Ethernet'; InterfaceDescription = 'Realtek [Gigabit]'; MacAddress = '00-00-00-00-00-05'; Status = 'Disconnected'; PhysicalMediaType = '802.3'; InterfaceGuid = '{5}'; HardwareInterface = $true }
            [pscustomobject]@{ ifIndex = 7; Name = 'Ethernet 2'; InterfaceDescription = 'Intel(R) Ethernet I219'; MacAddress = '00-00-00-00-00-07'; Status = 'Up'; PhysicalMediaType = '802.3'; InterfaceGuid = '{7}'; HardwareInterface = $true }
            [pscustomobject]@{ ifIndex = 9; Name = 'VPN'; InterfaceDescription = 'Contoso VPN'; MacAddress = ''; Status = 'Up'; PhysicalMediaType = ''; InterfaceGuid = '{9}'; HardwareInterface = $false }
        )
        function Get-NetAdapter { [CmdletBinding()] param([switch]$Physical) if ($Physical) { $global:Cards | Where-Object HardwareInterface } else { $global:Cards } }
        function Get-NetIPInterface { [CmdletBinding()] param($InterfaceIndex, $AddressFamily) if ($AddressFamily -ne 'IPv6' -or -not $env:NTL_NOIPV6) { [pscustomobject]@{ Dhcp = $env:NTL_DHCP } } }
        function Set-NetIPInterface { [CmdletBinding()] param($InterfaceIndex, $AddressFamily, $Dhcp) Write-Call Set-NetIPInterface $InterfaceIndex $AddressFamily $Dhcp }
        function Set-NetAdapter { [CmdletBinding(SupportsShouldProcess)] param($InputObject, $VlanID) if ($env:NTL_VLAN) { throw $env:NTL_VLAN }; Write-Call Set-NetAdapter $InputObject.Name $VlanID; $InputObject | Add-Member VlanID $VlanID -Force }
        function Rename-NetAdapter { [CmdletBinding()] param($InputObject, $NewName) Write-Call Rename-NetAdapter $InputObject.Name $NewName; $InputObject.Name = $NewName }
        function Disable-NetAdapterBinding { [CmdletBinding()] param($Name, $ComponentID) Write-Call Disable-NetAdapterBinding $Name $ComponentID }
        function Set-NetAdapterPowerManagement { [CmdletBinding()] param($Name, $WakeOnMagicPacket) Write-Call Set-NetAdapterPowerManagement $Name $WakeOnMagicPacket }
        function Set-DnsClient { [CmdletBinding()] param($InterfaceIndex, $ConnectionSpecificSuffix) Write-Call Set-DnsClient $InterfaceIndex $ConnectionSpecificSuffix }
        function Get-NetConnectionProfile { [CmdletBinding()] param($InterfaceIndex) if ($global:Clock -gt [datetime]'2026-01-01T00:00:03') { [pscustomobject]@{ NetworkCategory = 'Public' } } }
        function Set-NetConnectionProfile { [CmdletBinding()] param($InterfaceIndex, $NetworkCategory) Write-Call Set-NetConnectionProfile $InterfaceIndex $NetworkCategory }
        function Get-CimInstance { [CmdletBinding()] param($ClassName, $Filter)
            if ($ClassName -eq 'Win32_BIOS') { return [pscustomobject]@{ SerialNumber = 'SERIE1 ' } }
            if ($ClassName -eq 'Win32_LogicalDisk') { $letter = $Filter.Substring(10, 1); return $global:Disks | Where-Object { $_.Letter -eq $letter } } }
        function Invoke-CimMethod { [CmdletBinding()] param($InputObject, $MethodName, $Arguments) }
        function New-Item { [CmdletBinding()] param($ItemType, $Path, [switch]$Force) if ($Path -like 'HK*') { Write-Call New-Item $Path } else { Microsoft.PowerShell.Management\New-Item -ItemType $ItemType -Path $Path -Force } }
        function New-ItemProperty { [CmdletBinding()] param($LiteralPath, $Name, $Value, $PropertyType, [switch]$Force) Write-Call New-ItemProperty $LiteralPath $Name $Value }
        function Get-ItemProperty { [CmdletBinding()] param($LiteralPath, $Name) if ($LiteralPath -like 'HKCU:\Software\NTLike\*') { return $global:Marks }; if ($LiteralPath -like 'HKCU:\Network\*') { return $global:Remembered[$LiteralPath.Substring(14)] } }
        $global:Disks = @()
        $global:Marks = $null
        $global:Remembered = @{}

        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("ntlike-network-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Port local ouvert, à la place d'un serveur de fichiers.</summary>
    private sealed class Listener : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public Listener() => _listener.Start();

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public void Dispose() => _listener.Stop();
    }

    private void Write(string name, string script)
    {
        ScriptChecks.AssertPowerShell51(script);
        Directory.CreateDirectory(Path.Combine(_folder, "Network"));
        File.WriteAllText(Path.Combine(_folder, "Network", name), script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private List<string> Run(string body, params (string Name, string Value)[] variables)
    {
        var environment = new Dictionary<string, string>
        {
            ["NTL_FAIL"] = "jamais", ["NTL_DHCP"] = "Disabled", ["NTL_VLAN"] = string.Empty, ["NTL_NOIPV6"] = string.Empty, ["COMPUTERNAME"] = "PC-12", ["USERNAME"] = "marie",
            ["LOCALAPPDATA"] = Path.Combine(_folder, "Local"),
        };
        foreach (var (name, value) in variables)
        {
            environment[name] = value;
        }

        var run = PowerShellRunner.Run(Windows + $"$NtlikeRoot = '{_folder}'\n" + body, environment);
        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        return run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    private void WriteAdapters(params NetworkAdapterAddition[] items) => WriteAdapters(new AnsweredAdapters([], [], []), items);

    private void WriteAdapters(AnsweredAdapters answered, params NetworkAdapterAddition[] items) =>
        Write("Adapters.ps1", NetworkAdapters.Script(items, answered, Path.Combine(_folder, "Logs"), EmbeddedTemplates.ReadText("Additions/NetworkAdapters.ps1")));

    /// <summary>Passe specialize, ou post-installation dont le journal est celui de l'extrait.</summary>
    private List<string> RunAdapters(bool setup, params (string, string)[] variables) => Run(
        setup
            ? "& (Join-Path $NtlikeRoot 'Network/Adapters.ps1') -Setup\nWrite-Host 'fin'"
            : "function Write-NtlikeLog { param($Message, $Level) Write-Host \"$Level $Message\" }\ntry { & (Join-Path $NtlikeRoot 'Network\\Adapters.ps1') } catch { Write-Host ('ECHEC ' + $_.Exception.Message) }",
        variables);

    private static IEnumerable<string> Calls(IEnumerable<string> lines) => lines.Where(l => l.StartsWith("> ", StringComparison.Ordinal)).Select(l => l[2..]);

    [Fact]
    public void Fixed_addresses_go_to_the_first_connected_card()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        WriteAdapters(new NetworkAdapterAddition
        {
            Dhcp = false,
            Addresses = { "192.168.1.10/24", "192.168.1.11/24", "fd00::10/64" },
            Gateways = { "192.168.1.1", "fe80::1" },
            DnsServers = { "192.168.1.2", "192.168.1.3", "fd00::2" },
            DnsSuffix = "contoso.com",
            Metric = 5,
            Mtu = 1400,
            NewName = "LAN",
            Category = NetworkCategoryKind.Private,
            DisableNetBios = true,
            WakeOnLan = true,
        });

        var setup = Calls(RunAdapters(setup: true)).ToList();

        Assert.Equal(
            [
                "Set-NetAdapterPowerManagement Ethernet 2 Enabled",
                "netsh interface ipv4 set interface interface=7 metric=5",
                "netsh interface ipv4 set subinterface interface=7 mtu=1400 store=persistent",
                "netsh interface ipv6 set interface interface=7 metric=5",
                "netsh interface ipv6 set subinterface interface=7 mtu=1400 store=persistent",
                "netsh interface ipv4 set address name=7 source=static address=192.168.1.10 mask=255.255.255.0 gateway=192.168.1.1",
                "netsh interface ipv4 delete address name=7 address=192.168.1.11",
                "netsh interface ipv4 add address name=7 address=192.168.1.11 mask=255.255.255.0",
                "netsh interface ipv6 delete address interface=7 address=fd00::10",
                "netsh interface ipv6 add address interface=7 address=fd00::10/64",
                "netsh interface ipv6 delete route prefix=::/0 interface=7 nexthop=fe80::1",
                "netsh interface ipv6 add route prefix=::/0 interface=7 nexthop=fe80::1",
                "netsh interface ipv4 set dnsservers name=7 source=static address=192.168.1.2 validate=no",
                "netsh interface ipv4 add dnsservers name=7 address=192.168.1.3 index=2 validate=no",
                "netsh interface ipv6 set dnsservers name=7 source=static address=fd00::2 validate=no",
                "Set-DnsClient 7 contoso.com",
                @"New-Item HKLM:\SYSTEM\CurrentControlSet\Services\NetBT\Parameters\Interfaces\Tcpip_{7}",
                @"New-ItemProperty HKLM:\SYSTEM\CurrentControlSet\Services\NetBT\Parameters\Interfaces\Tcpip_{7} NetbiosOptions 2",
                "Rename-NetAdapter Ethernet 2 LAN",
            ],
            setup);
        Assert.Contains("réglée", File.ReadAllText(Path.Combine(_folder, "Logs", "NetworkAdapters.log")));

        // Second passage : même carte, même si une autre est connectée entre-temps, puis le type de réseau.
        var after = RunAdapters(setup: false);
        Assert.Contains("netsh interface ipv4 set address name=7 source=static address=192.168.1.10 mask=255.255.255.0 gateway=192.168.1.1", Calls(after));
        Assert.Contains("Set-NetConnectionProfile 7 Private", Calls(after));
        Assert.DoesNotContain(after, l => l.StartsWith("ECHEC", StringComparison.Ordinal));
    }

    /// <summary>
    /// L'horloge est souvent remise à l'heure à l'arrivée du réseau : les attentes gardent leur durée, et un réseau que Windows classe
    /// quelques secondes plus tard reçoit son type.
    /// </summary>
    [Theory]
    [InlineData("", 4, true)]
    [InlineData("function Get-NetConnectionProfile { }", 60, false)]
    [InlineData("$global:Cards | ForEach-Object { $_.Status = 'Disconnected' }", 20, true)]
    [InlineData("$global:Cards = @()", 30, false)]
    public void Waits_last_as_long_when_the_clock_is_corrected(string windows, int seconds, bool typed)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        foreach (var hours in new[] { 7, -7 })
        {
            WriteAdapters(new NetworkAdapterAddition { Category = NetworkCategoryKind.Private });

            var lines = Run($$"""
                $global:Slept = 0
                function Start-Sleep {
                    param([int]$Seconds)
                    $global:Clock = $global:Clock.AddSeconds($Seconds).AddHours($(if ($global:Slept -eq 0) { {{hours}} } else { 0 }))
                    $global:Slept += $Seconds
                    if ($global:Slept -gt 600) { throw 'attente sans fin' }
                }
                function Get-NetConnectionProfile { [CmdletBinding()] param($InterfaceIndex) if ($global:Slept -gt 3) { [pscustomobject]@{ NetworkCategory = 'Public' } } }
                function Write-NtlikeLog { param($Message, $Level) Write-Host "$Level $Message" }
                {{windows}}
                & (Join-Path $NtlikeRoot 'Network/Adapters.ps1')
                Write-Host "attente $global:Slept s"
                """);

            Assert.Contains($"attente {seconds} s", lines);
            Assert.Equal(typed, Calls(lines).Any(c => c.StartsWith("Set-NetConnectionProfile ", StringComparison.Ordinal)));
            File.Delete(Path.Combine(_folder, "Network", "Adapters.state"));
        }
    }

    [Fact]
    public void Automatic_address_is_restored_and_can_keep_a_fixed_one()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        WriteAdapters(new NetworkAdapterAddition { Match = "00:00:00:00:00:05", Addresses = { "10.0.0.5/8" }, Gateways = { "10.0.0.1" }, DisableIpv6 = true, Vlan = 20 });
        Assert.Equal(
            [
                "Set-NetAdapter Ethernet 20",
                "Disable-NetAdapterBinding Ethernet ms_tcpip6",
                "netsh interface ipv4 set address name=5 source=dhcp",
                "netsh interface ipv4 set interface interface=5 dhcpstaticipcoexistence=enabled",
                "netsh interface ipv4 delete address name=5 address=10.0.0.5",
                "netsh interface ipv4 add address name=5 address=10.0.0.5 mask=255.0.0.0",
                "netsh interface ipv4 delete route prefix=0.0.0.0/0 interface=5 nexthop=10.0.0.1",
                "netsh interface ipv4 add route prefix=0.0.0.0/0 interface=5 nexthop=10.0.0.1",
            ],
            Calls(RunAdapters(setup: true)));

        WriteAdapters(new NetworkAdapterAddition { Match = "Ethernet" });
        Assert.Empty(Calls(RunAdapters(setup: true, ("NTL_DHCP", "Enabled"))));
        WriteAdapters(new NetworkAdapterAddition { Match = "Ethernet", Dhcp = false });
        Assert.Equal(["Set-NetIPInterface 5 IPv4 Disabled"], Calls(RunAdapters(setup: true)));
    }

    /// <summary>IPv6 absent de l'ordinateur ou de la carte : rien n'y est réglé, et ce n'est pas une erreur.</summary>
    [Fact]
    public void Nothing_is_asked_to_a_missing_ipv6()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        WriteAdapters(new NetworkAdapterAddition { Match = "Ethernet", Metric = 5, Mtu = 1400 });
        Assert.Equal(
            ["netsh interface ipv4 set interface interface=5 metric=5", "netsh interface ipv4 set subinterface interface=5 mtu=1400 store=persistent"],
            Calls(RunAdapters(setup: false, ("NTL_NOIPV6", "1"), ("NTL_DHCP", "Enabled"))));

        WriteAdapters(new NetworkAdapterAddition { Match = "Ethernet", Mtu = 900 });
        Assert.Equal(["netsh interface ipv4 set subinterface interface=5 mtu=900 store=persistent"], Calls(RunAdapters(setup: false, ("NTL_DHCP", "Enabled"))));

        WriteAdapters(new NetworkAdapterAddition { Match = "Ethernet", DisableIpv6 = true, Addresses = { "fd00::10/64" }, Gateways = { "fe80::1" }, DnsServers = { "fd00::2" } });
        Assert.Equal(["Disable-NetAdapterBinding Ethernet ms_tcpip6"], Calls(RunAdapters(setup: false, ("NTL_DHCP", "Enabled"))));
    }

    /// <summary>« L'objet existe déjà » au second passage : l'adresse est reprise depuis le début ; un VLAN déjà réglé ne coupe pas la carte.</summary>
    [Fact]
    public void An_address_left_by_the_first_run_is_replaced()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        WriteAdapters(new NetworkAdapterAddition { Match = "Ethernet", Dhcp = false, Addresses = { "10.0.0.5/8" }, Vlan = 3 });
        var lines = Run("""
            function netsh.exe { Write-Call netsh @args; $global:LASTEXITCODE = 0; if ("$args" -like '*source=static*' -and -not $global:Reset) { $global:LASTEXITCODE = 1 }; if ("$args" -like '*source=dhcp*') { $global:Reset = $true } }
            ($global:Cards | Where-Object ifIndex -eq 5) | Add-Member VlanID 3
            & (Join-Path $NtlikeRoot 'Network/Adapters.ps1')
            """);
        const string Static = "netsh interface ipv4 set address name=5 source=static address=10.0.0.5 mask=255.0.0.0 gateway=none";
        Assert.Equal([Static, "netsh interface ipv4 set address name=5 source=dhcp", Static], Calls(lines));
    }

    /// <summary>Chaque ligne ne concerne que ses postes ; une carte déjà réglée n'est pas reprise.</summary>
    [Fact]
    public void Rows_choose_their_computer_and_their_card()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        static NetworkAdapterAddition Row(string? match, int metric, params string[] computers) => new() { Match = match, Metric = metric, DisableIpv6 = true, Computers = [.. computers] };
        WriteAdapters(
            Row("Ethernet", 1, "AUTRE", "PC-9*"),
            Row("Realtek [G*", 2, "pc-1?"),
            Row("Intel*", 3, "SERIE1"),
            Row("Eth*", 4),
            Row(null, 5, "00:00:00:00:00:03"),
            Row("AA-BB-CC-DD-EE-FF", 6),
            Row("Absente", 7));
        var lines = RunAdapters(setup: false, ("NTL_DHCP", "Enabled"));
        Assert.Equal(
            ["interface=5 metric=2", "interface=3 metric=3", "interface=7 metric=3"],
            Calls(lines).Where(c => c.Contains("metric=", StringComparison.Ordinal)).Select(c => string.Join(' ', c.Split(' ')[^2..])));
        Assert.Contains("Warning Aucune carte ne correspond à Absente.", lines);
        Assert.DoesNotContain(lines, l => l.Contains("AA-BB", StringComparison.Ordinal));
    }

    [Fact]
    public void A_refused_setting_does_not_stop_the_others_nor_the_installation()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        WriteAdapters(new NetworkAdapterAddition { Match = "Ethernet", Dhcp = false, Addresses = { "10.0.0.5/8" }, DnsServers = { "10.0.0.1" }, Vlan = 3 });
        var setup = RunAdapters(setup: true, ("NTL_VLAN", "Pilote incompatible"), ("NTL_FAIL", "set address"));
        Assert.Contains("> netsh interface ipv4 set dnsservers name=5 source=static address=10.0.0.1 validate=no", setup);
        Assert.Equal("fin", setup[^1]);
        Assert.Contains("Pilote incompatible", File.ReadAllText(Path.Combine(_folder, "Logs", "NetworkAdapters.log")));

        var after = RunAdapters(setup: false, ("NTL_VLAN", "Pilote incompatible"), ("NTL_FAIL", "set address"));
        Assert.StartsWith("ECHEC Cartes réseau : Carte Ethernet, VLAN : Pilote incompatible ; Carte Ethernet, adresses : netsh interface ipv4 set address", after[^1]);
        Assert.EndsWith("refus de netsh", after[^1]);
    }

    /// <summary>Ce qu'un fragment du fichier de réponses règle est gardé, même après le changement de nom de la carte.</summary>
    [Fact]
    public void Settings_of_the_answer_file_are_kept()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        WriteAdapters(
            new AnsweredAdapters(["Ethernet"], [], ["00-00-00-00-00-05"]),
            new NetworkAdapterAddition { Match = "Ethernet", Dhcp = false, Addresses = { "10.0.0.5/8" }, DnsServers = { "10.0.0.1" }, DisableNetBios = true, NewName = "LAN" });
        Assert.Equal(["netsh interface ipv4 set dnsservers name=5 source=static address=10.0.0.1 validate=no", "Rename-NetAdapter Ethernet LAN"], Calls(RunAdapters(setup: true)));
        var after = Run("($global:Cards | Where-Object ifIndex -eq 5).Name = 'LAN'\n& (Join-Path $NtlikeRoot 'Network/Adapters.ps1')");
        Assert.Equal(["netsh interface ipv4 set dnsservers name=5 source=static address=10.0.0.1 validate=no"], Calls(after));
    }

    private const string Session = """
        function Test-Path { param($LiteralPath) if ($LiteralPath -like 'HK*') { return $false } Microsoft.PowerShell.Management\Test-Path -LiteralPath $LiteralPath }
        $global:Tries = 0
        function New-Object {
            param([Parameter(Position = 0)][string]$TypeName, [Parameter(Position = 1)][object[]]$ArgumentList, $ComObject, $Property)
            if (-not $ComObject) { return (Microsoft.PowerShell.Utility\New-Object -TypeName $TypeName -ArgumentList $ArgumentList) }
            $network = [pscustomobject]@{}
            $network | Add-Member -MemberType ScriptMethod -Name RemoveNetworkDrive -Value { Write-Call remove @args }
            $network | Add-Member -MemberType ScriptMethod -Name MapNetworkDrive -Value {
                $global:Tries++
                Write-Call map @args
                if ($env:NTL_CODE) { throw ([System.Runtime.InteropServices.COMException]::new('refusé', [int]$env:NTL_CODE)) }
            }
            return $network
        }

        """;

    private const string RunDrives = "& (Join-Path $NtlikeRoot 'Network/Drives.ps1') -NoWindow\nWrite-Host \"essais $global:Tries, $(($global:Clock - [datetime]'2026-01-01').TotalSeconds) s\"";

    private void WriteDrives(int port, params (string Letter, string Path, string? Label, string? Account, bool Once)[] drives)
    {
        var items = drives.Select((d, i) => (object?)new Ntlike.Core.Media.PsObject(("Index", i), ("Letter", d.Letter), ("Path", d.Path), ("Label", d.Label), ("Account", d.Account), ("Once", d.Once))).ToList();
        var script = NetworkDrives.Script(items, EmbeddedTemplates.ReadText("Additions/NetworkDrives.ps1"));
        ScriptChecks.AssertPowerShell51(script);

        // DPAPI et le port 445 n'existent pas ici : doublures de ces deux points seulement.
        Write("Drives.ps1", script
            .Replace("[System.Security.Cryptography.ProtectedData]::Protect([System.Text.Encoding]::UTF8.GetBytes($Text), $null, 'LocalMachine')", "[System.Text.Encoding]::UTF8.GetBytes($Text)", StringComparison.Ordinal)
            .Replace("[System.Security.Cryptography.ProtectedData]::Unprotect([Convert]::FromBase64String($Text), $null, 'LocalMachine')", "[Convert]::FromBase64String($Text)", StringComparison.Ordinal)
            .Replace("Add-Type -AssemblyName System.Security", string.Empty, StringComparison.Ordinal)
            .Replace("@($ntlServer, 445)", $"@($ntlServer, {port})", StringComparison.Ordinal));
    }

    private string Log => File.ReadAllText(Path.Combine(_folder, "Local", "NTLike", "NetworkDrives.log"));

    [Fact]
    public void Drives_are_connected_with_the_account_of_the_user_or_the_shared_one()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var server = new Listener();
        WriteDrives(server.Port, ("S", @"\\127.0.0.1\commun", "Commun", null, false), ("U", @"\\127.0.0.1\%USERNAME%$", null, @"CONTOSO\lecture", false), ("P", @"\\127.0.0.1\projets\", null, null, true));
        var lines = Run(Session + "& (Join-Path $NtlikeRoot 'Network/Drives.ps1') -Save @([pscustomobject]@{ Index = 1; Password = \"l'été|1\" })\n" + RunDrives);

        Assert.Equal(
            [
                @"map S: \\127.0.0.1\commun False",
                @"New-Item HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\MountPoints2\##127.0.0.1#commun",
                @"New-ItemProperty HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\MountPoints2\##127.0.0.1#commun _LabelFromReg Commun",
                @"map U: \\127.0.0.1\marie$ False CONTOSO\lecture l'été|1",
                @"map P: \\127.0.0.1\projets\ True",
                @"New-Item HKCU:\Software\NTLike\NetworkDrives",
                @"New-ItemProperty HKCU:\Software\NTLike\NetworkDrives P \\127.0.0.1\projets\",
            ],
            Calls(lines));
        Assert.Equal("essais 3, 0 s", lines[^1]);
        Assert.DoesNotContain("été", File.ReadAllText(Path.Combine(_folder, "Network", "Drives.secrets")) + Log);
    }

    [Fact]
    public void Existing_drives_are_respected()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var server = new Listener();
        WriteDrives(server.Port, ("D", @"\\127.0.0.1\a", null, null, false), ("S", @"\\127.0.0.1\b", null, null, false), ("T", @"\\127.0.0.1\c", null, null, false), ("P", @"\\127.0.0.1\d", null, null, true));
        var lines = Run(Session + """
            $global:Disks = @([pscustomobject]@{ Letter = 'D'; DriveType = 3 }, [pscustomobject]@{ Letter = 'S'; DriveType = 4; ProviderName = '\\127.0.0.1\B' }, [pscustomobject]@{ Letter = 'T'; DriveType = 4; ProviderName = '\\autre\c' })
            $global:Marks = [pscustomobject]@{ P = '\\127.0.0.1\d' }

            """ + RunDrives);
        Assert.Equal(["remove T: True True", @"map T: \\127.0.0.1\c False"], Calls(lines));
        Assert.Contains("D: est un disque du poste", Log);

        // Retenu par le profil sans être connecté : sa lettre est libérée d'abord.
        lines = Run(Session + """
            $global:Remembered = @{ S = [pscustomobject]@{ RemotePath = '\\ancien\b' } }
            $global:Disks = @([pscustomobject]@{ Letter = 'T'; DriveType = 4; ProviderName = '\\127.0.0.1\c' })
            $global:Marks = [pscustomobject]@{ P = '\\127.0.0.1\d' }

            """ + RunDrives);
        Assert.Equal(["remove S: True True", @"map S: \\127.0.0.1\b False"], Calls(lines).Where(c => !c.Contains(" D:", StringComparison.Ordinal)).Take(2));
    }

    /// <summary>Le serveur absent est attendu cinq minutes ; un mot de passe refusé n'est essayé qu'une fois.</summary>
    [Theory]
    [InlineData(null, "essais 0, 300 s", "S: serveur injoignable.")]
    [InlineData("-2147023570", "essais 1, 0 s", "S: non connecté : refusé")]
    [InlineData("-2147024843", "essais 9, 300 s", "S: serveur injoignable.")]
    public void Only_network_errors_are_tried_again(string? code, string expected, string log)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        int port;
        using (var closed = new Listener())
        {
            port = closed.Port;
        }

        using var server = code is null ? null : new Listener();
        WriteDrives(server?.Port ?? port, ("S", @"\\127.0.0.1\a", null, null, false));
        var lines = Run(Session + RunDrives, ("NTL_CODE", code ?? string.Empty));
        Assert.Equal(expected, lines[^1]);
        Assert.Contains(log, Log);
    }

    [Fact]
    public void Server_and_port_are_read_from_the_path()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        WriteDrives(445, ("S", @"\\srv\a", null, null, false));
        var functions = File.ReadAllText(Path.Combine(_folder, "Network", "Drives.ps1"));
        var start = functions.IndexOf("function Get-NtlWebEndpoint", StringComparison.Ordinal);
        var end = functions.IndexOf("# Un serveur absent", StringComparison.Ordinal);
        var lines = Run(functions[start..end] + """
            foreach ($path in @('\\srv\a\b', '\\srv@SSL\DavWWWRoot', '\\srv@SSL@8443\a', '\\srv@8080\a', 'https://nuage.contoso.com/dav', 'http://nuage:81/')) { Write-Host ((Get-NtlEndpoint $path) -join ':') }
            """, ("HTTPS_PROXY", string.Empty), ("https_proxy", string.Empty), ("HTTP_PROXY", string.Empty), ("http_proxy", string.Empty), ("ALL_PROXY", string.Empty), ("all_proxy", string.Empty));
        Assert.Equal(["srv:445", "srv:443", "srv:8443", "srv:8080", "nuage.contoso.com:443", "nuage:81"], lines);

        // Derrière un proxy, c'est lui qu'il faut joindre.
        lines = Run(functions[start..end] + """
            foreach ($path in @('\\srv\a', 'https://nuage.contoso.com/dav')) { Write-Host ((Get-NtlEndpoint $path) -join ':') }
            """, ("HTTPS_PROXY", "http://proxy:3128"), ("https_proxy", "http://proxy:3128"));
        // Windows lit le proxy de la session, pas ces variables.
        Assert.Equal("srv:445", lines[0]);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal("proxy:3128", lines[1]);
        }
    }

    /// <summary>Extraits complets, comme les écrit le module.</summary>
    [Fact]
    public void Hooks_save_the_passwords_register_the_task_and_set_the_proxy()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var preset = new Preset();
        preset.Additions.NetworkDrives.Add(new NetworkDriveAddition { Letter = "s", Path = @"\\srv\a", Account = "lecture", Password = SecretValue.FromPlain("p'wd") });
        preset.Additions.Proxy = new ProxyAddition { Server = "proxy:3128", Exceptions = { "*.contoso.com", "<local>" }, AutoConfigUrl = "http://proxy/proxy.pac" };
        var context = TestContexts.Create(preset, inputs: new InMemoryPlanInputs());
        _ = AdditionsPlanner.Apply(context).ToList();
        Write("Drives.ps1", "param([object[]]$Save)\n$Save | ForEach-Object { Write-Host \"secret $($_.Index) $($_.Password)\" }");
        var hooks = string.Join("\n", context.Contributions.SetupCompleteHooks.OrderBy(h => h.Order).Select(h => h.PowerShell));
        var lines = Run("""
            $env:SystemRoot = '/windows'
            function Write-NtlikeLog { param($Message, $Level) Write-Host "$Level $Message" }
            function Register-ScheduledTask { [CmdletBinding()] param($TaskPath, $TaskName, $Xml, [switch]$Force) Write-Call task $TaskPath$TaskName (([xml]$Xml).Task.Principals.Principal.GroupId) }
            function Invoke-NtlikeProcess { param($FilePath, $ArgumentList, $SuccessExitCodes, $TimeoutMinutes) Write-Call $ArgumentList.Replace($NtlikeRoot, '')
                if ($ArgumentList -like '*advproxy*') { Write-Host (Get-Content -Raw (Join-Path $NtlikeRoot 'proxy.json')); throw 'commande inconnue' } }

            """ + hooks);
        Assert.Equal(
            [
                "> winhttp set proxy proxy-server=\"proxy:3128\" bypass-list=\"*.contoso.com;<local>\"",
                $"> winhttp set advproxy setting-scope=machine settings-file=\"{Path.DirectorySeparatorChar}proxy.json\"",
                "{\"Proxy\":\"proxy:3128\",\"ProxyBypass\":\"*.contoso.com;\\u003Clocal\\u003E\",\"AutoconfigUrl\":\"http://proxy/proxy.pac\",\"AutoDetect\":false}",
                "Warning Script de configuration ignoré par les services de Windows : commande inconnue",
                "secret 0 p'wd",
                @"> task \NTLike\NetworkDrives S-1-5-32-545",
                "Lecteurs réseau : tâche de connexion créée.",
            ],
            lines);
        Assert.False(File.Exists(Path.Combine(_folder, "proxy.json")));
    }

    /// <summary>Lecture seule : noms des commandes et des propriétés dont dépend le script des cartes.</summary>
    [WindowsFact]
    public void Windows_has_the_commands_and_properties_of_the_scripts()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var run = PowerShellRunner.Run("""
            $missing = @()
            foreach ($pair in @('Get-NetAdapter:Physical', 'Set-NetAdapter:VlanID', 'Rename-NetAdapter:NewName', 'Disable-NetAdapterBinding:ComponentID', 'Set-NetAdapterPowerManagement:WakeOnMagicPacket',
                    'Set-NetIPInterface:Dhcp', 'Set-DnsClient:ConnectionSpecificSuffix', 'Set-NetConnectionProfile:NetworkCategory', 'Register-ScheduledTask:Xml')) {
                $name, $parameter = $pair.Split(':')
                $command = Get-Command $name -ErrorAction SilentlyContinue
                if (-not $command -or -not $command.Parameters.ContainsKey($parameter)) { $missing += $pair }
            }
            foreach ($card in @(Get-NetAdapter)) {
                foreach ($property in 'ifIndex', 'Name', 'InterfaceDescription', 'MacAddress', 'Status', 'PhysicalMediaType', 'InterfaceGuid') { if (-not $card.PSObject.Properties[$property]) { $missing += "carte.$property" } }
            }
            $network = New-Object -ComObject WScript.Network
            foreach ($method in 'MapNetworkDrive', 'RemoveNetworkDrive') { if (-not ($network | Get-Member -Name $method)) { $missing += $method } }
            Add-Type -AssemblyName System.Security -ErrorAction SilentlyContinue
            Write-Host ('manque:' + ($missing -join ','))
            """);
        Assert.Contains("manque:", run.StandardOutput);
        Assert.DoesNotMatch("manque:[^\\s]", run.StandardOutput);
    }
}
