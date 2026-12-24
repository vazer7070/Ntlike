using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Deployment.Network;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Deployment.Fog;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Deployment;

/// <summary>Installation d'une image Linux par le réseau.</summary>
public sealed class LinuxNetworkBootTests(Xunit.Abstractions.ITestOutputHelper output) : IDisposable
{
    private const string Nfs = "10.0.0.1:/images/ntlike/x";
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData(LinuxImageKind.Casper, LinuxInstaller.Subiquity, "autoinstall ds=nocloud\\;s=/cdrom/ntlike/auto/", LinuxNetworkSource.Http, "autoinstall ds=nocloud;s=/cdrom/ntlike/auto/ ip=dhcp url=${ntl-url}/image.iso cloud-config-url=/dev/null")]
    [InlineData(LinuxImageKind.Casper, LinuxInstaller.Subiquity, "autoinstall ip=eth0:dhcp", LinuxNetworkSource.Nfs, "autoinstall ip=dhcp netboot=nfs nfsroot=" + Nfs)]
    [InlineData(LinuxImageKind.DebianLive, LinuxInstaller.Calamares, "boot=live components", LinuxNetworkSource.Http, "boot=live components ip=dhcp fetch=${ntl-url}/live/a.squashfs")]
    [InlineData(LinuxImageKind.DebianLive, LinuxInstaller.Calamares, "boot=live hooks=medium", LinuxNetworkSource.Http, "boot=live hooks=${ntl-url}/live/config-hooks/0900-ntlike ip=dhcp fetch=${ntl-url}/live/a.squashfs")]
    [InlineData(LinuxImageKind.DebianLive, LinuxInstaller.Calamares, "boot=live hooks=medium", LinuxNetworkSource.Nfs, "boot=live hooks=medium ip=dhcp netboot=nfs nfsroot=" + Nfs)]
    [InlineData(LinuxImageKind.Anaconda, LinuxInstaller.Anaconda, "inst.stage2=hd:LABEL=ALMA inst.ks=hd:LABEL=ALMA:/ntlike/auto.ks quiet", LinuxNetworkSource.Http, "inst.ks=${ntl-url}/ntlike/auto.ks quiet ip=dhcp inst.stage2=${ntl-url}")]
    [InlineData(LinuxImageKind.Anaconda, LinuxInstaller.Anaconda, "inst.stage2=hd:LABEL=ALMA", LinuxNetworkSource.Nfs, "ip=dhcp inst.stage2=${ntl-url}")]
    [InlineData(LinuxImageKind.LiveOs, LinuxInstaller.Anaconda, "root=live:CDLABEL=F rd.live.image", LinuxNetworkSource.Http, "root=live:${ntl-url}/live/a.squashfs rd.live.image ip=dhcp")]
    [InlineData(LinuxImageKind.SuseInstaller, LinuxInstaller.Yast, "splash=silent autoyast=device://dvd/ntlike/auto.xml", LinuxNetworkSource.Http, "splash=silent autoyast=${ntl-url}/ntlike/auto.xml netsetup=dhcp install=${ntl-url}")]
    [InlineData(LinuxImageKind.SuseInstaller, LinuxInstaller.Agama, "root=live:CDLABEL=Install inst.script=file:///run/initramfs/live/ntlike/auto.sh inst.auto=file:///run/ntlike/profile.json", LinuxNetworkSource.Http, "root=live:${ntl-url}/LiveOS/squashfs.img inst.script=${ntl-url}/ntlike/auto.sh inst.auto=file:///run/ntlike/profile.json ip=dhcp inst.install_url=${ntl-url}/install")]
    [InlineData(LinuxImageKind.SuseInstaller, LinuxInstaller.Yast, "splash=silent autoyast=relurl://ntlike/auto.xml", LinuxNetworkSource.Http, "splash=silent autoyast=relurl://ntlike/auto.xml netsetup=dhcp install=${ntl-url}")]
    [InlineData(LinuxImageKind.Archiso, LinuxInstaller.Archinstall, "archisobasedir=arch archisosearchuuid=2026 script=/run/archiso/bootmnt/ntlike/auto.sh", LinuxNetworkSource.Http, "archisobasedir=arch script=${ntl-url}/ntlike/auto.sh ip=dhcp archiso_http_srv=${ntl-url}/")]
    [InlineData(LinuxImageKind.Archiso, LinuxInstaller.Archinstall, "archisobasedir=arch archisosearchuuid=2026", LinuxNetworkSource.Http, "archisobasedir=arch ip=dhcp archiso_http_srv=${ntl-url}/")]
    [InlineData(LinuxImageKind.Archiso, LinuxInstaller.Archinstall, "archisobasedir=arch archisolabel=ARCH", LinuxNetworkSource.Nfs, "archisobasedir=arch ip=dhcp archiso_nfs_srv=" + Nfs)]
    public void Each_installer_reads_the_network(LinuxImageKind kind, LinuxInstaller installer, string arguments, LinuxNetworkSource source, string expected)
    {
        var image = Image(kind, installer, $"menuentry 'Installer' {{\n linux /boot/vmlinuz {arguments} --- quiet\n initrd /boot/initrd\n}}\n");
        var entry = Assert.Single(LinuxNetworkBoot.Entries(image, new LinuxNetworkOptions { Source = source }, source == LinuxNetworkSource.Nfs ? Nfs : null));
        var words = expected.Split(' ').ToList();
        Assert.Equal(words, entry.Arguments.Where(a => !a.StartsWith("BOOTIF=", StringComparison.Ordinal)));
        Assert.Contains("BOOTIF=01-${netX/mac:hexhyp}", entry.Arguments);
        Assert.Equal(("boot/vmlinuz", "quiet"), (entry.Kernel, Assert.Single(entry.Installed)));
    }

    [Fact]
    public void The_debian_installer_starts_from_its_network_initrd()
    {
        var image = Image(LinuxImageKind.DebianInstaller, LinuxInstaller.DebianInstaller, "menuentry 'Auto' {\n linux /install.amd/vmlinuz vga=788\n initrd /install.amd/initrd.gz /ntlike/auto.gz\n}\n") with { Distribution = "debian", Codename = "trixie", Architecture = "amd64" };
        var entry = Assert.Single(LinuxNetworkBoot.Entries(image, new LinuxNetworkOptions(), null));
        Assert.Equal("netboot/linux", entry.Kernel);
        Assert.Equal(["netboot/initrd.gz", "ntlike/auto.gz", "netboot/ntlike.gz"], entry.Initrds);
        Assert.Contains("mirror/http/hostname=deb.debian.org", entry.Arguments);
        Assert.Equal(
            ("https://deb.debian.org/debian/dists/trixie/main/installer-amd64/current/images/netboot/debian-installer/amd64", "netboot/debian-installer/amd64"),
            (LinuxNetworkBootFiles.Published(image)!.Value.Folder, LinuxNetworkBootFiles.Published(image)!.Value.Prefix));
        Assert.Equal(new string('a', 64), LinuxNetworkBootFiles.ReadSums(new string('a', 64) + "  ./netboot/x/linux\n" + new string('b', 64) + "  ./cdrom/linux\n")["netboot/x/linux"]);
    }

    /// <summary>Les paramètres du noyau l'emportent sur les réponses : ils nomment le même miroir et le même proxy.</summary>
    [Theory]
    [InlineData("ubuntu", "amd64", null, null, "mirror/http/hostname=archive.ubuntu.com mirror/http/directory=/ubuntu mirror/http/proxy=")]
    [InlineData("ubuntu", "arm64", null, null, "mirror/http/hostname=ports.ubuntu.com mirror/http/directory=/ubuntu-ports mirror/http/proxy=")]
    [InlineData("debian", "arm64", null, null, "mirror/http/hostname=deb.debian.org mirror/http/directory=/debian mirror/http/proxy=")]
    [InlineData("ubuntu", "amd64", "http://miroir.exemple.lan/ubuntu", "proxy.exemple.lan:3128", "mirror/protocol=http mirror/http/hostname=miroir.exemple.lan mirror/http/directory=/ubuntu mirror/http/proxy=http://proxy.exemple.lan:3128")]
    [InlineData("debian", "amd64", "https://miroir.exemple.lan:8443/d", null, "mirror/protocol=https mirror/https/hostname=miroir.exemple.lan:8443 mirror/https/directory=/d mirror/https/proxy=")]
    [InlineData("debian", "amd64", null, "http://poste:p%40ss@proxy:3128", "mirror/http/hostname=deb.debian.org mirror/http/directory=/debian")]
    public void The_debian_installer_keeps_the_mirror_of_the_preset(string distribution, string architecture, string? mirror, string? proxy, string expected)
    {
        var image = (distribution == "ubuntu" ? LinuxSamples.UbuntuLegacy() : LinuxSamples.DebianInstaller()) with { Architecture = architecture, Edition = "netinst" };
        var preset = Preset(p => p.Deployment.Pxe.ServerAddress = "10.0.0.1");
        (preset.Linux.Repositories.Mirror, preset.Linux.Network.Proxy.Url) = (mirror, proxy);
        preset.Linux.Install.Enabled = true;
        var settings = LinuxNetworkSettings.FromPreset(preset, "/pxe", p => p)!;
        var entry = LinuxNetworkBoot.Entries(image, settings.Options, null, settings.Mirror)[0];
        var words = entry.Arguments.Where(a => a.StartsWith("mirror/", StringComparison.Ordinal)).ToList();
        Assert.Equal("mirror/country=manual " + expected, string.Join(' ', words));

        // Avec les réponses jointes, chaque question du miroir a la même valeur des deux côtés.
        foreach (var offline in new[] { false, true })
        {
            preset.Linux.Install.Offline = offline;
            var request = new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = image };
            var context = new LinuxPlanContext(new PlanContext(preset, request, new WorkspaceLayout("/travail"), new SecretResolver(), DefaultToolLocator.Instance, new NoPlanInputs()), image);
            var answers = new PreseedWriter().Write(LinuxAnswers.All(context, new LinuxMediaContent())[0]).Split('\n')
                .Select(l => l.Split(' ', 4)).Where(l => l.Length > 2 && l[1].StartsWith("mirror/", StringComparison.Ordinal)).ToDictionary(l => l[1], l => l.ElementAtOrDefault(3) ?? string.Empty, StringComparer.Ordinal);
            Assert.Equal(!offline || proxy is not null, answers.Count > 0);
            Assert.All(answers, a => Assert.Equal(a.Value, words.FirstOrDefault(w => w.StartsWith(a.Key + "=", StringComparison.Ordinal))?[(a.Key.Length + 1)..] ?? (a.Key.EndsWith("proxy", StringComparison.Ordinal) ? proxy : a.Key == "mirror/protocol" ? "http" : null)));
            Assert.True(proxy is null || answers.Values.Any(a => a.EndsWith(proxy, StringComparison.Ordinal)));
        }
    }

    [Fact]
    public void Entries_and_parameters_are_chosen_by_the_preset()
    {
        var image = Image(LinuxImageKind.Casper, LinuxInstaller.Subiquity, "set default=0\nmenuentry 'Essayer' {\n linux /casper/vmlinuz quiet\n initrd /casper/initrd\n}\nmenuentry 'Réinstaller' {\n linux /casper/vmlinuz autoinstall\n initrd /casper/initrd\n}\n");
        var options = new LinuxNetworkOptions { Entry = "Réinst*", MenuSeconds = 5, KernelParameters = ["console=ttyS0 debug", "ip=10.0.0.9"], RemoveKernelParameters = ["quiet", "cloud-config-url=*"], Machines = [new() { Mac = "52-54-00-77-00-AA", Name = "srv-1", Entry = "Essayer", KernelParameters = ["nomodeset"] }, new() { Mac = "?" }] };
        var entries = LinuxNetworkBoot.Entries(image, options, null);
        Assert.Equal([false, true], entries.Select(e => e.IsDefault));
        Assert.All(entries, e => Assert.DoesNotContain(e.Arguments, a => a is "quiet" or "cloud-config-url=/dev/null"));
        Assert.Contains("debug", entries[0].Arguments);

        var script = LinuxNetworkScript.Write("Ubuntu é", "http://10.0.0.1/x", entries, "EFI/boot/bootx64.efi", options);
        Assert.StartsWith("#!ipxe\n# Ubuntu e\nset ntl-url http://10.0.0.1/x\n", script, StringComparison.Ordinal);
        Assert.Contains("iseq ${netX/mac} 52:54:00:77:00:aa && goto m1 ||\n", script, StringComparison.Ordinal);
        Assert.Contains("choose --default e2 --timeout 5000 ntl-entry || exit\n", script, StringComparison.Ordinal);
        Assert.Contains(":m1\nset ntl-name srv-1\nset ntl-args nomodeset\nset ntl-entry e1\ngoto name\n", script, StringComparison.Ordinal);
        Assert.Contains("item e2 Reinstaller\n", script, StringComparison.Ordinal);
        Assert.Contains("shim ${ntl-url}/EFI/boot/bootx64.efi ||\n", script, StringComparison.Ordinal);
        Assert.Contains("kernel ${ntl-url}/casper/vmlinuz initrd=initrd0 ", script, StringComparison.Ordinal);
        Assert.All(script, c => Assert.True(c is '\n' or (>= ' ' and <= '~')));
        Assert.True(FogIpxe.EndsWithBootOrMenu(LinuxNetworkScript.FogEntry("http://10.0.0.1/x/")));
        Assert.Contains("chain http://10.0.0.1/x/boot.ipxe || goto MENU\n", LinuxNetworkScript.FogEntry("http://10.0.0.1/x/"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Files_of_an_iso_go_to_a_folder_or_to_the_server()
    {
        var iso = Iso();
        using (var media = LinuxNetworkMedia.Open(iso))
        {
            Assert.Equal("EFI/boot/bootx64.efi", media.Shim);
            Assert.Equal(["EFI/boot/bootx64.efi", "boot.ipxe", "casper/initrd", "casper/vmlinuz", "image.iso"], media.WebFolder("http://h/x", new(), null).Files.Select(f => f.Path));
            Assert.True(media.Memory(new()) > new FileInfo(iso).Length);
            var nfs = new LinuxNetworkOptions { Source = LinuxNetworkSource.Nfs };
            Assert.Equal(["EFI/boot/bootx64.efi", "boot.ipxe", "casper/initrd", "casper/vmlinuz"], media.WebFolder("http://h/x", nfs, Nfs).Files.Select(f => f.Path));
            Assert.Contains("casper/filesystem.squashfs", media.NfsFolder(nfs).Files.Select(f => f.Path));
            Assert.Empty(media.NfsFolder(new()).Files);
        }

        var context = Context(p => p.Deployment.Pxe.ServerAddress = "10.0.0.1");
        var folder = Assert.IsType<WriteLinuxNetworkAction>(Assert.Single(LinuxNetworkModule.CreateSteps(context, iso)).Actions[0]);
        folder = folder with { Settings = folder.Settings with { Folder = _temp.Combine("web") } };
        var hosted = new FogHostNameTests.HostedContext(new FogModelDriversTests.FakeShell());
        await folder.RunAsync(hosted, CancellationToken.None);
        Assert.Contains("set ntl-url http://10.0.0.1/ntlike/Salle-12\n", File.ReadAllText(_temp.Combine("web", "boot.ipxe")), StringComparison.Ordinal);
        Assert.Equal(File.ReadAllBytes(iso), File.ReadAllBytes(_temp.Combine("web", "image.iso")));

        // L'image suivante, dans le même dossier : les fichiers de celle-ci partent, ceux de l'utilisateur restent.
        folder = folder with { Settings = folder.Settings with { Options = new() { Source = LinuxNetworkSource.Nfs }, Nfs = Nfs } };
        File.WriteAllText(_temp.Combine("web", "casper", "à moi"), "x");
        File.WriteAllText(_temp.Combine("dehors"), "x");
        File.AppendAllLines(_temp.Combine("web", ".ntlike-files"), ["../dehors", "vieux/a/b"]);
        Directory.CreateDirectory(_temp.Combine("web", "vieux", "a"));
        File.WriteAllText(_temp.Combine("web", "vieux", "a", "b"), "x");
        await folder.RunAsync(hosted, CancellationToken.None);
        Assert.Equal([".ntlike-files", "EFI", "boot.ipxe", "casper", "nfs"], Directory.EnumerateFileSystemEntries(_temp.Combine("web")).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal));
        Assert.True(File.Exists(_temp.Combine("web", "casper", "à moi")) && File.Exists(_temp.Combine("dehors")));
        Assert.True(File.Exists(_temp.Combine("web", "nfs", "casper", "filesystem.squashfs")));
        if (!OperatingSystem.IsWindows())
        {
            // Un dossier devenu un lien n'est pas suivi.
            Directory.Move(_temp.Combine("web", "nfs"), _temp.Combine("ailleurs"));
            File.CreateSymbolicLink(_temp.Combine("web", "nfs"), _temp.Combine("ailleurs"));
        }

        await (folder with { Settings = folder.Settings with { Options = new() } }).RunAsync(hosted, CancellationToken.None);
        Assert.Equal(!OperatingSystem.IsWindows(), File.Exists(_temp.Combine("ailleurs", "casper", "filesystem.squashfs")));
        Assert.False(OperatingSystem.IsWindows() && Directory.Exists(_temp.Combine("web", "nfs")));
        Assert.DoesNotContain("nfs", File.ReadAllText(_temp.Combine("web", ".ntlike-files")), StringComparison.Ordinal);

        context = Context(p =>
        {
            p.Deployment.Fog.ServerUrl = "https://fog.exemple.fr/fog";
            p.Deployment.Fog.Ssh.Enabled = true;
            p.Deployment.Fog.Ssh.UserName = "admin";
            p.Deployment.Fog.Ssh.KeyFile = "/cle";
            p.Deployment.Pxe.Linux.ServerFolder = "/srv/x/";
            p.Deployment.Pxe.Linux.Source = LinuxNetworkSource.Nfs;
        });
        var publish = Assert.IsType<PublishLinuxNetworkAction>(Assert.Single(LinuxNetworkModule.CreateSteps(context, iso)).Actions[0]);
        Assert.Equal(("fog.exemple.fr:/images/ntlike/Salle-12", "http://fog.exemple.fr/ntlike/Salle-12"), (publish.Settings.Nfs, publish.Settings.Url));
        var shell = new FogModelDriversTests.FakeShell();
        shell.Files["/srv/x.ntlike-new/ancien"] = ("x", DateTime.UtcNow);
        await publish.RunAsync(new FogHostNameTests.HostedContext(shell), CancellationToken.None);
        Assert.Contains("/images/ntlike/Salle-12.ntlike-new/casper/filesystem.squashfs", shell.Files.Keys);
        Assert.Contains("/srv/x.ntlike-new/boot.ipxe", shell.Files.Keys);
        Assert.DoesNotContain("/srv/x.ntlike-new/ancien", shell.Files.Keys);
        Assert.Contains(shell.Commands, c => c.Contains("mv '\\''/srv/x.ntlike-new'\\'' '\\''/srv/x'\\''", StringComparison.Ordinal));
    }

    /// <summary>Seul ce que l'envoi ferait partir compte pour la place du serveur.</summary>
    [Fact]
    public async Task Room_is_only_needed_for_what_is_sent()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var date = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        LinuxNetworkFile Item(string path, int length) => new(path, length, date, () => new MemoryStream(new byte[length]));
        var folder = new LinuxNetworkFolder([Item("a.squashfs", 5_000_000), Item("boot.ipxe", 10)], []);
        var target = _temp.Combine("srv", "image");
        var publisher = new LinuxNetworkPublisher(new FogDirectImageTests.LocalShell { Programs = FogDirectImageTests.LocalShell.FakeFree(_temp.Combine(), 100) });
        async Task<int> Problems(bool isRebuilt)
        {
            var problems = new List<string>();
            await publisher.CheckAsync(target, folder, isRebuilt, problems.Add);
            return problems.Count;
        }

        Assert.Equal(1, await Problems(false));
        await publisher.PublishAsync(folder, target);
        Assert.Equal((0, 1), (await Problems(false), await Problems(true)));

        // Fichier refait, de même nom et de même taille : sa date le renvoie.
        folder = folder with { Files = [Item("a.squashfs", 5_000_000) with { ModifiedUtc = date.AddMinutes(1) }] };
        Assert.Equal(1, await Problems(false));
        Assert.Equal(5_000_000, await publisher.PublishAsync(folder, target));

        // Restes d'un envoi coupé.
        File.WriteAllText(_temp.Combine("srv", "image") + "/z", "z");
        Directory.CreateDirectory(target + ".ntlike-new");
        File.WriteAllText(target + ".ntlike-new/a.squashfs.ntlike-part", new string('x', 5_000_000));
        Assert.Equal((0, 0), (await Problems(false), await Problems(true)));
    }

    /// <summary>L'ISO servie est celle de cette construction, même quand son chemin ne vient pas du preset.</summary>
    [Fact]
    public void The_iso_asked_for_the_build_is_the_one_served()
    {
        var preset = Preset(p => p.Deployment.Pxe.ServerAddress = "10.0.0.1");
        preset.Linux.Output.Iso.Path = "/sortie/preset.iso";
        var request = new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", IsoOutputPath = "/sortie/demande.iso" };
        var context = new PlanContext(preset, request, new WorkspaceLayout(request.WorkspaceRoot), new SecretResolver(), DefaultToolLocator.Instance, new NoPlanInputs());

        Assert.Equal("/sortie/demande.iso", Assert.IsType<WriteLinuxNetworkAction>(Assert.Single(LinuxNetworkModule.CreateSteps(context, null)).Actions[0]).Iso);
    }

    /// <summary>Un secret qui ne sert qu'à la construction ne quitte pas l'ordinateur ; les autres sont nommés, jamais montrés.</summary>
    [Fact]
    public void Only_the_secrets_of_the_served_image_are_named()
    {
        var secret = SecretValue.FromPlain("mot-secret");
        var preset = Preset(p =>
        {
            p.Deployment.Pxe.ServerAddress = "10.0.0.1";
            p.Linux.Image.Passphrase = secret;
            p.Linux.Domain.Password = secret;
            p.Linux.Install.DiskPassphrase = secret;
            p.Linux.Scripts.Items.Add(new() { Name = "a", Moment = LinuxScriptMoment.Image, SecretArguments = secret });
            p.Linux.Scripts.Items.Add(new() { Name = "b", Moment = LinuxScriptMoment.FirstBoot, SecretArguments = secret, Enabled = false });
            p.Linux.Software.Items.Add(new() { Name = "c", SecretArguments = secret });
        });
        ValidationIssue? Issue(LinuxImageInfo image) => PresetValidator.Validate(preset, new PresetValidationContext { LinuxImage = image }).SingleOrDefault(i => i.Code == "NTL-PXE-131");
        Assert.Null(Issue(LinuxSamples.UbuntuServer()));

        // Cet installeur n'a pas de système à modifier : les mêmes étapes partent avec l'image.
        Assert.Equal(["Arguments secrets de « c »", "Arguments secrets du script « a »"], Issue(LinuxSamples.AlmaLinux())!.Detail!.Split(Environment.NewLine).Order(StringComparer.Ordinal));

        preset.Linux.Network.Wifi.Add(new() { Ssid = "Atelier", Key = secret });
        Assert.Equal("Clé du réseau Wi-Fi « Atelier »", Issue(LinuxSamples.UbuntuServer())!.Detail);
        preset.Linux.Output.Iso.Enabled = false;
        Assert.Null(Issue(LinuxSamples.UbuntuServer()));
    }

    [Fact]
    public void Dhcp_gives_the_script_without_fog()
    {
        var preset = Preset(p => p.Deployment.Pxe.ServerAddress = "10.0.0.1");
        Assert.Equal("http://10.0.0.1/ntlike/Salle-12/boot.ipxe", PxeSettings.FromPreset(preset)!.BootFiles.Ipxe);
        preset.Deployment.Fog.Enabled = true;
        Assert.Equal("default.ipxe", PxeSettings.FromPreset(preset)!.BootFiles.Ipxe);
        Assert.Equal(("ntlike.salle-12", "Salle 12"), LinuxNetworkSettings.FogEntry(preset));
        preset.Deployment.Fog.IpxeMenuEntryName = "a";
        Assert.Equal("a", LinuxNetworkSettings.FogEntry(preset).Name);
    }

    [Fact]
    public void The_added_initrd_is_a_cpio_archive()
    {
        var archive = InitrdArchive.Write([("cdrom/ntlike/run.sh", Encoding.UTF8.GetBytes("#!/bin/sh\n"), 0x1ED), ("cdrom/a", [1, 2, 3], 0x1A4)]);
        using var gzip = new GZipStream(new MemoryStream(archive), CompressionMode.Decompress);
        using var text = new StreamReader(gzip, Encoding.Latin1);
        var content = text.ReadToEnd();
        Assert.Equal(0, content.Length % 4);
        Assert.Equal(5, content.Split("070701").Length - 1);
        if (OperatingSystem.IsWindows() || !File.Exists("/usr/bin/cpio"))
        {
            return;
        }

        File.WriteAllBytes(_temp.Combine("a.gz"), archive);
        Assert.Equal("cdrom\ncdrom/a\ncdrom/ntlike\ncdrom/ntlike/run.sh\n#!/bin/sh\n", Run($"cd '{_temp.Combine()}' && zcat a.gz | cpio -it --quiet && zcat a.gz | cpio -id --quiet && [ -x cdrom/ntlike/run.sh ] && cat cdrom/ntlike/run.sh"));
    }

    [Theory]
    [InlineData("quiet ntlike.name=srv-9 ntlike.fog=http://f/fog", "''", "", "srv-9")]
    [InlineData("quiet ntlike.fog=http://f/fog", "http://autre/fog", "This machine already registered as PC-7", "PC-7")]
    [InlineData("quiet ntlike.fog=http://f/fog", "''", "#!ok", "modele")]
    [InlineData("quiet", "''", "This machine already registered as PC-7", "modele")]
    [InlineData("quiet", "http://f/fog/", "This machine already registered as PC-7", "PC-7")]
    [InlineData("quiet", "http://f/fog 52:54:00:77:00:02=srv-2 52:54:00:77:00:01=srv-1", "This machine already registered as PC-7", "srv-1")]
    [InlineData("quiet ntlike.name=srv-9", "'' 52:54:00:77:00:01=srv-1", "", "srv-9")]
    [InlineData("quiet", "'' 52:54:00:77:00:02=srv-2", "", "modele")]
    public void The_installed_machine_takes_its_own_name(string line, string arguments, string answer, string expected)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Directory.CreateDirectory(_temp.Combine("net", "eth0", "device"));
        File.WriteAllText(_temp.Combine("net", "eth0", "address"), "52:54:00:77:00:01\n");
        Directory.CreateDirectory(_temp.Combine("r", "etc"));
        File.WriteAllText(_temp.Combine("r", "etc", "hostname"), "modele\n");
        File.WriteAllText(_temp.Combine("cmdline"), line + "\n");
        File.WriteAllText(_temp.Combine("f.sh"), LinuxShell.Common());
        var output = Run($$"""
            export NTL_TARGET='{{_temp.Combine("r")}}' NTL_MOMENT=install NTL_CARDS='{{_temp.Combine("net")}}' NTL_CMDLINE='{{_temp.Combine("cmdline")}}' NTL_NAMED='{{_temp.Combine("nom")}}'
            set -eu
            . '{{_temp.Combine("f.sh")}}'
            ntl_net_ask() { case $1 in 'http://f/fog/service/man.hostexists.php?host=ntlike&mac=52:54:00:77:00:01') echo '{{answer}}' ;; *) exit 9 ;; esac; }
            ntl_net_name {{arguments}} >/dev/null
            cat '{{_temp.Combine("r")}}/etc/hostname'
            """);
        Assert.Equal(expected, output.Trim());
        Assert.Equal(expected == "modele" ? null : expected + "\n", File.Exists(_temp.Combine("nom")) ? File.ReadAllText(_temp.Combine("nom")) : null);
    }

    /// <summary>FOG signe son certificat lui-même : le nom est lu quand même, et seulement dans ce cas.</summary>
    [Theory]
    [InlineData("curl", 60, true)]
    [InlineData("curl", 7, false)]
    [InlineData("wget", 5, true)]
    [InlineData("wget", 4, false)]
    public void An_unknown_certificate_does_not_hide_the_name(string tool, int code, bool isRead)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Directory.CreateDirectory(_temp.Combine("outils"));
        File.WriteAllText(_temp.Combine("outils", tool), $"#!/bin/bash\ncase \" $* \" in *' -kfsSL '* | *' --no-check-certificate '*) echo page ;; *) exit {code} ;; esac\n");
        File.WriteAllText(_temp.Combine("f.sh"), LinuxShell.Common());
        Assert.Equal(isRead ? "page" : "rien", Run($$"""
            . '{{_temp.Combine("f.sh")}}'
            /bin/chmod 755 '{{_temp.Combine("outils", tool)}}'
            PATH='{{_temp.Combine("outils")}}:/usr/bin:/bin'
            command() { if [ "$1" = -v ] && [ "$2" != {{tool}} ]; then return 1; fi; builtin command "$@"; }
            ntl_net_ask https://f/fog/ || echo rien
            """).Trim());
    }

    /// <summary>Le nom passe avant toute autre étape, sauf dans un disque fait ici, que personne n'installe.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_name_comes_before_every_other_step(bool hasRoot)
    {
        var preset = Preset(p =>
        {
            p.Linux.Install.Enabled = true;
            p.Linux.Identity.HostName = "poste";
            p.Linux.Domain.Enabled = true;
            p.Linux.Domain.Domain = "contoso.com";
            p.Linux.Domain.When = Core.Linux.Domain.LinuxDomainTime.Install;
            p.Deployment.Fog.Enabled = true;
            p.Deployment.Fog.ServerUrl = "http://10.0.0.5/fog";
            p.Deployment.Pxe.Linux.Machines.Add(new() { Mac = "52-54-00-77-00-01", Name = "srv-1" });
            p.Deployment.Pxe.Linux.Machines.Add(new() { Mac = "525400770001", Name = "doublon" });
        });
        var context = new LinuxPlanContext(TestContexts.Create(preset, kind: null), hasRoot ? LinuxSamples.UbuntuServer() : LinuxSamples.DebianInstaller());
        var work = LinuxPlanBuilder.Collect(context, [.. LinuxModules.All, new LinuxNetworkModule()]);
        var steps = hasRoot ? work.Install : work.Targets[0].Steps;

        Assert.Equal("network-name", steps[0].Name);
        Assert.Equal(["http://10.0.0.5/fog", "52:54:00:77:00:01=srv-1"], steps[0].Arguments);
        Assert.Contains("ntl_identity_host_token 'poste'", steps.First(s => s.Name == "region").Body, StringComparison.Ordinal);
        Assert.Contains(steps, s => s.Name.StartsWith("domain", StringComparison.Ordinal));
        Assert.DoesNotContain(context.InstallSteps, s => s.NeedsInstaller);
    }

    /// <summary>NTLIKE_LINUX_ISO désigne une image réelle.</summary>
    [Fact]
    public void A_real_iso_starts_from_the_network()
    {
        if (Environment.GetEnvironmentVariable("NTLIKE_LINUX_ISO") is not { Length: > 0 } iso)
        {
            return;
        }

        using var media = LinuxNetworkMedia.Open(iso);
        var web = media.WebFolder("http://10.0.0.1/x", new(), null);
        output.WriteLine(media.Script("http://10.0.0.1/x", new(), null));
        Assert.All(web.Files, f => Assert.True(f.Length > 0, f.Path));
        Assert.True(media.Memory(new()) > 0);
        Assert.NotEmpty(media.NfsFolder(new() { Source = LinuxNetworkSource.Nfs }).Files);
    }

    private static LinuxImageInfo Image(LinuxImageKind kind, LinuxInstaller installer, string grub) => new()
    {
        Kind = kind,
        Installer = installer,
        Name = "Essai",
        Layers = [new LinuxLayer("a", 0, 1000) { Path = "live/a.squashfs" }],
        Texts = new Dictionary<string, string> { ["boot/grub/grub.cfg"] = grub },
    };

    /// <summary>ISO d'Ubuntu réduite à ce qu'un démarrage par le réseau lit.</summary>
    private string Iso() => new TestIso("Ubuntu-Server 26.04")
        .File(".disk/info", "Ubuntu-Server 26.04.1 LTS \"Resolute Raccoon\" - Release amd64 (20260826)")
        .File("casper/vmlinuz", "noyau").File("casper/initrd", "initrd").File("casper/filesystem.squashfs", TestSquashFs.Write(new FakeLinuxRoot().File("/etc/os-release", "ID=ubuntu\nPRETTY_NAME=\"Ubuntu 26.04.1 LTS\"\nVERSION_ID=\"26.04\"\n")))
        .File("EFI/boot/bootx64.efi", "shim")
        .File("boot/grub/grub.cfg", "menuentry 'Installer' {\n linux /casper/vmlinuz autoinstall ---\n initrd /casper/initrd\n}\n")
        .Save(_temp.Combine("a.iso"));

    private static Preset Preset(Action<Preset> change)
    {
        var preset = new Preset { Name = "Salle 12", System = PresetSystem.Linux };
        preset.Deployment.Pxe.Linux.Enabled = true;
        change(preset);
        return preset;
    }

    private PlanContext Context(Action<Preset> change)
    {
        var request = new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = _temp.Combine() };
        return new PlanContext(Preset(change), request, new WorkspaceLayout(request.WorkspaceRoot), new SecretResolver(), DefaultToolLocator.Instance, new NoPlanInputs());
    }

    private static string Run(string script)
    {
        using var process = Process.Start(new ProcessStartInfo("/bin/bash", ["-c", script]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(60_000));
        Assert.True(process.ExitCode == 0, output + error.Result);
        return output;
    }
}
