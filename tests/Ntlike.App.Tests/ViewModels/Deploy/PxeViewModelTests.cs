using System.Net;
using System.Net.Sockets;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.ViewModels.Deploy;

/// <summary>Page « PXE » : preset, configurations écrites, diagnostic et fichiers du serveur FOG.</summary>
public class PxeViewModelTests
{
    private static readonly Dictionary<string, Action<PxeViewModel>> Edits = new(StringComparer.Ordinal)
    {
        ["Enabled"] = p => p.Enabled = true,
        ["DhcpServers"] = p => p.IscDhcp = !p.IscDhcp,
        ["ServerAddress"] = p => p.ServerAddress = "192.168.1.20",
        ["Subnet"] = p => p.Subnet = "192.168.1.0",
        ["SubnetMask"] = p => p.SubnetMask = "255.255.254.0",
        ["RangeStart"] = p => p.RangeStart = "192.168.1.100",
        ["RangeEnd"] = p => p.RangeEnd = "192.168.1.200",
        ["Gateway"] = p => p.Gateway = "192.168.1.1",
        ["DnsServers"] = p => p.DnsServers = "192.168.1.10, 192.168.1.11",
        ["BiosBootFile"] = p => p.BootFiles[0].File = "ipxe.pxe",
        ["UefiX64BootFile"] = p => p.BootFiles[1].File = "maison/x64.efi",
        ["UefiX86BootFile"] = p => p.BootFiles[2].IsOffered = true,
        ["UefiArm64BootFile"] = p => p.BootFiles[3].IsOffered = false,
        ["IpxeBootFile"] = p => p.BootFiles[4].File = "http://192.168.1.20/fog/service/ipxe/boot.php",
        ["HttpBootUrl"] = p => p.HttpBootUrl = "http://192.168.1.20/fog/",
    };

    public static TheoryData<string> Paths => [.. PresetPaths.Of(typeof(PxeOptions))];

    [Theory]
    [MemberData(nameof(Paths))]
    public void EveryPxeProperty_IsWrittenAtOnce_AndAlone(string path)
    {
        Assert.True(Edits.ContainsKey(path), $"deployment.pxe.{path} ne se modifie nulle part.");
        using var host = new FogHost();
        var page = host.Pxe;
        var options = host.Host.Session.Preset.Deployment.Pxe;
        var before = PresetPaths.Read(options);

        Edits[path](page);

        Assert.Equal([path], PresetPaths.Read(options).Where(p => before[p.Key] != p.Value).Select(p => p.Key));
        Assert.True(host.Host.Session.IsDirty);
    }

    [Fact]
    public void ReplacedPreset_IsShown_AndStaysUntouched()
    {
        using var host = new FogHost();
        var page = host.Pxe;
        var preset = new Preset();
        preset.Deployment.Pxe.ServerAddress = "10.0.0.5";
        preset.Deployment.Pxe.DhcpServers = DhcpServerKinds.Kea;
        preset.Deployment.Pxe.UefiX64BootFile = string.Empty;
        host.Host.Session.LoadPreset(preset, null);

        Assert.Equal(("PXE", NavGroup.Deploy, 20), (page.Title, page.Group, page.Order));
        Assert.Equal(("10.0.0.5", true, false, false), (page.ServerAddress, page.KeaDhcp, page.WindowsDhcp, page.BootFiles[1].IsOffered));
        Assert.False(page.Clients.Single(c => c.Client == PxeProbeClient.UefiX64).IsSelected);
        Assert.Single(page.GeneratedFiles);
        Assert.False(host.Host.Session.IsDirty);
    }

    // ----- Configurations -----

    [Fact]
    public async Task Configurations_AreWrittenInAFolder_WithTheServerNameResolved()
    {
        using var host = new FogHost();
        host.Network.Names["fog.exemple.fr"] = "192.168.1.20";
        var page = host.Pxe;
        Assert.False(page.GenerateCommand.CanExecute(null));
        page.ServerAddress = "fog.exemple.fr";
        page.Subnet = "192.168.1.0";
        (page.WindowsDhcp, page.DnsmasqProxy, page.IscDhcp, page.KeaDhcp) = (true, true, true, true);
        Assert.True(page.HasFiles);

        await page.GenerateCommand.ExecuteAsync(null);
        Assert.Empty(host.Files.Files);

        host.Dialogs.FoldersToOpen.Enqueue(@"D:\PXE");
        await page.GenerateCommand.ExecuteAsync(null);

        Assert.Null(page.Generate.Error);
        Assert.Equal(page.GeneratedFiles.Select(f => @"D:\PXE\" + f.Name).Order(), host.Files.Files.Keys.Order());
        Assert.True(host.Files.Files.Count >= 4);
        Assert.All(host.Files.Files.Values, c => Assert.Contains("192.168.1.20", c, StringComparison.Ordinal));
        page.OpenGeneratedFolderCommand.Execute(null);
        Assert.Equal([@"dossier D:\PXE"], host.Shell.Opened);

        page.SelectedFile = page.GeneratedFiles[1];
        page.CopyFileCommand.Execute(null);
        Assert.Equal(page.GeneratedFiles[1].Content, host.Host.Clipboard.Text);
    }

    [Fact]
    public async Task UnknownServerName_StillWritesTheFiles_AndSaysWhatToReplace()
    {
        using var host = new FogHost();
        var page = host.Pxe;
        page.ServerAddress = "inconnu.exemple.fr";
        host.Dialogs.FoldersToOpen.Enqueue(@"D:\PXE");
        await page.GenerateCommand.ExecuteAsync(null);

        Assert.NotEmpty(host.Files.Files);
        Assert.Equal("Nom introuvable : inconnu.exemple.fr.", page.Generate.Error);
    }

    // ----- Diagnostic -----

    [Fact]
    public async Task Probe_ShowsEachCheck_AndTheRemedyOfAProblem()
    {
        using var host = new FogHost();
        var page = host.Pxe;
        page.ServerAddress = "192.168.1.20";
        host.Network.Offer = static c => c.Http || c.IsIpxe ? null : FakePxeNetwork.Answer(c, "192.168.1.2", PxeBootFiles.FogUefiX64, "192.168.1.20");
        foreach (var client in page.Clients)
        {
            client.IsSelected = client.Client == PxeProbeClient.UefiX64;
        }

        await page.ProbeCommand.ExecuteAsync(null);

        Assert.StartsWith("dhcp ", host.Network.Requests[0], StringComparison.Ordinal);
        Assert.DoesNotContain(',', host.Network.Requests[0]);
        Assert.Contains(page.Checks, c => c is { Status: PxeCheckStatus.Error, Remedy: not null });
        page.CopyChecksCommand.Execute(null);
        Assert.Equal(page.Checks.Count, host.Host.Clipboard.Text!.Split(Environment.NewLine).Length);
        Assert.False(host.Fog.Enabled);
    }

    [Fact]
    public async Task Probe_CanBeCancelled_AndNeedsAClient()
    {
        using var host = new FogHost();
        var page = host.Pxe;
        host.Network.Delay = static token => Task.Delay(Timeout.Infinite, token);
        var running = page.ProbeCommand.ExecuteAsync(null);
        Assert.False(page.ProbeCommand.CanExecute(null));
        page.Probe.CancelCommand.Execute(null);
        await running;
        Assert.Null(page.Probe.Error);
        Assert.True(page.ProbeCommand.CanExecute(null));

        foreach (var client in page.Clients)
        {
            client.IsSelected = false;
        }

        Assert.False(page.ProbeCommand.CanExecute(null));
        Assert.False(page.CopyChecksCommand.CanExecute(null));
    }

    /// <summary>Par une carte choisie, la demande part de son adresse et la réponse est attribuée au bon type de poste.</summary>
    [Fact]
    public async Task ChosenCard_SendsFromItsAddress()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var network = new PxeCardNetwork(new FakePxeNetwork(), IPAddress.Loopback) { ClientPort = 0, Servers = (IPEndPoint)server.Client.LocalEndPoint! };
        using var stop = new CancellationTokenSource();
        var answering = Task.Run(async () =>
        {
            var senders = new List<IPAddress>();
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    var received = await server.ReceiveAsync(stop.Token);
                    Assert.True(DhcpPacket.TryParse(received.Buffer, out var request));
                    Assert.False(request.IsReply);
                    senders.Add(received.RemoteEndPoint.Address);

                    // Même demande, renvoyée en réponse avec un fichier de démarrage.
                    var reply = received.Buffer.ToArray();
                    reply[0] = 2;
                    "snponly.efi"u8.CopyTo(reply.AsSpan(108));
                    await server.SendAsync(new byte[] { 1, 2, 3 }, received.RemoteEndPoint, stop.Token);
                    await server.SendAsync(reply, received.RemoteEndPoint, stop.Token);
                }
                catch (Exception ex) when (ex is OperationCanceledException or SocketException)
                {
                    // Fin du test, ou poste qui n'écoute plus.
                }
            }

            return senders;
        });

        // Écoute de plus en plus longue : une machine chargée répond en retard.
        IReadOnlyList<PxeOffer> offers = [];
        for (var wait = TimeSpan.FromMilliseconds(600); offers.Count == 0 && wait < TimeSpan.FromSeconds(20); wait *= 3)
        {
            offers = await network.DiscoverAsync([PxeProbeClient.UefiX64], wait, CancellationToken.None);
        }

        await stop.CancelAsync();
        Assert.All(await answering, a => Assert.Equal(IPAddress.Loopback, a));
        var offer = Assert.Single(offers);
        Assert.Equal((PxeProbeClient.UefiX64, "snponly.efi"), (offer.Client, offer.Packet.BootFile));
    }

    // ----- Fichiers du serveur FOG -----

    [Fact]
    public async Task ServerFiles_AreReadOnceConnected()
    {
        using var host = new FogHost();
        var page = host.Pxe;
        Assert.False(page.ReadServerFilesCommand.CanExecute(null));
        await host.ConnectAsync();
        host.Network.Files[PxeBootFiles.FogUefiX64] = new byte[2048];

        await page.ReadServerFilesCommand.ExecuteAsync(null);

        Assert.Equal(("Présent", "2 Ko"), (page.ServerBootFiles[0].State, page.ServerBootFiles[0].Detail));
        Assert.All(page.ServerBootFiles.Skip(1), f => Assert.Equal("Absent", f.State));

        host.Network.Silent = true;
        await page.ReadServerFilesCommand.ExecuteAsync(null);
        Assert.Single(page.ServerBootFiles);
        Assert.Equal("Le serveur TFTP de fog.exemple.fr ne répond pas.", page.ServerFiles.Error);

        host.Connection.Disconnect();
        Assert.Empty(page.ServerBootFiles);
        Assert.False(page.ReadServerFilesCommand.CanExecute(null));
    }
}
