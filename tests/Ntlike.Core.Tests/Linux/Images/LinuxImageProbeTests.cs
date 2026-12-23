using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Images.Disks;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Images;

/// <summary>Reconnaissance de chaque famille d'images, sur des images d'essai qui ont les fichiers et les textes des vraies.</summary>
public sealed class LinuxImageProbeTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("ntlike-probe-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>Nom du support → nature, famille, distribution, nom, version, nom de code, édition, architecture, date, installeur.</summary>
    public static TheoryData<string, string> Media => new()
    {
        { "casper-server", "Casper|Debian|ubuntu|Ubuntu Server 26.04.1 LTS|26.04.1|resolute|server|amd64|20260826|Subiquity" },
        { "casper-desktop", "Casper|Debian|ubuntu|Ubuntu 24.04.5 LTS|24.04.5|noble|desktop|amd64|20260914|DesktopProvision" },
        { "casper-server-20", "Casper|Debian|ubuntu|Ubuntu Server 20.04.6 LTS|20.04.6|focal|server|amd64|20230314|Subiquity" },
        { "casper-ubiquity", "Casper|Debian|ubuntu|Xubuntu 20.04.6 LTS|20.04.6|focal|desktop|amd64|20230316|Ubiquity" },
        { "casper-kubuntu", "Casper|Debian|ubuntu|Kubuntu 26.04.1 LTS|26.04.1|resolute|desktop|amd64|20260827|Calamares" },
        { "casper-lubuntu", "Casper|Debian|ubuntu|Lubuntu 26.04.1 LTS|26.04.1|resolute|desktop|amd64|20260827|Calamares" },
        { "mint", "Casper|Debian|linuxmint|Linux Mint 22.3|22.3|noble|desktop|amd64|20260108|Ubiquity" },
        { "pop", "Casper|Debian|pop|Pop!_OS 24.04 LTS|24.04|noble|desktop|amd64||None" },
        { "debian-live", "DebianLive|Debian|debian|Debian GNU/Linux 13.2.0|13.2.0|trixie|live|amd64|20251115|Calamares" },
        { "kali-live", "DebianLive|Debian|kali|Kali GNU/Linux 2026.4|2026.4|kali-rolling|live|amd64|20261130|DebianInstaller" },
        { "debian-netinst", "DebianInstaller|Debian|debian|Debian GNU/Linux 13.2.0|13.2.0|trixie|netinst|amd64|20251115|DebianInstaller" },
        { "debian-dvd", "DebianInstaller|Debian|debian|Debian GNU/Linux 13.2.0|13.2.0|trixie|dvd|arm64|20251115|DebianInstaller" },
        { "debian-mini", "DebianInstaller|Debian|debian|Debian GNU/Linux trixie||trixie|netboot|amd64|20251105|DebianInstaller" },
        { "ubuntu-legacy", "DebianInstaller|Debian|ubuntu|Ubuntu Server 20.04.1 LTS|20.04.1|focal|server|amd64|20200731|DebianInstaller" },
        { "proxmox", "DebianInstaller|Debian|debian|Proxmox Virtual Environment 9.1-1|9.1-1||pve|amd64||None" },
        { "fedora-server", "Anaconda|RedHat|fedora|Fedora 43|43||server|amd64|20251023|Anaconda" },
        { "alma-dvd", "Anaconda|RedHat|almalinux|AlmaLinux 10.1|10.1||dvd|amd64|20251124|Anaconda" },
        { "rhel-boot", "Anaconda|RedHat|rhel|Red Hat Enterprise Linux 10.1|10.1||boot|arm64|20251001|Anaconda" },
        { "fedora-live", "LiveOs|RedHat|fedora|Fedora Linux 43 (Workstation Edition)|43||workstation|amd64||Anaconda" },
        { "suse-15", "SuseInstaller|Suse|opensuse-leap|openSUSE Leap 15.6|15.6||dvd|amd64||Yast" },
        { "suse-tumbleweed-net", "SuseInstaller|Suse|opensuse-tumbleweed|openSUSE Tumbleweed|20261220||netinst|amd64||Yast" },
        { "suse-agama", "SuseInstaller|Suse|opensuse-leap|openSUSE Leap 16.0|16.0||offline|amd64||Agama" },
        { "suse-live", "LiveOs|Suse|opensuse-tumbleweed|openSUSE Tumbleweed|20261220||live|amd64||None" },
        { "arch", "Archiso|Arch|arch|Arch Linux|2026.12.01||live|amd64|20261201|Archinstall" },
        { "endeavour", "Archiso|Arch|endeavouros|EndeavourOS|2026.11.24||live|amd64|20261124|Calamares" },
    };

    [Theory]
    [MemberData(nameof(Media))]
    public void Every_family_is_recognised_in_an_iso_and_in_its_folder(string name, string expected)
    {
        Assert.Equal(expected, Text(LinuxImageProbe.Read(Build(name, false).Save(Path.Combine(_directory, "rock.iso")))));
        var joliet = LinuxImageProbe.Read(Build(name, true).Save(Path.Combine(_directory, "joliet.iso")));
        Assert.Equal(expected, Text(joliet));
        Assert.Equal(Build(name, false).Label, joliet!.Label);

        var folder = Path.Combine(_directory, "extraite");
        Build(name, false).Extract(folder);
        var extracted = LinuxImageProbe.Read(folder);

        // Sans étiquette de volume, ces deux familles n'ont que leurs fichiers.
        if (name is not ("fedora-live" or "suse-live"))
        {
            Assert.Equal(expected, Text(extracted));
        }

        Assert.Equal(joliet.Texts, extracted!.Texts);
        Assert.Equal(joliet.BootFiles, extracted.BootFiles);
    }

    [Fact]
    public async Task Catalogue_gives_variants_languages_and_the_live_session()
    {
        var path = Build("casper-desktop", false).Save(Path.Combine(_directory, "bureau.iso"));
        var image = LinuxImageProbe.Read(path)!;

        Assert.Equal(["ubuntu-desktop-minimal", "ubuntu-desktop"], image.Variants.Select(v => v.Id));
        var full = image.Variants[1];
        Assert.Equal("Ubuntu Desktop", full.Name);
        Assert.Equal("Toutes les applications, sur plusieurs lignes.", full.Description);
        Assert.Equal(["minimal", "minimal.standard"], full.Layers);
        Assert.Equal(["fr=minimal.standard.fr", "no-languages=minimal.standard.no-languages"], full.Languages.Select(l => $"{l.Key}={l.Value}"));
        Assert.Equal(["minimal", "minimal.standard.enhanced-secureboot"], full.Alternates);
        Assert.Equal(6_521_954_304, full.Size);
        Assert.Equal((true, false), (image.Variants[0].IsDefault, full.IsDefault));
        Assert.Equal(["minimal", "minimal.standard", "minimal.standard.live"], image.LiveLayers);
        Assert.Contains("casper/install-sources.yaml", image.Texts.Keys);
        Assert.Contains("boot/grub/x86_64-efi/grub.cfg", image.Texts.Keys);

        // Les couches se lisent à leur place dans l'ISO.
        var options = new LinuxImageOptions { ModifyLive = true, Languages = { "fr" } };
        var targets = LinuxTargets.Of(image, options);
        Assert.Equal(["ubuntu-desktop-minimal-fr", "ubuntu-desktop-fr", "live"], targets.Select(t => t.Id));
        using var root = await new LinuxRootReader().OpenAsync(path, image, targets[1]);
        Assert.NotNull(root);
        Assert.Equal("fr", root.ReadText("/etc/langue"));
        Assert.Null(root.Find("/usr/share/en"));
        Assert.Equal("noble", image.Codename);
    }

    [Theory]
    [InlineData("casper-server-20", "filesystem:filesystem", "filesystem installer")]
    [InlineData("casper-lubuntu", "minimal.standard:minimal+minimal.standard", "minimal minimal.standard minimal.standard.live")]
    [InlineData("casper-ubiquity", "", "filesystem")]
    [InlineData("casper-server", "ubuntu-server:base+base.server", "base base.server base.server.installer base.server.installer.generic")]
    public void Older_layouts_give_their_layers(string name, string variants, string live)
    {
        var image = LinuxImageProbe.Read(Build(name, false).Save(Path.Combine(_directory, "a.iso")))!;
        Assert.Equal(variants, string.Join(' ', image.Variants.Select(v => $"{v.Id}:{string.Join('+', v.Layers)}")));
        Assert.Equal(live, string.Join(' ', image.LiveLayers));
    }

    [Fact]
    public void Menus_and_their_modules_are_listed()
    {
        var legacy = LinuxImageProbe.Read(Build("ubuntu-legacy", false).Save(Path.Combine(_directory, "a.iso")))!;
        Assert.Contains("isolinux/txt.cfg", legacy.Texts.Keys);
        Assert.Contains("preseed/ubuntu-server.seed", legacy.Texts.Keys);
        Assert.Contains("isolinux/vesamenu.c32", legacy.BootFiles);

        var mini = LinuxImageProbe.Read(Build("debian-mini", false).Save(Path.Combine(_directory, "b.iso")))!;
        Assert.Contains("txt.cfg", mini.Texts.Keys);
        Assert.Contains("vesamenu.c32", mini.BootFiles);
        Assert.DoesNotContain("linux", mini.Texts.Keys);

        var arch = LinuxImageProbe.Read(Build("arch", false).Save(Path.Combine(_directory, "c.iso")))!;
        Assert.Contains("loader/entries/01-archiso-linux.conf", arch.Texts.Keys);
        Assert.Contains("boot/syslinux/archiso_sys-linux.cfg", arch.Texts.Keys);
    }

    [Theory]
    [InlineData("windows")]
    [InlineData("vide")]
    public void Other_images_are_left_to_the_usual_path(string name)
    {
        var iso = name == "windows" ? new TestIso("CCCOMA_X64FRE").Files("README.TXT") : new TestIso("DONNEES").Files("photos/a.jpg", "boot/bootfix.bin", "live/film.avi");
        Assert.Null(LinuxImageProbe.Read(iso.Save(Path.Combine(_directory, "a.iso"))));
        Directory.CreateDirectory(Path.Combine(_directory, "x"));
        Assert.Null(LinuxImageProbe.Read(Path.Combine(_directory, "x")));
        File.WriteAllText(Path.Combine(_directory, "notes.gz"), "du texte");
        Assert.Null(LinuxImageProbe.Read(Path.Combine(_directory, "notes.gz")));
        File.WriteAllBytes(Path.Combine(_directory, "zero.img"), new byte[4 * 1024 * 1024]);
        Assert.Null(LinuxImageProbe.Read(Path.Combine(_directory, "zero.img")));
    }

    [Fact]
    public void An_incomplete_image_is_refused()
    {
        var data = Build("casper-server", false).File("casper/vmlinuz", new byte[3 * 1024 * 1024]).ToArray();
        var path = Path.Combine(_directory, "a.iso");
        File.WriteAllBytes(path, data[..(data.Length / 2)]);
        Assert.Throws<EndOfStreamException>(() => LinuxImageProbe.Read(path));
    }

    [Theory]
    [InlineData(".squashfs")]
    [InlineData(".tar")]
    [InlineData(".tar.gz")]
    [InlineData(".tar.xz")]
    [InlineData(".tar.zst")]
    [InlineData(".wsl")]
    public async Task A_lone_system_is_recognised_and_read(string extension)
    {
        var path = Path.Combine(_directory, "racine" + extension);
        var system = NewSystem("debian", "Debian GNU/Linux 13 (trixie)", "13", "trixie", ["bash"]).File("/var/lib/x", new byte[200_000]);
        if (extension == ".squashfs")
        {
            File.WriteAllBytes(path, TestSquashFs.Write(system));
        }
        else
        {
            WriteTar(path, extension, system);
        }

        var image = LinuxImageProbe.Read(path)!;
        Assert.Equal($"RootFileSystem|Debian|debian|Debian GNU/Linux 13 (trixie)|13|trixie|{(extension == ".wsl" ? "wsl" : "")}|amd64||None", Text(image));
        Assert.Equal("racine", image.Layers[0].Name);

        var progress = new List<double>();
        using var root = await new LinuxRootReader().OpenAsync(path, image, LinuxTargets.Of(image, new LinuxImageOptions())[0], new Progress(progress.Add));
        Assert.NotNull(root);
        Assert.Equal("Package: bash\nStatus: install ok installed\n", root.ReadText("/var/lib/dpkg/status"));
        Assert.Equal(200_000, root.Find("/var/lib/x")!.Size);
        Assert.Equal("sh", root.Find("/bin/sh")!.Name);
        Assert.All(progress, p => Assert.InRange(p, 0, 1));
    }

    [Theory]
    [InlineData("EFI/BOOT/grub.cfg", @"linux /images/pxeboot/vmlinuz inst.stage2=hd:LABEL=RHEL\x208 quiet", "RHEL 8")]
    [InlineData("isolinux/isolinux.cfg", "append initrd=initrd.img inst.stage2=hd:LABEL=Fedora-S-43:/x quiet", "Fedora-S-43")]
    [InlineData("boot/grub2/grub.cfg", "search --no-floppy --set=root -l 'Leap 15'\nmenuentry x {", "Leap 15")]
    [InlineData("isolinux/isolinux.cfg", "append initrd=initrd.img quiet", null)]
    public void An_extracted_image_finds_its_volume_name_in_its_menus(string menu, string text, string? label)
    {
        var folder = Path.Combine(_directory, "extraite");
        new TestIso("Perdu").File(menu, text + "\n").Files("images/install.img").Extract(folder);

        Assert.Equal(label, LinuxImageProbe.Read(folder)!.Label);
    }

    [Fact]
    public async Task An_extracted_system_is_recognised_in_its_folder()
    {
        var folder = Path.Combine(_directory, "racine");
        new TestIso("").File("etc/os-release", "ID=arch\nPRETTY_NAME=\"Arch Linux\"\n").File("usr/bin/bash", Elf()).Extract(folder);

        var image = LinuxImageProbe.Read(folder)!;
        Assert.Equal("RootFileSystem|Arch|arch|Arch Linux||||amd64||None", Text(image));
        using var root = await new LinuxRootReader().OpenAsync(folder, image, LinuxTargets.Of(image, new LinuxImageOptions())[0]);
        Assert.Equal(["bash"], root!.List("/usr/bin").Select(e => e.Name));
    }

    [Theory]
    [InlineData("a.qcow2", DiskFormat.Qcow2, "partition-2", 2)]
    [InlineData("a.vhdx", DiskFormat.Vhdx, "partition-2", 2)]
    [InlineData("mbr.raw", DiskFormat.Raw, "partition-5", 3)]
    public async Task A_disk_shows_its_root(string name, DiskFormat format, string layer, int partitions)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllBytes(path, ImageFileSystemTests.Load("disk-" + name));

        var image = LinuxImageProbe.Read(path)!;
        Assert.Equal("Disk|Debian|ubuntu|Ubuntu 24.04.5 LTS|24.04|noble|||" + "|None", Text(image));
        Assert.Equal((format, 8 * 1024 * 1024L, partitions), (image.Disk!.Format, image.Disk.Size, image.Disk.Partitions.Count));
        Assert.Equal([layer], image.Layers.Select(l => l.Name));
        using var root = await new LinuxRootReader().OpenAsync(path, image, LinuxTargets.Of(image, new LinuxImageOptions())[0]);
        Assert.Equal("seul\n", root!.ReadText("/opt/seul"));
    }

    [Fact]
    public void Archives_stop_when_asked()
    {
        var path = Path.Combine(_directory, "a.tar.gz");
        WriteTar(path, ".tar.gz", NewSystem("debian", "Debian", "13", "trixie", []));
        using var source = new CancellationTokenSource();
        source.Cancel();
        Assert.Throws<OperationCanceledException>(() => LinuxImageProbe.Read(path, null, source.Token));
    }

    private static string Text(LinuxImageInfo? image) => image is null
        ? "null"
        : $"{image.Kind}|{image.Family}|{image.Distribution}|{image.Name}|{image.Version}|{image.Codename}|{image.Edition}|{image.Architecture}|{image.Date}|{image.Installer}";

    private static byte[] Elf(byte machine = 0x3E)
    {
        var data = new byte[64];
        "\u007fELF\u0002\u0001\u0001"u8.CopyTo(data);
        data[18] = machine;
        return data;
    }

    private static FakeLinuxRoot NewSystem(string id, string name, string? version, string? codename, string[] packages, string? more = null) => new FakeLinuxRoot()
        .File("/usr/lib/os-release", $"PRETTY_NAME=\"{name}\"\nID={id}\n{(version is null ? "" : $"VERSION_ID=\"{version}\"\n")}{(codename is null ? "" : $"VERSION_CODENAME={codename}\n")}{more}")
        .Link("/etc/os-release", "../usr/lib/os-release")
        .File("/usr/bin/sh", Elf(), 493)
        .Link("/bin", "usr/bin")
        .File("/var/lib/dpkg/status", string.Concat(packages.Select(p => $"Package: {p}\nStatus: install ok installed\n")));

    private static void WriteTar(string path, string extension, FakeLinuxRoot system)
    {
        using var memory = new MemoryStream();
        using (var tar = new TarWriter(memory, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var (name, entry) in system.Walk("/"))
            {
                var type = entry.Type switch { LinuxEntryType.File => TarEntryType.RegularFile, LinuxEntryType.Directory => TarEntryType.Directory, _ => TarEntryType.SymbolicLink };
                var item = new PaxTarEntry(type, "." + name);
                using var content = entry.Type == LinuxEntryType.File ? system.OpenRead(name) : null;
                if (content is not null)
                {
                    item.DataStream = content;
                }

                if (entry.LinkTarget is not null)
                {
                    item.LinkName = entry.LinkTarget;
                }

                tar.WriteEntry(item);
            }
        }

        memory.Position = 0;
        using var file = File.Create(path);
        switch (extension)
        {
            case ".tar":
                memory.CopyTo(file);
                break;
            case ".tar.xz":
                WriteStoredXz(memory.ToArray(), file);
                break;
            case ".tar.zst":
                using (var zstd = new ZstdSharp.CompressionStream(file))
                {
                    memory.CopyTo(zstd);
                }

                break;
            default:
                using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
                {
                    memory.CopyTo(gzip);
                }

                break;
        }
    }

    /// <summary>Fichier .xz sans compression ni contrôle, pour essayer le découpage du format ; les vraies données sont dans <c>TestData/Linux/images</c>.</summary>
    private static void WriteStoredXz(byte[] data, Stream output)
    {
        byte[] flags = [0, 0];
        output.Write([0xFD, (byte)'7', (byte)'z', (byte)'X', (byte)'Z', 0, .. flags, .. Sum(flags)]);
        byte[] header = [2, 0, 0x21, 1, 0x16, 0, 0, 0];
        output.Write([.. header, .. Sum(header)]);
        long packed = 0;
        for (var i = 0; i < data.Length; i += 65536)
        {
            var count = Math.Min(65536, data.Length - i);
            output.Write([(byte)(i == 0 ? 1 : 2), (byte)((count - 1) >> 8), (byte)(count - 1), .. data.AsSpan(i, count)]);
            packed += count + 3;
        }

        output.WriteByte(0);
        packed++;
        output.Write(new byte[(4 - (packed % 4)) % 4]);
        List<byte> index = [0, 1, .. Number(header.Length + 4 + packed), .. Number(data.Length)];
        while (index.Count % 4 != 0)
        {
            index.Add(0);
        }

        output.Write([.. index, .. Sum([.. index])]);
        byte[] footer = [.. BitConverter.GetBytes((index.Count + 4) / 4 - 1), .. flags];
        output.Write([.. Sum(footer), .. footer, (byte)'Y', (byte)'Z']);

        static byte[] Sum(byte[] part) => BitConverter.GetBytes(Ntlike.Core.Linux.Images.Compression.Crc32.Compute(part));

        static IEnumerable<byte> Number(long value)
        {
            for (; value >= 0x80; value >>= 7)
            {
                yield return (byte)(value | 0x80);
            }

            yield return (byte)value;
        }
    }

    private static TestIso Build(string name, bool joliet)
    {
        byte[] Ubuntu(string version, string codename, params string[] packages) =>
            TestSquashFs.Write(NewSystem("ubuntu", $"Ubuntu {version}", version, codename, packages, "ID_LIKE=debian\n"));
        var small = TestSquashFs.Write(new FakeLinuxRoot().File("/etc/x"));
        TestIso Iso(string label) => new(label) { IsJoliet = joliet };
        const string Grub = "boot/grub/grub.cfg";
        switch (name)
        {
            case "casper-server":
                return Iso("Ubuntu-Server 26.04.1 LTS amd64")
                    .File(".disk/info", "Ubuntu-Server 26.04.1 LTS \"Resolute Raccoon\" - Release amd64 (20260826)")
                    .File("casper/base.squashfs", Ubuntu("26.04", "resolute")).File("casper/base.server.squashfs", small)
                    .File("casper/base.server.installer.squashfs", small).File("casper/base.server.installer.generic.squashfs", small).File("casper/base.server.installer.generic-hwe.squashfs", small)
                    .File("casper/install-sources.yaml", "version: 2\nsources:\n- default: true\n  id: ubuntu-server\n  name:\n    en: Ubuntu Server\n  path: base.server.squashfs\n  size: 3055915008\n")
                    .File("dists/resolute/Release", "Origin: Ubuntu\nCodename: resolute\nVersion: 26.04\nArchitectures: amd64\n")
                    .File(Grub, "menuentry \"Try or Install Ubuntu Server\" {\n}\n");
            case "casper-desktop":
                return Iso("Ubuntu 24.04.5 LTS amd64")
                    .File(".disk/info", "Ubuntu 24.04.5 LTS \"Noble Numbat\" - Release amd64 (20260914)")
                    .File("casper/minimal.squashfs", TestSquashFs.Write(NewSystem("ubuntu", "Ubuntu", "24.04", "noble", []).File("/usr/share/en")))
                    .File("casper/minimal.fr.squashfs", TestSquashFs.Write(new FakeLinuxRoot().File("/etc/langue", "fr").Directory("/usr/share"), "/usr/share/en"))
                    .File("casper/minimal.standard.squashfs", small).File("casper/minimal.standard.no-languages.squashfs", small)
                    .File("casper/minimal.standard.fr.squashfs", TestSquashFs.Write(new FakeLinuxRoot().File("/etc/langue", "fr").Directory("/usr/share"), "/usr/share/en"))
                    .File("casper/minimal.standard.live.squashfs", small)
                    .File("casper/minimal.standard.live.manifest", "+snap:ubuntu-desktop-bootstrap\t24.04/stable\t680\n+casper\t1.498\n-calamares\t1\n")
                    .File("casper/install-sources.yaml", """
                        - default: true
                          description:
                            en: Un bureau, un navigateur.
                          id: ubuntu-desktop-minimal
                          name:
                            en: Ubuntu Desktop (minimized)
                          path: minimal.squashfs
                          preinstalled_langs:
                          - fr
                          - ''
                          size: 4826120192
                          type: fsimage-layered
                          variant: desktop
                        - default: false
                          description:
                            en: Toutes les applications,
                              sur plusieurs lignes.
                          id: ubuntu-desktop
                          name:
                            en: Ubuntu Desktop
                          path: minimal.standard.squashfs
                          preinstalled_langs:
                          - fr
                          - ''
                          size: 6521954304
                          type: fsimage-layered
                          variant: desktop
                          variations:
                            standard:
                              path: minimal.standard.squashfs
                              size: 6521954304
                            standard-enhanced-secureboot:
                              path: minimal.standard.enhanced-secureboot.squashfs
                              size: 6621954304
                              snapd_system_label: enhanced-secureboot-desktop
                        """)
                    .File("casper/minimal.standard.enhanced-secureboot.squashfs", small)
                    .File(Grub, "linux\t/casper/vmlinuz layerfs-path=minimal.standard.live.squashfs --- quiet splash\n").File("boot/grub/x86_64-efi/grub.cfg", "source /boot/grub/grub.cfg\n");
            case "casper-server-20":
                return Iso("Ubuntu-Server 20.04.6 LTS amd64").File(".disk/info", "Ubuntu-Server 20.04.6 LTS \"Focal Fossa\" - Release amd64 (20230314)")
                    .File("casper/filesystem.squashfs", Ubuntu("20.04", "focal")).File("casper/installer.squashfs", small).File("casper/filesystem.manifest", "bash\t5.0\n");
            case "casper-ubiquity":
                return Iso("Xubuntu 20.04.6 LTS amd64").File(".disk/info", "Xubuntu 20.04.6 LTS \"Focal Fossa\" - Release amd64 (20230316)")
                    .File("casper/filesystem.squashfs", Ubuntu("20.04", "focal")).File("casper/filesystem.manifest", "bash\t5.0\nubiquity\t20.04.15\n").File("isolinux/txt.cfg", "label live\n");
            case "casper-kubuntu":
                // Ni manifeste ni taille : l'installeur se lit dans le système.
                return Iso("Kubuntu 26.04.1 LTS amd64").File(".disk/info", "Kubuntu 26.04.1 LTS \"Resolute Raccoon\" - Release amd64 (20260827)")
                    .File("casper/filesystem.squashfs", Ubuntu("26.04", "resolute", "bash", "calamares"));
            case "casper-lubuntu":
                return Iso("Lubuntu 26.04.1 LTS amd64").File(".disk/info", "Lubuntu 26.04.1 LTS \"Resolute Raccoon\" - Release amd64 (20260827)")
                    .File("casper/minimal.squashfs", Ubuntu("26.04", "resolute")).File("casper/minimal.standard.squashfs", small).File("casper/minimal.standard.live.squashfs", small)
                    .File("casper/minimal.standard.live.manifest", "+calamares\t3.3\n").File(Grub, "linux /casper/vmlinuz layerfs-path=minimal.standard.live.squashfs --- quiet\n");
            case "mint":
                return Iso("Linux Mint 22.3 Cinnamon 64-bit").File(".disk/info", "Linux Mint 22.3 \"Zena\" - Release amd64 20260108")
                    .File("casper/filesystem.squashfs", TestSquashFs.Write(NewSystem("linuxmint", "Linux Mint 22.3", "22.3", "zena", ["ubiquity"], "ID_LIKE=\"ubuntu debian\"\n")))
                    .File("dists/noble/Release", "Origin: Ubuntu\nCodename: noble\nVersion: 24.04\nArchitectures: amd64\n");
            case "pop":
                return Iso("Pop_OS 24.04 amd64 Intel").File(".disk/info", "Pop_OS 24.04 LTS \"Noble Numbat\" - Release amd64")
                    .File("casper_pop-os_24.04_amd64_intel_debug_1/filesystem.squashfs", TestSquashFs.Write(NewSystem("pop", "Pop!_OS 24.04 LTS", "24.04", "noble", ["distinst"], "ID_LIKE=\"ubuntu debian\"\n")));
            case "debian-live":
                return Iso("d-live 13.2.0 gn amd64").File(".disk/info", "Official Debian GNU/Linux Live 13.2.0 gnome 2025-11-15T10:11")
                    .File("live/filesystem.squashfs", TestSquashFs.Write(NewSystem("debian", "Debian GNU/Linux 13 (trixie)", "13", "trixie", []))).File("live/filesystem.packages", "bash\t5.2\ncalamares\t3.3\n")
                    .File("dists/trixie/Release", "Origin: Debian\nCodename: trixie\nVersion: 13.2\nArchitectures: amd64\n").Files("install/vmlinuz", "isolinux/isolinux.bin");
            case "kali-live":
                return Iso("Kali Live").File(".disk/info", "Kali GNU/Linux 2026.4 \"Kali-rolling\" - Official amd64 Live 20261130")
                    .File("live/filesystem.squashfs", TestSquashFs.Write(NewSystem("kali", "Kali GNU/Linux Rolling", "2026.4", "kali-rolling", ["bash"], "ID_LIKE=debian\n"))).Files("install/gtk/initrd.gz");
            case "debian-netinst":
                return Iso("Debian 13.2.0 amd64 n").File(".disk/info", "Debian GNU/Linux 13.2.0 \"Trixie\" - Official amd64 NETINST with firmware 20251115-09:14")
                    .File(".disk/cd_type", "not_complete/single\n").Files("install.amd/initrd.gz", "install.amd/vmlinuz", "pool/main/b/bash.deb")
                    .File("dists/trixie/Release", "Origin: Debian\nCodename: trixie\nVersion: 13.2\nArchitectures: amd64\n");
            case "debian-dvd":
                return Iso("Debian 13.2.0 arm64 1").File(".disk/info", "Debian GNU/Linux 13.2.0 \"Trixie\" - Official arm64 DVD Binary-1 with firmware 20251115-09:14")
                    .File(".disk/cd_type", "dvd").Files("install.a64/initrd.gz", "pool/main/b/bash.deb");
            case "debian-mini":
                return Iso("CDROM").File(".disk/mini-info", "Debian GNU/Linux trixie \"Trixie\" - amd64 20251105").Files("linux", "initrd.gz", "isolinux.bin", "vesamenu.c32").File("isolinux.cfg", "include menu.cfg\n").File("txt.cfg", "label install\n");
            case "ubuntu-legacy":
                return Iso("Ubuntu-Server 20.04.1 LTS amd64").File(".disk/info", "Ubuntu-Server 20.04.1 LTS \"Focal Fossa\" - Release amd64 (20200731)").File(".disk/cd_type", "full_cd/single")
                    .Files("install/initrd.gz", "install/vmlinuz", "pool/main/b/bash.deb", "isolinux/vesamenu.c32", "isolinux/isolinux.bin").File("isolinux/txt.cfg", "label install\n").File("preseed/ubuntu-server.seed", "d-i x\n");
            case "proxmox":
                return Iso("PVE").File(".cd-info", "PRODUCT='pve'\nPRODUCTLONG='Proxmox Virtual Environment'\nRELEASE='9.1'\nISORELEASE='1'\n").Files("proxmox/packages/pve.deb", "boot/initrd.img", "pve-base.squashfs");
            case "fedora-server":
                return Iso("Fedora-S-dvd-x86_64-43").File(".discinfo", "1761177600.0\nFedora 43\nx86_64\n")
                    .File(".treeinfo", "[general]\narch = x86_64\nfamily = Fedora\nversion = 43\nvariant = Server\n[release]\nname = Fedora\nversion = 43\n").Files("images/install.img", "images/pxeboot/vmlinuz", "Packages/b/bash.rpm");
            case "alma-dvd":
                return Iso("AlmaLinux-10-1-x86_64-dvd").File(".discinfo", "1763942400\n10.1\nx86_64\n")
                    .File(".treeinfo", "[general]\narch = x86_64\nname = AlmaLinux 10.1\nvariant = BaseOS\nversion = 10.1\n[release]\nname = AlmaLinux\nversion = 10.1\n").Files("images/install.img", "BaseOS/Packages/bash.rpm", "AppStream/Packages/x.rpm");
            case "rhel-boot":
                return Iso("RHEL-10-1-BaseOS-aarch64").File(".discinfo", "1759276800\nRed Hat Enterprise Linux 10.1\naarch64\n").Files("images/install.img");
            case "fedora-live":
                return Iso("Fedora-WS-Live-43").File("LiveOS/squashfs.img", TestSquashFs.Write(NewSystem("fedora", "Fedora Linux 43 (Workstation Edition)", "43", null, [], "VARIANT_ID=workstation\n").File("/usr/bin/liveinst")));
            case "suse-15":
                return Iso("openSUSE-Leap-15.6-DVD-x86_64710").File("media.1/media", "openSUSE - openSUSE-Leap-15.6-x86_64-Build710.3-Media\nopenSUSE-Leap-15.6-DVD-x86_64-Build710.3-Media\n1\n")
                    .Files("boot/x86_64/loader/linux", "boot/x86_64/root", "noarch/a.rpm").File("boot/x86_64/loader/isolinux.cfg", "label linux\n");
            case "suse-tumbleweed-net":
                return Iso("openSUSE-Tumbleweed-NET-x86_64").File("media.1/media", "openSUSE - openSUSE-Tumbleweed-NET-x86_64-Snapshot20261220-Media\nopenSUSE-Tumbleweed-NET-x86_64-Snapshot20261220-Media\n").Files("boot/x86_64/loader/linux", "boot/x86_64/root");
            case "suse-agama":
                return Iso("Leap-16.0-offline-x86_64").File("LiveOS/squashfs.img", TestSquashFs.Write(NewSystem("opensuse-leap", "openSUSE Leap 16.0", "16.0", null, [], "ID_LIKE=\"suse opensuse\"\n").File("/usr/bin/agama")))
                    .Files("boot/x86_64/loader/linux", "install/repodata/repomd.xml");
            case "suse-live":
                return Iso("openSUSE_Tumbleweed_KDE_Live").File("LiveOS/squashfs.img", TestSquashFs.Write(NewSystem("opensuse-tumbleweed", "openSUSE Tumbleweed", "20261220", null, [], "ID_LIKE=\"opensuse suse\"\n"))).Files("boot/x86_64/loader/linux");
            case "arch":
                return Iso("ARCH_202612").File("arch/x86_64/airootfs.sfs", TestSquashFs.Write(NewSystem("arch", "Arch Linux", null, null, []))).File("arch/version", "2026.12.01\n").File("arch/pkglist.x86_64.txt", "archinstall 3.0\n")
                    .File("loader/entries/01-archiso-linux.conf", "title Arch\n").File("boot/syslinux/archiso_sys-linux.cfg", "LABEL arch\n").File("boot/syslinux/syslinux.cfg", "x\n");
            case "endeavour":
                return Iso("EOS_202611").File("arch/x86_64/airootfs.sfs", TestSquashFs.Write(NewSystem("endeavouros", "EndeavourOS", null, null, [], "ID_LIKE=arch\n"))).File("arch/version", "2026.11.24\n").File("arch/pkglist.x86_64.txt", "calamares 3.3\n");
            default:
                throw new ArgumentException(name);
        }
    }

    private sealed class Progress(Action<double> add) : IProgress<double>
    {
        public void Report(double value) => add(value);
    }
}
