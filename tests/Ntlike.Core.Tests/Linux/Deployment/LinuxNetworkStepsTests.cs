using System.IO.Compression;
using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Deployment.Network;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Deployment;

/// <summary>Une installation par le réseau fait ce que fait le support : l'installeur y trouve ses réponses et ce qui lance les étapes de NTLike.</summary>
public sealed class LinuxNetworkStepsTests : IDisposable
{
    private const string Hook = "usr/lib/finish-install.d/06zntlike";
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <param name="name">Image d'exemple.</param>
    /// <param name="caller">
    /// Fichier qui lance <c>install.sh</c>, où l'installeur le lit : « /cdrom/… » dans l'image, « web:… » à l'adresse servie, « initrd:… » dans
    /// l'archive jointe à l'initrd.
    /// </param>
    [Theory]
    [InlineData("server", "/cdrom/ntlike/{0}.yaml")]
    [InlineData("server-20.04", "/cdrom/ntlike/{0}/user-data")]
    [InlineData("desktop", "/cdrom/ntlike/{0}.yaml")]
    [InlineData("mint", "/cdrom/ntlike/{0}.seed")]
    [InlineData("debian", "initrd:" + Hook)]
    [InlineData("legacy", "initrd:" + Hook)]
    [InlineData("alma", "web:images/product.img")]
    [InlineData("fedora", "web:LiveOS/squashfs.img")]
    [InlineData("leap15", "web:ntlike/{0}.xml")]
    [InlineData("leap16", "web:ntlike/{0}.json")]
    [InlineData("arch", "web:ntlike/{0}.sh")]
    public void The_steps_run_whatever_the_image(string name, string caller)
    {
        using var media = Media(Image(name), out var iso);
        var web = media.WebFolder("http://10.0.0.1/x", new(), null).Files.ToDictionary(f => f.Path, StringComparer.Ordinal);
        var entries = media.Entries(new(), null);
        Assert.All(entries.SelectMany(e => e.Initrds.Prepend(e.Kernel)), p => Assert.Contains(p, web.Keys));
        var prepared = entries.Where(e => e.Title is "Installation automatique" or "Salle").ToList();
        Assert.Equal(2, prepared.Count);

        var archive = web.TryGetValue("netboot/ntlike.gz", out var added) ? Unpack(Read(added)) : [];
        foreach (var (entry, id) in prepared.Select(e => (e, e.Title == "Salle" ? "auto-2" : "auto")))
        {
            // Tout ce que l'entrée nomme existe là où le poste le cherche.
            foreach (var word in entry.Arguments)
            {
                if (word.IndexOf("${ntl-url}/", StringComparison.Ordinal) is >= 0 and var at && word[(at + 11)..].TrimEnd('/') is { Length: > 0 } path)
                {
                    Assert.Contains(web.Keys, k => k == path || k.StartsWith(path + "/", StringComparison.Ordinal));
                }

                if (word.IndexOf("/cdrom/ntlike", StringComparison.Ordinal) is >= 0 and var there)
                {
                    Assert.Contains("url=${ntl-url}/image.iso", entry.Arguments);
                    Assert.Contains(iso.Keys, k => ("/cdrom/" + k).StartsWith(word[there..], StringComparison.Ordinal));
                }

                Assert.DoesNotContain("hd:", word, StringComparison.Ordinal);
                Assert.DoesNotContain("/bootmnt", word, StringComparison.Ordinal);
            }

            var wanted = string.Format(System.Globalization.CultureInfo.InvariantCulture, caller, id);
            if (wanted.StartsWith("/cdrom/", StringComparison.Ordinal))
            {
                Assert.Contains("url=${ntl-url}/image.iso", entry.Arguments);
                Assert.Contains("/cdrom/ntlike/install.sh", iso[wanted[7..]], StringComparison.Ordinal);
                Assert.Contains("ntlike/install.sh", iso.Keys);
            }
            else if (wanted.StartsWith("initrd:", StringComparison.Ordinal))
            {
                Assert.Contains("netboot/ntlike.gz", entry.Initrds);
                Assert.Equal(0x1EDu, archive[wanted[7..]].Mode & 0x1FF);
                Assert.Contains("$folder/install.sh", archive[wanted[7..]].Text, StringComparison.Ordinal);
                Assert.All(new[] { "install.sh", "run.sh" }, f => Assert.Contains("cdrom/ntlike/" + f, archive.Keys));
                Assert.Contains($"ntlike/{id}.gz", entry.Initrds);
            }
            else
            {
                Assert.Contains("ntlike/install.sh", iso[wanted[4..]], StringComparison.Ordinal);
                Assert.All(new[] { wanted[4..], "ntlike/install.sh", "ntlike/run.sh", "ntlike/.list" }, f => Assert.Contains(f, web.Keys));
            }
        }
    }

    /// <summary>Sans étape, rien n'est à lancer.</summary>
    [Fact]
    public void An_image_without_steps_gets_no_hook()
    {
        var iso = new TestIso("Debian").Files("install.amd/vmlinuz", "install.amd/initrd.gz", "netboot/linux", "install/netboot/linux", "install/netboot/initrd.gz", "ntlike/LISEZMOI").Save(_temp.Combine("a.iso"));
        using var media = LinuxNetworkMedia.Open(iso, LinuxSamples.DebianInstaller());
        var archive = Unpack(Read(media.WebFolder("http://h/x", new(), null).Files.Single(f => f.Path == "netboot/ntlike.gz")));
        Assert.Contains("cdrom/ntlike/LISEZMOI", archive.Keys);
        Assert.DoesNotContain(Hook, archive.Keys);
    }

    /// <summary>L'ISO que ferait le plan : chaque fichier qu'il pose, et un fichier quelconque pour ce que l'image avait déjà.</summary>
    private LinuxNetworkMedia Media(LinuxImageInfo image, out Dictionary<string, string> files)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        preset.Deployment.Pxe.Linux.Enabled = true;
        preset.Deployment.Pxe.ServerAddress = "10.0.0.1";
        preset.Linux.Identity.Accounts.Add(new LinuxAccount { Name = "paul", Password = SecretValue.FromPlain("Mot-2-passe") });
        preset.Linux.Software.Items.Add(new LinuxSoftwareItem { Name = "Outil", Kind = LinuxSoftwareKind.Installer, Source = "/logiciels/outil.run", Moment = LinuxMoment.Install });
        preset.Linux.Install.Enabled = true;
        preset.Linux.Install.Profiles.Add(new LinuxInstallProfile { Name = "Salle", HostName = "salle-1" });
        var request = new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = image };
        var plan = new PlanBuilder().Build(preset, request);
        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));

        var context = new LinuxPlanContext(new PlanContext(preset, request, new WorkspaceLayout(request.WorkspaceRoot), new SecretResolver(), new DefaultToolLocator(), new NoPlanInputs()), image);
        var work = LinuxPlanBuilder.Collect(context, LinuxModules.All);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        var menus = LinuxBootMenus.Apply(image, work.Content, preset.Linux.Media).ToList();
        foreach (var file in menus.Concat(work.Content.Files).Concat(LinuxInstallPayload.Files(context, work.Install)))
        {
            texts[file.Path] = file.Content ?? "x";
        }

        var scripts = plan.Steps.SelectMany(s => s.Actions).OfType<LinuxScriptAction>().ToList();
        var body = string.Join('\n', scripts.Select(a => a.Script.Text()));
        files = image.Texts.Keys.Concat(image.Layers.Select(l => l.Path!)).ToDictionary(p => p, p => image.Texts.GetValueOrDefault(p, "x"), StringComparer.Ordinal);
        foreach (var path in scripts.Single(a => a.Script.Name.EndsWith("media", StringComparison.Ordinal)).Lines.Where(l => l.StartsWith('/')).Select(l => l[1..]))
        {
            files[path] = texts.GetValueOrDefault(path, "x");
        }

        // Ce que les scripts font d'eux-mêmes, au même endroit.
        if (body.Contains("ntl_initrd_answers", StringComparison.Ordinal))
        {
            foreach (var path in files.Keys.Where(k => k.EndsWith(".cfg", StringComparison.Ordinal) && k.StartsWith("ntlike/", StringComparison.Ordinal)).ToList())
            {
                files.Remove(path);
                files[Path.ChangeExtension(path, ".gz").Replace('\\', '/')] = "réponses";
            }
        }

        foreach (var (command, path) in new[] { ("ntl_media_list", "ntlike/.list"), ("ntl_anaconda_hook", "images/product.img"), ("ntl_live_install", "LiveOS/squashfs.img") })
        {
            if (body.Contains(command, StringComparison.Ordinal))
            {
                files[path] = command == "ntl_media_list" ? "install.sh\nrun.sh\n" : body[body.IndexOf(command, StringComparison.Ordinal)..];
            }
        }

        var texted = files;
        var changed = image with { Texts = image.Texts.Keys.Union(menus.Select(m => m.Path)).ToDictionary(k => k, k => texted[k]) };
        foreach (var path in LinuxBootMenus.Read(changed).Where(e => e.StartsImage).SelectMany(e => e.Initrds.Append(e.Kernel!)).Select(p => p[(p.IndexOf(')', StringComparison.Ordinal) + 1)..].TrimStart('/')))
        {
            files.TryAdd(path, "x");
        }

        if (image.Installer == LinuxInstaller.Agama)
        {
            files["install/repodata/repomd.xml"] = "x";
        }

        if (image.Kind == LinuxImageKind.DebianInstaller)
        {
            files["install/netboot/linux"] = files["install/netboot/initrd.gz"] = "x";
        }

        var iso = files.Aggregate(new TestIso(image.Label ?? "x"), (all, f) => all.File(f.Key, f.Value)).Save(_temp.Combine("a.iso"));
        return LinuxNetworkMedia.Open(iso, changed);
    }

    private static LinuxImageInfo Image(string name) => name switch
    {
        "server" => LinuxSamples.UbuntuServer(),
        "server-20.04" => LinuxSamples.UbuntuServer() with { Version = "20.04.6", Codename = "focal" },
        "desktop" => LinuxSamples.UbuntuDesktop() with
        {
            Texts = new Dictionary<string, string> { ["boot/grub/grub.cfg"] = "menuentry \"Try or Install Ubuntu\" {\n\tlinux\t/casper/vmlinuz  --- quiet splash\n\tinitrd\t/casper/initrd\n}\n" },
        },
        "mint" => LinuxSamples.Mint() with
        {
            Texts = new Dictionary<string, string> { ["boot/grub/grub.cfg"] = "menuentry \"Start Linux Mint\" {\n\tlinux\t/casper/vmlinuz  file=/cdrom/preseed/linuxmint.seed boot=casper quiet splash --\n\tinitrd\t/casper/initrd.lz\n}\n" },
        },
        "debian" => LinuxSamples.DebianInstaller(),
        "legacy" => LinuxSamples.UbuntuLegacy(),
        "alma" => LinuxSamples.AlmaLinux(),
        "fedora" => LinuxSamples.FedoraLive(),
        "leap15" => LinuxSamples.Leap15(),
        "leap16" => LinuxSamples.Leap16(),
        _ => LinuxSamples.Arch(),
    };

    private static byte[] Read(LinuxNetworkFile file)
    {
        using var stream = file.Open();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>Contenu d'une archive cpio « newc » compressée.</summary>
    private static Dictionary<string, (uint Mode, string Text)> Unpack(byte[] archive)
    {
        using var gzip = new GZipStream(new MemoryStream(archive), CompressionMode.Decompress);
        using var copy = new MemoryStream();
        gzip.CopyTo(copy);
        var (data, at, files) = (copy.ToArray(), 0, new Dictionary<string, (uint, string)>(StringComparer.Ordinal));
        uint Field(int n) => Convert.ToUInt32(Encoding.ASCII.GetString(data, at + 6 + (n * 8), 8), 16);
        while (true)
        {
            var (mode, size, length) = (Field(1), (int)Field(6), (int)Field(11));
            var name = Encoding.UTF8.GetString(data, at + 110, length - 1);
            if (name == "TRAILER!!!")
            {
                return files;
            }

            var start = (at + 110 + length + 3) / 4 * 4;
            files[name] = (mode, Encoding.UTF8.GetString(data, start, size));
            at = (start + size + 3) / 4 * 4;
        }
    }
}
