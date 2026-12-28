using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Tests.Deployment.Pxe;

/// <summary>Diagnostic PXE : messages, décisions, et lecture TFTP sur l'interface locale.</summary>
public sealed class PxeProbeTests
{
    [Fact]
    public void Discover_carries_the_client_architecture()
    {
        var bytes = DhcpPacket.ForClient(PxeProbeClient.Ipxe, 0x01020304, [2, 1, 2, 3, 4, 5]).ToBytes();

        Assert.True(DhcpPacket.TryParse(bytes, out var packet));
        Assert.False(packet.IsReply);
        Assert.Equal(0x01020304u, packet.TransactionId);
        Assert.Equal(new byte[] { 2, 1, 2, 3, 4, 5 }, packet.HardwareAddress);
        Assert.Equal(DhcpMessageType.Discover, packet.MessageType);
        Assert.StartsWith("PXEClient:Arch:00007:", packet.VendorClass);
        Assert.Equal(new byte[] { 0, 7 }, packet.Options[93]);
        Assert.Equal("iPXE"u8.ToArray(), packet.Options[77]);
        Assert.Equal(0x80, bytes[10]);
    }

    [Fact]
    public void Reply_options_are_read_even_when_overloaded_or_split()
    {
        var reply = PxeTests.Offer(PxeProbeClient.Bios, "10.0.0.1", null).Packet;
        var bytes = new DhcpPacket
        {
            IsReply = true,
            YourAddress = reply.YourAddress,
            Options = new Dictionary<byte, byte[]> { [53] = [2], [52] = [1] },
        }.ToBytes();
        new byte[] { 67, 3, (byte)'a', (byte)'.', (byte)'b', 67, 2, (byte)'c', 0, 255 }.CopyTo(bytes, 108);

        Assert.True(DhcpPacket.TryParse(bytes, out var packet));
        Assert.Equal("a.bc", packet.BootFile);
        Assert.Empty(packet.FileField);
        Assert.False(DhcpPacket.TryParse(bytes.AsSpan(0, 200), out _));
        bytes[^1] = 0;
        Array.Fill<byte>(bytes, 0, 240, bytes.Length - 240);
        bytes[^2] = 66;
        bytes[^1] = 9;
        Assert.False(DhcpPacket.TryParse(bytes, out _));
    }

    [Fact]
    public void First_menu_entry_is_read_from_vendor_options()
    {
        var packet = new DhcpPacket { Options = new Dictionary<byte, byte[]> { [43] = [6, 1, 3, 9, 6, 0x80, 0x01, 3, (byte)'P', (byte)'X', (byte)'E', 255] } };
        Assert.Equal((ushort)0x8001, packet.FirstBootItem);
        Assert.Null(new DhcpPacket { Options = new Dictionary<byte, byte[]> { [43] = [9, 40, 1] } }.FirstBootItem);
    }

    [Fact]
    public async Task Healthy_network_has_no_remedy()
    {
        var network = new FakeNetwork
        {
            Offers = [Bios(), X64(), Ipxe()],
            Files =
            {
                ["undionly.kkpxe"] = [1, 2, 3],
                ["secureboot/snponly-shimx64.efi"] = PxeTests.Executable(0x8664),
                ["default.ipxe"] = Encoding.ASCII.GetBytes("#!ipxe\nparams\nchain http://10.0.0.5/fog/service/ipxe/boot.php##params\n"),
            },
            Pages = { ["http://10.0.0.5/fog/service/ipxe/boot.php"] = "#!ipxe\n"u8.ToArray() },
        };

        var report = await new PxeProbe(new PxeProbeOptions { ExpectedServer = "10.0.0.5" }, network).RunAsync();

        Assert.True(report.Succeeded);
        Assert.All(report.Checks, c => Assert.True(c.Status == PxeCheckStatus.Ok && c.Remedy is null, c.ToString()));
        Assert.Equal(["DHCP", "BIOS", "UEFI x64", "iPXE", "TFTP", "TFTP", "TFTP", "FOG"], report.Checks.Select(c => c.Subject));
    }

    [Fact]
    public async Task No_answer_stops_at_dhcp()
    {
        var report = await new PxeProbe(new PxeProbeOptions(), new FakeNetwork()).RunAsync();

        var check = Assert.Single(report.Checks);
        Assert.Equal(PxeCheckStatus.Error, check.Status);
        Assert.Contains("UDP 68", check.Remedy);
    }

    [Fact]
    public void Contradicting_servers_are_named()
    {
        PxeOffer[] offers = [Bios(), PxeTests.Offer(PxeProbeClient.Bios, "10.0.0.2", "pxelinux.0", next: "10.0.0.9")];

        var checks = PxeDiagnostic.Servers(offers, [PxeProbeClient.Bios]).ToList();

        Assert.Contains(checks, c => c.Subject == "DHCP" && c.Status == PxeCheckStatus.Warning && c.Message.Contains("10.0.0.1, 10.0.0.2", StringComparison.Ordinal));
        Assert.Contains(checks, c => c.Subject == "BIOS" && c.Message.Contains("pxelinux.0 (10.0.0.2)", StringComparison.Ordinal));
    }

    [Fact]
    public void Option_60_without_a_boot_server_is_an_error()
    {
        PxeOffer[] offers = [PxeTests.Offer(PxeProbeClient.UefiX64, "10.0.0.1", null, vendorClass: "PXEClient")];
        Assert.Contains(PxeDiagnostic.Servers(offers, [PxeProbeClient.UefiX64]), c => c is { Subject: "Option 60", Status: PxeCheckStatus.Error });
    }

    [Fact]
    public async Task Proxy_wins_and_is_asked_on_its_own_port()
    {
        var silent = PxeTests.Offer(PxeProbeClient.UefiX64, "10.0.0.7", null, address: "0.0.0.0", vendorClass: "PXEClient");
        var network = new FakeNetwork
        {
            Offers = [X64(), silent],
            BootServer = PxeTests.Offer(PxeProbeClient.UefiX64, "10.0.0.7", "snponly.efi", address: "0.0.0.0", next: "10.0.0.7", vendorClass: "PXEClient"),
            Files = { ["snponly.efi"] = PxeTests.Executable(0x8664) },
        };

        var report = await new PxeProbe(new PxeProbeOptions { Clients = [PxeProbeClient.UefiX64] }, network).RunAsync();

        Assert.Contains(report.Checks, c => c is { Subject: "proxyDHCP", Status: PxeCheckStatus.Ok });
        Assert.Contains(report.Checks, c => c.Subject == "UEFI x64" && c.Message.Contains("Secure Boot", StringComparison.Ordinal));
        Assert.Contains(report.Checks, c => c.Subject == "TFTP" && c.Message.Contains("tftp://10.0.0.7/snponly.efi", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("BIOS", 0, false, "snponly.efi", "10.0.0.5", "poste BIOS")]
    [InlineData("UEFI x64", 7, false, "undionly.kkpxe", "10.0.0.5", "poste UEFI")]
    [InlineData("UEFI x64", 7, false, "secureboot/snponly-shimx64.efi", "10.0.0.8", "au lieu de 10.0.0.5")]
    [InlineData("UEFI x64", 7, false, null, "10.0.0.5", "Aucun fichier")]
    public void Wrong_announcements_are_errors(string name, int architecture, bool ipxe, string? file, string server, string expected)
    {
        var target = new PxeBootTarget(new PxeProbeClient(name, architecture, ipxe), server, file, "10.0.0.1", Answered: true);
        var check = Assert.Single(PxeDiagnostic.Targets([target], ["10.0.0.5"], "10.0.0.5"));
        Assert.Equal(PxeCheckStatus.Error, check.Status);
        Assert.Contains(expected, check.Message);
        Assert.NotNull(check.Remedy);
    }

    [Fact]
    public void Ipxe_that_receives_the_firmware_file_loops()
    {
        PxeBootTarget[] targets =
        [
            new(PxeProbeClient.UefiX64, "10.0.0.5", "secureboot/snponly-shimx64.efi", "10.0.0.1", true),
            new(PxeProbeClient.Ipxe, "10.0.0.5", "secureboot/snponly-shimx64.efi", "10.0.0.1", true),
        ];
        Assert.Contains(PxeDiagnostic.Targets(targets, [], null), c => c is { Subject: "iPXE", Status: PxeCheckStatus.Error } && c.Message.Contains("boucle", StringComparison.Ordinal));
    }

    /// <summary>WDS donne iPXE à iPXE : le script lu à côté de lui, ou à la racine avec des « \ », arrête la boucle.</summary>
    [Theory]
    [InlineData("Boot/NTLike/snponly.efi", "Boot/NTLike/autoexec.ipxe")]
    [InlineData(@"Boot\NTLike\snponly.efi", "autoexec.ipxe")]
    public async Task Wds_gives_a_script_to_ipxe(string program, string script)
    {
        const string address = "http://10.0.0.5/ntlike/Labo/boot.ipxe";
        PxeOffer Offer(PxeProbeClient client) => PxeTests.Offer(client, "10.0.0.5", program, address: "0.0.0.0", next: "10.0.0.5", vendorClass: "PXEClient");
        var network = new FakeNetwork
        {
            Offers = [Offer(PxeProbeClient.UefiX64), Offer(PxeProbeClient.Ipxe), PxeTests.Offer(PxeProbeClient.UefiX64, "10.0.0.1", null), PxeTests.Offer(PxeProbeClient.Ipxe, "10.0.0.1", null)],
            Files = { [program] = PxeTests.Executable(0x8664), [script] = Encoding.ASCII.GetBytes($"#!ipxe\nset ntl-script {address}\n") },
        };
        var options = new PxeProbeOptions { Clients = [PxeProbeClient.UefiX64, PxeProbeClient.Ipxe] };

        var broken = await new PxeProbe(options, network).RunAsync();
        Assert.Contains(broken.Checks, c => c.Status == PxeCheckStatus.Error && c.Message.Contains(address, StringComparison.Ordinal));
        Assert.DoesNotContain(broken.Checks, c => c.Message.Contains("boucle", StringComparison.Ordinal));

        network.Pages[address] = "#!ipxe\n"u8.ToArray();
        var report = await new PxeProbe(options, network).RunAsync();
        Assert.True(report.Succeeded, string.Join('\n', report.Checks));
        Assert.Contains(report.Checks, c => c.Message.Contains("tftp://10.0.0.5/" + script, StringComparison.Ordinal));

        network.Files.Remove(script);
        Assert.Contains((await new PxeProbe(options, network).RunAsync()).Checks, c => c.Message.Contains("boucle", StringComparison.Ordinal));
    }

    /// <summary>Le serveur du preset est celui du script : WDS, qui envoie iPXE, peut en être un autre.</summary>
    [Fact]
    public void Wds_server_is_not_compared_with_the_one_of_the_preset()
    {
        var preset = new Preset();
        (preset.Deployment.Pxe.Enabled, preset.Deployment.Pxe.ServerAddress) = (true, "10.0.0.5");
        Assert.Equal("10.0.0.5", PxeProbeOptions.FromPreset(preset.Deployment).ExpectedServer);
        preset.Deployment.Pxe.DhcpServers = DhcpServerKinds.Wds;
        Assert.Null(PxeProbeOptions.FromPreset(preset.Deployment).ExpectedServer);
    }

    [Theory]
    [InlineData(0xAA64, "x64")]
    [InlineData(0, "exécutable UEFI")]
    public void Content_must_match_the_architecture(int machine, string expected)
    {
        var head = machine == 0 ? [1, 2, 3] : PxeTests.Executable((ushort)machine);
        var target = new PxeBootTarget(PxeProbeClient.UefiX64, "10.0.0.5", "a.efi", "10.0.0.1", true);
        var check = Assert.Single(PxeDiagnostic.File(target, new PxeFileResult("tftp://10.0.0.5/a.efi") { Head = head, Size = 3 }));
        Assert.Equal(PxeCheckStatus.Error, check.Status);
        Assert.Contains(expected, check.Message);
    }

    [Fact]
    public void Certificate_is_judged_with_the_boot_file()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var page = new PxeFileResult("https://fog/fog/service/ipxe/boot.php") { Head = "#!ipxe"u8.ToArray(), CertificateExpires = now.AddYears(1), PrivateCertificate = true };

        Assert.Contains(PxeDiagnostic.Script(page, microsoftChain: true, now), c => c is { Subject: "Certificat", Status: PxeCheckStatus.Error } && c.Remedy!.Contains("secureboot-local/", StringComparison.Ordinal));
        Assert.All(PxeDiagnostic.Script(page, microsoftChain: false, now), c => Assert.Equal(PxeCheckStatus.Ok, c.Status));
        Assert.Contains(PxeDiagnostic.Script(page with { CertificateExpires = now.AddDays(10) }, false, now), c => c.Status == PxeCheckStatus.Warning && c.Message.Contains("10 jours", StringComparison.Ordinal));
        Assert.Contains(PxeDiagnostic.Script(page with { CertificateExpires = now.AddDays(-1) }, false, now), c => c.Status == PxeCheckStatus.Error);
        Assert.Contains(PxeDiagnostic.Script(page with { Head = "<html>"u8.ToArray() }, false, now), c => c is { Subject: "FOG", Status: PxeCheckStatus.Error });
    }

    [Fact]
    public void Options_follow_the_preset()
    {
        var deployment = new DeploymentOptions();
        deployment.Pxe.Enabled = true;
        deployment.Pxe.BiosBootFile = "";
        deployment.Pxe.HttpBootUrl = "http://10.0.0.5/tftp";
        deployment.Fog.Enabled = true;
        deployment.Fog.ServerUrl = "https://fog.local/fog";

        var options = PxeProbeOptions.FromPreset(deployment);

        Assert.Equal(["UEFI x64", "UEFI ARM64", "iPXE", "HTTP x64"], options.Clients.Select(c => c.Name));
        Assert.Equal("fog.local", options.ExpectedServer);
        Assert.Equal("https://fog.local/fog/service/ipxe/boot.php", options.BootScript?.AbsoluteUri);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1468 * 3)]
    [InlineData(100_000)]
    public async Task Tftp_reads_the_whole_file(int length)
    {
        var content = new byte[length];
        new Random(5).NextBytes(content);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var serving = ServeTftpAsync(server, content, stop.Token);

        var network = new PxeProbeNetwork { TftpPort = ((IPEndPoint)server.Client.LocalEndPoint!).Port };
        var result = await network.ReadTftpAsync("127.0.0.1", "a/b.efi", TimeSpan.FromSeconds(20), stop.Token);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(length, result.Size);
        Assert.Equal(1468, result.BlockSize);
        Assert.Equal(content.Take(65536), result.Head);
        await stop.CancelAsync();
        await serving;
    }

    [Fact]
    public async Task Tftp_error_is_reported()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var serving = ServeTftpAsync(server, null, stop.Token);

        var network = new PxeProbeNetwork { TftpPort = ((IPEndPoint)server.Client.LocalEndPoint!).Port };
        var result = await network.ReadTftpAsync("127.0.0.1", "absent.efi", TimeSpan.FromSeconds(20), stop.Token);

        Assert.Equal("erreur 1 File not found", result.Error);
        await stop.CancelAsync();
        await serving;
    }

    /// <summary>FOG ne présente que son certificat : la racine épinglée est lue dans <c>management/other/ca.cert.der</c>.</summary>
    [Fact]
    public async Task Fog_page_is_read_when_the_server_does_not_present_its_root()
    {
        var now = DateTimeOffset.UtcNow;
        using var rootKey = RSA.Create(2048);
        var rootRequest = new CertificateRequest("CN=FOG Server CA", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var root = rootRequest.CreateSelfSigned(now.AddDays(-2), now.AddYears(2));
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var signed = request.Create(root, now.AddDays(-1), now.AddYears(1), [1, 2, 3]);
        using var withKey = signed.CopyWithPrivateKey(key);
        using var certificate = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null);

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var serving = ServeHttpsAsync(listener, certificate, new() { ["/fog/management/other/ca.cert.der"] = root.RawData, ["/fog/service/ipxe/boot.php"] = "#!ipxe"u8.ToArray() }, stop.Token);
        var page = new Uri($"https://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/fog/service/ipxe/boot.php");

        var pinned = await new PxeProbeNetwork().ReadHttpAsync(page, FogCertificatePinning.ComputeFingerprint(root), TimeSpan.FromSeconds(20), stop.Token);
        var other = await new PxeProbeNetwork().ReadHttpAsync(page, FogCertificatePinning.ComputeFingerprint(certificate), TimeSpan.FromSeconds(20), stop.Token);

        Assert.True(pinned.Succeeded, pinned.Error);
        Assert.True(pinned.PrivateCertificate);
        Assert.Equal("#!ipxe"u8.ToArray(), pinned.Head);
        Assert.Equal("certificat d'une autorité inconnue de ce poste.", other.Error);
        await stop.CancelAsync();
        await serving;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Missing_interface_information_is_reported_without_losing_received_offers(bool duringProxy)
    {
        var offer = PxeTests.Offer(PxeProbeClient.UefiX64, "10.0.0.7", null, address: "0.0.0.0", vendorClass: "PXEClient");
        var network = new FakeNetwork
        {
            Offers = [offer],
            Failure = duringProxy ? null : new NetworkInformationException(),
            ProxyFailure = duringProxy ? new NetworkInformationException() : null,
        };

        var report = await new PxeProbe(new PxeProbeOptions { Clients = [PxeProbeClient.UefiX64] }, network).RunAsync();

        var error = Assert.Single(report.Checks);
        Assert.Equal(PxeCheckStatus.Error, error.Status);
        Assert.Equal("Carte réseau", error.Subject);
        Assert.Contains("interfaces", error.Message);
        Assert.Equal(duringProxy ? 1 : 0, report.Offers.Count);
    }

    [Fact]
    public async Task A_proxy_socket_failure_is_distinct_from_a_busy_dhcp_port()
    {
        var offer = PxeTests.Offer(PxeProbeClient.UefiX64, "10.0.0.7", null, address: "0.0.0.0", vendorClass: "PXEClient");
        var network = new FakeNetwork { Offers = [offer], ProxyFailure = new SocketException((int)SocketError.AccessDenied) };

        var report = await new PxeProbe(new PxeProbeOptions { Clients = [PxeProbeClient.UefiX64] }, network).RunAsync();

        Assert.Equal(offer, Assert.Single(report.Offers));
        var error = Assert.Single(report.Checks, c => c is { Subject: "proxyDHCP", Status: PxeCheckStatus.Error });
        Assert.Contains("10.0.0.7", error.Message);
        Assert.DoesNotContain(report.Checks, c => c.Message.Contains("UDP 68", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_unreachable_proxy_does_not_hide_the_other_answers()
    {
        PxeOffer Silent(PxeProbeClient client, string server) => PxeTests.Offer(client, server, null, address: "0.0.0.0", vendorClass: "PXEClient");
        var network = new FakeNetwork
        {
            Offers =
            [
                Bios(), X64(), Ipxe(),
                Silent(PxeProbeClient.Bios, "10.9.0.7"), Silent(PxeProbeClient.UefiX64, "10.9.0.7"), Silent(PxeProbeClient.UefiX64, "10.9.0.8"),
            ],
            ProxyFailure = new SocketException((int)SocketError.NetworkUnreachable),
            Files =
            {
                ["undionly.kkpxe"] = [1, 2, 3],
                ["secureboot/snponly-shimx64.efi"] = PxeTests.Executable(0x8664),
                ["default.ipxe"] = "#!ipxe\nchain http://10.0.0.5/fog/service/ipxe/boot.php\n"u8.ToArray(),
            },
            Pages = { ["http://10.0.0.5/fog/service/ipxe/boot.php"] = "#!ipxe\n"u8.ToArray() },
        };
        var said = new List<PxeCheck>();

        var report = await new PxeProbe(new PxeProbeOptions(), network).RunAsync(new Relay(said.Add));

        Assert.False(report.Succeeded);
        Assert.Equal(said, report.Checks);
        Assert.Equal(6, report.Offers.Count);
        var errors = report.Checks.Where(c => c.Status == PxeCheckStatus.Error).ToList();
        Assert.All(errors, e => Assert.Equal("proxyDHCP", e.Subject));
        Assert.Equal(2, errors.Count);
        Assert.Contains("10.9.0.7", errors[0].Message);
        Assert.Contains("10.9.0.8", errors[1].Message);
        Assert.Equal(
            ["DHCP", "BIOS", "UEFI x64", "iPXE", "TFTP", "TFTP", "TFTP", "FOG"],
            report.Checks.Where(c => c.Status == PxeCheckStatus.Ok).Select(c => c.Subject));
    }

    [Fact]
    public async Task An_unsent_tftp_request_is_a_result()
    {
        // Une demande plus longue qu'un datagramme est refusée à l'envoi, sur tout système, comme une adresse sans route.
        var result = await new PxeProbeNetwork().ReadTftpAsync("127.0.0.1", new string('a', 70_000), TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task Cancelling_network_discovery_still_interrupts_the_probe()
    {
        var network = new FakeNetwork { Failure = new OperationCanceledException() };
        await Assert.ThrowsAsync<OperationCanceledException>(() => new PxeProbe(new PxeProbeOptions(), network).RunAsync());
    }

    [Theory]
    [InlineData(SocketError.AccessDenied, "Port UDP 68")]
    [InlineData(SocketError.NetworkUnreachable, "Demande non envoyée")]
    public async Task Unsent_request_is_not_reported_as_silence(SocketError error, string expected)
    {
        var report = await new PxeProbe(new PxeProbeOptions(), new FakeNetwork { Failure = new SocketException((int)error) }).RunAsync();

        Assert.StartsWith(expected, Assert.Single(report.Checks).Message, StringComparison.Ordinal);
    }

    private static PxeOffer Bios() => PxeTests.Offer(PxeProbeClient.Bios, "10.0.0.1", "undionly.kkpxe", next: "10.0.0.5");

    private static PxeOffer X64() => PxeTests.Offer(PxeProbeClient.UefiX64, "10.0.0.1", "secureboot/snponly-shimx64.efi", next: "10.0.0.5");

    private static PxeOffer Ipxe() => PxeTests.Offer(PxeProbeClient.Ipxe, "10.0.0.1", "default.ipxe", next: "10.0.0.5");

    /// <summary>Serveur TFTP minimal : options acceptées, transfert depuis un port neuf, et premier bloc envoyé deux fois.</summary>
    private static async Task ServeTftpAsync(UdpClient server, byte[]? content, CancellationToken cancellationToken)
    {
        try
        {
            var request = await server.ReceiveAsync(cancellationToken);
            using var transfer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            if (content is null)
            {
                await transfer.SendAsync((byte[])[0, 5, 0, 1, .. "File not found\0"u8], request.RemoteEndPoint, cancellationToken);
                return;
            }

            var blockSize = int.Parse(Encoding.ASCII.GetString(request.Buffer).Split('\0')[^2], System.Globalization.CultureInfo.InvariantCulture);
            await transfer.SendAsync((byte[])[0, 6, .. Encoding.ASCII.GetBytes($"blksize\0{blockSize}\0")], request.RemoteEndPoint, cancellationToken);
            await transfer.ReceiveAsync(cancellationToken);
            for (var block = 1; ; block++)
            {
                var part = content.Skip((block - 1) * blockSize).Take(blockSize).ToArray();
                byte[] data = [0, 3, (byte)(block >> 8), (byte)block, .. part];
                for (var copy = block == 1 ? 0 : 1; copy < 2; copy++)
                {
                    await transfer.SendAsync(data, request.RemoteEndPoint, cancellationToken);
                }

                while (TftpPacket.Block((await transfer.ReceiveAsync(cancellationToken)).Buffer) != block)
                {
                }

                if (part.Length < blockSize)
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Serveur HTTPS minimal, une connexion à la fois, qui ne présente que son propre certificat.</summary>
    private static async Task ServeHttpsAsync(TcpListener listener, X509Certificate2 certificate, Dictionary<string, byte[]> pages, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync(cancellationToken);
                await using var stream = new SslStream(client.GetStream());
                await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, cancellationToken);
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var path = (await reader.ReadLineAsync(cancellationToken))?.Split(' ')[1] ?? string.Empty;
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(cancellationToken)))
                {
                }

                var content = pages.GetValueOrDefault(path);
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {(content is null ? "404 Not Found" : "200 OK")}\r\nContent-Length: {content?.Length ?? 0}\r\nConnection: close\r\n\r\n"), cancellationToken);
                await stream.WriteAsync(content ?? [], cancellationToken);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or System.Security.Authentication.AuthenticationException)
            {
                // Arrêt demandé, ou certificat refusé par le diagnostic.
            }
        }
    }

    private sealed class Relay(Action<PxeCheck> report) : IProgress<PxeCheck>
    {
        public void Report(PxeCheck value) => report(value);
    }

    private sealed class FakeNetwork : IPxeProbeNetwork
    {
        public IReadOnlyList<PxeOffer> Offers { get; init; } = [];

        public PxeOffer? BootServer { get; init; }

        public Exception? Failure { get; init; }

        public Exception? ProxyFailure { get; init; }

        public Dictionary<string, byte[]> Files { get; } = [];

        public Dictionary<string, byte[]> Pages { get; } = [];

        public Task<IReadOnlyList<PxeOffer>> DiscoverAsync(IReadOnlyList<PxeProbeClient> clients, TimeSpan timeout, CancellationToken cancellationToken) => Failure is null ? Task.FromResult(Offers) : Task.FromException<IReadOnlyList<PxeOffer>>(Failure);

        public Task<PxeOffer?> RequestBootServerAsync(PxeOffer offer, TimeSpan timeout, CancellationToken cancellationToken) =>
            ProxyFailure is null ? Task.FromResult(BootServer) : Task.FromException<PxeOffer?>(ProxyFailure);

        public Task<PxeFileResult> ReadTftpAsync(string server, string file, TimeSpan timeout, CancellationToken cancellationToken) => Task.FromResult(Read($"tftp://{server}/{file}", Files.GetValueOrDefault(file)));

        public Task<PxeFileResult> ReadHttpAsync(Uri address, string? pinnedCaFingerprint, TimeSpan timeout, CancellationToken cancellationToken) => Task.FromResult(Read(address.AbsoluteUri, Pages.GetValueOrDefault(address.AbsoluteUri)));

        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string server, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IPAddress>>(IPAddress.TryParse(server, out var address) ? [address] : []);

        private static PxeFileResult Read(string source, byte[]? content) =>
            new(source) { Head = content ?? [], Size = content?.Length ?? 0, Error = content is null ? "erreur 1" : null, Duration = TimeSpan.FromMilliseconds(5) };
    }
}
