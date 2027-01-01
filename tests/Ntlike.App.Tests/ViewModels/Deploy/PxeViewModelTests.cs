using System.Net;
using System.Net.Sockets;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Presets;
using Ntlike.Tests.Shared;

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
        ["Linux.Enabled"] = p => p.Linux.Enabled = true,
        ["Linux.Source"] = p => p.Linux.Source = LinuxNetworkSource.Nfs,
        ["Linux.Url"] = p => p.Linux.Url = "http://192.168.1.20/ubuntu",
        ["Linux.NfsPath"] = p => p.Linux.NfsPath = "192.168.1.20:/srv/ubuntu",
        ["Linux.Publish"] = p => p.Linux.Publish = false,
        ["Linux.ServerFolder"] = p => p.Linux.ServerFolder = "/var/www/html/ubuntu",
        ["Linux.Folder"] = p => p.Linux.Folder = @"\\serveur\web",
        ["Linux.Entry"] = p => p.Linux.Entry.Text = "Try or Install Ubuntu Server",
        ["Linux.MenuSeconds"] = p => p.Linux.HasMenu = true,
        ["Linux.KernelParameters"] = p => p.Linux.KernelParameters = "console=ttyS0  debug",
        ["Linux.RemoveKernelParameters"] = p => p.Linux.RemoveKernelParameters = "quiet",
        ["Linux.BootFiles"] = p => p.Linux.BootFiles = "http://192.168.1.20/netboot",
        ["Linux.FogHostName"] = p => p.Linux.FogHostName = false,
        ["Linux.Machines"] = p =>
        {
            p.Linux.AddMachineCommand.Execute(null);
            var row = p.Linux.Machines[0];
            (row.Mac, row.Name, row.Entry, row.KernelParameters) = ("52:54:00:00:00:01", "srv-01", "Réinstaller", "nomodeset");
        },
        ["Wds.BootFiles"] = p => p.Wds.BootFiles = @"\\serveur\ipxe",
        ["Wds.MenuSeconds"] = p => p.Wds.HasMenu = false,
        ["Wds.DefaultEntry"] = p => p.Wds.DefaultEntry = PxeWdsEntry.Windows,
        ["Wds.WindowsEntry"] = p => p.Wds.WindowsEntry = false,
        ["Wds.DiskEntry"] = p => p.Wds.DiskEntry = false,
        ["Wds.Iis"] = p => p.Wds.Iis = true,
        ["Wds.WebFolder"] = p => p.Wds.WebFolder = @"D:\Web",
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

    /// <summary>Installation d'une image Linux : les fichiers viennent de l'ISO choisie quand rien n'est encore construit.</summary>
    [Fact]
    public void ALinuxImage_IsServedFromTheChosenIso() => UiThread.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-pxe-").FullName;
        try
        {
            using var host = new FogHost();
            var page = host.Pxe;
            Assert.False(page.IsLinux);
            page.SelectedTab = 1;
            host.Host.Session.LoadPreset(new Preset(), null);
            Assert.Equal(0, page.SelectedTab);

            host.Host.Session.LoadPreset(new Preset { Name = "Serveurs", System = PresetSystem.Linux }, null);
            host.Host.Session.LinuxImage = LinuxSamples.UbuntuServer();
            Assert.True(page.IsLinux);
            await page.Linux.SendCommand.ExecuteAsync(null);
            Assert.Equal("Indiquez le serveur, ou l'adresse web.", page.Linux.Operation.Error);

            page.ServerAddress = "192.168.1.20";
            await page.OnActivatedAsync();
            Assert.Equal(("http://192.168.1.20/ntlike/Serveurs", "192.168.1.20:/images/ntlike/Serveurs"), (page.Linux.UrlPlaceholder, page.Linux.NfsPlaceholder));
            page.Linux.Folder = Path.Combine(folder, "web");
            page.Linux.Enabled = true;
            page.Linux.AddMachineCommand.Execute(null);
            page.Linux.Machines[0].Mac = "non";
            Assert.Contains(page.Linux.MachineIssues, i => i.Code == "NTL-PXE-124");
            Assert.DoesNotContain(page.Issues, i => i.Code == "NTL-PXE-124");
            page.Linux.RemoveMachineCommand.Execute(page.Linux.Machines[0]);
            Assert.Empty(host.Host.Session.Preset.Deployment.Pxe.Linux.Machines);

            await page.Linux.SendCommand.ExecuteAsync(null);
            Assert.False(Directory.Exists(page.Linux.Folder));
            host.Dialogs.FilesToOpen.Enqueue(new TestIso("Ubuntu-Server 26.04")
                .File(".disk/info", "Ubuntu-Server 26.04.1 LTS \"Resolute Raccoon\" - Release amd64 (20260826)")
                .File("casper/vmlinuz", "noyau").File("casper/initrd", "initrd")
                .File("casper/filesystem.squashfs", TestSquashFs.Write(new FakeLinuxRoot().File("/etc/os-release", "ID=ubuntu\nVERSION_ID=\"26.04\"\n")))
                .File("boot/grub/grub.cfg", "menuentry 'Installer' {\n linux /casper/vmlinuz ---\n initrd /casper/initrd\n}\n")
                .Save(Path.Combine(folder, "a.iso")));
            await page.Linux.SendCommand.ExecuteAsync(null);
            Assert.Null(page.Linux.Operation.Error);
            Assert.Contains("set ntl-url http://192.168.1.20/ntlike/Serveurs\n", File.ReadAllText(Path.Combine(page.Linux.Folder, "boot.ipxe")), StringComparison.Ordinal);
        }
        finally
        {
            TestFolder.Delete(folder);
        }
    });

    /// <summary>Un fichier qui n'est pas une ISO de Linux : la page le dit, rien ne remonte au programme.</summary>
    [Fact]
    public void AFileThatIsNotALinuxIso_IsNamedByThePage() => UiThread.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-pxe-").FullName;
        try
        {
            using var host = new FogHost();
            host.Host.Session.LoadPreset(new Preset { Name = "Serveurs", System = PresetSystem.Linux }, null);
            var page = host.Pxe;
            page.ServerAddress = "192.168.1.20";
            page.Linux.Folder = Path.Combine(folder, "web");
            page.Linux.Enabled = true;
            var file = Path.Combine(folder, "windows.iso");
            File.WriteAllText(file, string.Empty);
            host.Dialogs.FilesToOpen.Enqueue(file);

            await page.Linux.SendCommand.ExecuteAsync(null);

            Assert.Equal("Ce fichier n'est pas l'ISO d'un système Linux.", page.Linux.Operation.Error);
            Assert.True(page.Linux.SendCommand.CanExecute(null));
        }
        finally
        {
            TestFolder.Delete(folder);
        }
    });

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

    /// <summary>iPXE veut une adresse, et le script de WDS n'en porte aucune.</summary>
    [Fact]
    public async Task WdsMenu_IsWritten_WithTheServerNameResolved()
    {
        using var host = new FogHost();
        host.Network.Names["fog.exemple.fr"] = "192.168.1.20";
        var page = host.Pxe;
        (page.WindowsDhcp, page.DnsmasqProxy, page.WdsServer, page.ServerAddress) = (false, false, true, "fog.exemple.fr");
        foreach (var file in page.BootFiles.Take(4))
        {
            file.IsOffered = false;
        }

        host.Dialogs.FoldersToOpen.Enqueue(@"D:\PXE");
        await page.GenerateCommand.ExecuteAsync(null);

        Assert.Null(page.Generate.Error);
        Assert.Contains("set next-server 192.168.1.20\n", host.Files.Files[@"D:\PXE\autoexec.ipxe"], StringComparison.Ordinal);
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

    /// <summary>
    /// « Générer… » réunit aussi les programmes que le script de WDS copie, et garde les scripts s'il en manque. wimboot, absent du dossier et chez son
    /// éditeur, est seulement signalé.
    /// </summary>
    [Fact]
    public async Task WdsScript_ComesWithTheIpxePrograms()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-pxe-wds-").FullName;
        try
        {
            using var host = new FogHost();
            var page = host.Pxe;
            (page.WindowsDhcp, page.DnsmasqProxy, page.ServerAddress) = (false, false, "192.168.1.10");
            Assert.False(page.HasFiles);
            page.WdsServer = true;
            Assert.True(page.Wds.IsChosen);
            Assert.Equal(["Set-NtlikeWdsBoot.ps1", "autoexec.ipxe"], page.GeneratedFiles.Select(f => f.Name));

            foreach (var file in page.BootFiles.Skip(1))
            {
                file.IsOffered = false;
            }

            page.BootFiles[4].IsOffered = true;
            var programs = Directory.CreateDirectory(Path.Combine(folder, "programmes")).FullName;
            page.Wds.BootFiles = programs;
            var target = Path.Combine(folder, "PXE");
            host.Dialogs.FoldersToOpen.Enqueue(target);
            await page.GenerateCommand.ExecuteAsync(null);
            Assert.Contains("undionly.kkpxe", page.Generate.Error, StringComparison.Ordinal);
            Assert.Equal(target, page.GeneratedFolder);
            Assert.Equal(2, host.Files.Files.Count);

            await File.WriteAllTextAsync(Path.Combine(programs, "undionly.kkpxe"), "ipxe");
            host.Dialogs.FoldersToOpen.Enqueue(target);
            await page.GenerateCommand.ExecuteAsync(null);
            Assert.Null(page.Generate.Error);
            Assert.Equal("ipxe", await File.ReadAllTextAsync(Path.Combine(target, "ipxe", "undionly.kkpxe")));

            (page.BootFiles[1].IsOffered, page.BootFiles[1].File) = (true, "snponly.efi");
            await File.WriteAllTextAsync(Path.Combine(programs, "snponly.efi"), "ipxe");
            host.Dialogs.FoldersToOpen.Enqueue(target);
            await page.GenerateCommand.ExecuteAsync(null);
            Assert.StartsWith("wimboot non téléchargé : ", page.Generate.Error, StringComparison.Ordinal);
            Assert.NotNull(page.Generate.Result);
            Assert.True(File.Exists(Path.Combine(target, "ipxe", "snponly.efi")));
        }
        finally
        {
            TestFolder.Delete(folder);
        }
    }

    [Fact]
    public void WdsProblems_AreShownOnItsCard()
    {
        using var host = new FogHost();
        var page = host.Pxe;
        (page.Enabled, page.WdsServer, page.ServerAddress) = (true, true, "192.168.1.10");
        page.Wds.Iis = true;
        Assert.Empty(page.Wds.Issues);

        page.Wds.WindowsEntry = false;
        Assert.Equal(["NTL-PXE-135"], page.Wds.Issues.Select(i => i.Code));
        Assert.DoesNotContain(page.Issues, i => i.Code == "NTL-PXE-135");
        Assert.Equal("Ceux que FOG publie sur GitHub", page.Wds.BootFilesPlaceholder);
        host.Dialogs.FilesToOpen.Enqueue(@"D:\ipxe.zip");
        page.Wds.BrowseArchiveCommand.Execute(null);
        Assert.Equal(@"D:\ipxe.zip", page.Wds.BootFiles);
        host.Dialogs.FoldersToOpen.Enqueue(@"D:\ipxe");
        page.Wds.BrowseBootFilesCommand.Execute(null);
        Assert.Equal(@"D:\ipxe", page.Wds.BootFiles);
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
