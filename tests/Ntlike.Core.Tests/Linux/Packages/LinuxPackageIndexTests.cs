using System.IO.Compression;
using System.Text;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Packages;

/// <summary>Paquets que proposent les dépôts d'une image : recherche, noms inconnus, lecture et listes gardées.</summary>
public sealed class LinuxPackageIndexTests : IDisposable
{
    private const string List = "#ntlike 1 2026-12-24T03:44:36Z\n=mail-transport-agent\nlibreoffice-writer\t4:26.2.7\teditors\t37421056\toffice suite -- word processor\n"
        + "word\t1\tuniverse/text\t0\ttraitement\nswordfish\t2\tgames\t10\tjeu\nhtop\t3.4\tutils\t2048\tinteractive processes viewer\n";

    private readonly string _directory = Directory.CreateTempSubdirectory("ntlike-paquets-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_list_is_read_whole()
    {
        var index = Index();

        Assert.Equal(["htop", "libreoffice-writer", "swordfish", "word"], index.Packages.Select(p => p.Name));
        Assert.Equal(new LinuxAvailablePackage("htop", "3.4", "utils", 2048, "interactive processes viewer"), index.Find("htop"));
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 3, 44, 36, TimeSpan.Zero), index.Date);
    }

    [Theory]
    [InlineData("word", "word,swordfish,libreoffice-writer")]
    [InlineData("WORD office", "libreoffice-writer")]
    [InlineData("  ", "htop,libreoffice-writer,swordfish,word")]
    [InlineData("rien", "")]
    public void Names_come_before_summaries(string text, string expected) => Assert.Equal(expected, string.Join(',', Index().Search(text).Select(p => p.Name)));

    [Theory]
    [InlineData("htop", true)]
    [InlineData("mail-transport-agent", true)]
    [InlineData("htop=3.4", true)]
    [InlineData("htop:i386", true)]
    [InlineData("htop/stable-backports", true)]
    [InlineData("htop-3.4-1.fc44", true)]
    [InlineData("htop.x86_64", true)]
    [InlineData("universe/htop", true)]
    [InlineData("@core", true)]
    [InlineData("pattern:base", true)]
    [InlineData("ubuntu-desktop^", true)]
    [InlineData("php*", true)]
    [InlineData("/srv/x.deb", true)]
    [InlineData("libreofice-writer", false)]
    [InlineData("htop-doc", false)]
    [InlineData("rien=1.0", false)]
    public void Only_a_name_can_be_unknown(string line, bool isKnown) => Assert.Equal(isKnown, Index().Knows(line));

    [Fact]
    public void The_packages_of_a_media_say_nothing_of_the_others() => Assert.True(new LinuxPackageIndex([]) { IsPartial = true }.Knows("rien"));

    [Theory]
    [InlineData("libreofice-writer", "libreoffice-writer")]
    [InlineData("htpo", "htop")]
    [InlineData("wrod", "word")]
    [InlineData("tout-autre-chose", "")]
    public void The_nearest_names_are_given(string name, string expected) => Assert.Equal(expected, string.Join(',', Index().Nearest(name)));

    [Theory]
    [InlineData("autre chose\n")]
    [InlineData("")]
    public void Something_else_is_refused(string text) => Assert.Throws<InvalidDataException>(() => LinuxPackageIndex.Read(new MemoryStream(Zip(text))));

    [Fact]
    public void A_list_belongs_to_an_image_and_its_repositories()
    {
        var store = new LinuxPackageIndexStore(Path.Combine(_directory, "listes"));
        var image = LinuxSamples.UbuntuServer();
        var preset = Preset();
        Assert.Null(store.Find(image, preset));

        var file = Path.Combine(_directory, "lue");
        File.WriteAllBytes(file, Zip(List));
        store.Add(LinuxPackageIndexStore.Key(image, preset.Linux.Repositories), file);

        Assert.NotNull(store.Find(image, preset));
        Assert.False(File.Exists(file));
        Assert.Null(store.Find(LinuxSamples.UbuntuServer() with { Version = "28.04" }, preset));
        preset.Linux.Packages.Install.Add("htop");
        Assert.NotNull(store.Find(image, preset));
        preset.Linux.Repositories.Components.Add("universe");
        Assert.Null(store.Find(image, preset));
    }

    [Fact]
    public void A_damaged_list_is_forgotten()
    {
        var store = new LinuxPackageIndexStore(Path.Combine(_directory, "listes"));
        Directory.CreateDirectory(store.Folder);
        File.WriteAllText(store.PathOf("x"), "abîmé");

        Assert.Null(store.Find("x"));
    }

    /// <summary>L'image s'ouvre, ses dépôts se règlent, puis la liste est lue ; ni paquet, ni nouvelle image.</summary>
    [Fact]
    public async Task The_repositories_are_read_as_the_preset_changes_them()
    {
        var host = new RecordingHost();
        var preset = Preset();
        preset.Linux.Repositories.Mirror = "https://miroir.example/ubuntu";
        preset.Linux.Packages.Remove.Add("htop");
        var reader = new LinuxPackageIndexReader(host, new LinuxPackageIndexStore(Path.Combine(_directory, "listes")));
        var request = Request(preset, LinuxSamples.UbuntuServer());
        var (lines, warnings) = (new List<string>(), new List<string>());

        var index = await reader.ReadAsync(request, new SecretResolver([]), lines.Add, warnings.Add);

        Assert.Equal(4, index.Packages.Count);
        Assert.Equal(["repositories-mirror", "packages-index", "packages-list"], host.Scripts.TakeLast(3).Select(s => s.TrimStart("0123456789-".ToCharArray())));
        Assert.DoesNotContain(host.Scripts, s => s.Contains("remove", StringComparison.Ordinal) || s.Contains("pack-", StringComparison.Ordinal));
        Assert.NotEmpty(lines);
        Assert.All(warnings, w => Assert.Equal("Dépôt lent.", w));
        Assert.NotNull(reader.Store.Find(request.Image, preset));
        Assert.Single(Directory.GetFiles(reader.Store.Folder));
    }

    [Fact]
    public async Task An_image_without_system_gives_the_packages_of_its_media()
    {
        var host = new RecordingHost();
        var reader = new LinuxPackageIndexReader(host, new LinuxPackageIndexStore(Path.Combine(_directory, "listes")));

        var index = await reader.ReadAsync(Request(Preset(), LinuxSamples.DebianInstaller()), new SecretResolver([]));

        Assert.True(index.IsPartial);
        Assert.Equal(["packages-list"], host.Scripts);
    }

    [Fact]
    public async Task Unreadable_repositories_say_why()
    {
        var reader = new LinuxPackageIndexReader(new RecordingHost { Failing = "packages-index" }, new LinuxPackageIndexStore(Path.Combine(_directory, "listes")));

        var failure = await Assert.ThrowsAsync<LinuxHostException>(() =>
            reader.ReadAsync(Request(Preset(), LinuxSamples.UbuntuServer()), new SecretResolver([])));

        Assert.Equal("Dépôts non lus : ligne (code 7)", failure.Message);
        Assert.Empty(Directory.GetFiles(reader.Store.Folder));
    }

    [Fact]
    public void Deb_packages_are_listed_with_what_they_provide()
    {
        const string dump = """
            Package: exim4
            Architecture: all
            Version: 4.99
            Section: mail
            Installed-Size: 12
            Provides: mail-transport-agent, eximon (= 4.99)
            Description-en: courrier	simple
             suite

            Package: exim4
            Architecture: i386
            Version: 4.99

            """;
        if (LinuxStepTrial.IsAvailable)
        {
            Assert.Equal(
                "exim4\t4.99\tmail\t12288\tcourrier simple\n=mail-transport-agent\n=eximon",
                LinuxStepTrial.Functions(string.Empty, $"ntl_list_debian amd64 <<'E'\n{dump.ReplaceLineEndings("\n")}\nE").Trim());
        }
    }

    [Fact]
    public void Arch_packages_are_listed_with_their_groups()
    {
        const string text = """
            Repository      : extra
            Name            : vim
            Version         : 9.1-1
            Description     : Vi : amélioré
            Groups          : editors
            Provides        : xxd=9.1  libvim.so=1-64
            Installed Size  : 1.50 MiB

            """;
        if (LinuxStepTrial.IsAvailable)
        {
            Assert.Equal("=editors\n=xxd\nvim\t9.1-1\textra\t1572864\tVi : amélioré", LinuxStepTrial.Functions(string.Empty, $"ntl_list_arch <<'E'\n{text.ReplaceLineEndings("\n")}\nE").Trim());
        }
    }

    /// <summary>Un nom obligatoire arrête la construction ; tous sont dits à la fois.</summary>
    [Fact]
    public void Every_unknown_name_is_told_at_once()
    {
        const string tools = """
            NTL_FAMILY=debian
            ntl_packages_refresh() { :; }
            dpkg() { echo amd64; }
            apt-cache() { case $1 in pkgnames) echo htop ;; dumpavail) printf 'Package: postfix\nVersion: 1\nProvides: mail-transport-agent\n\n' ;; esac; }

            """;
        if (LinuxStepTrial.IsAvailable)
        {
            Assert.Equal(
                "##ntlike warning Introuvables dans les dépôts : absent\nIntrouvables dans les dépôts : libreofice=2 zut\ncode 1",
                LinuxStepTrial.Functions(tools, "(ntl_packages_verify package htop package libreofice=2 package mail-transport-agent package 'php*' package bureau^ package zut optional absent) 2>&1 || echo \"code $?\"").Trim());
        }
    }

    private static Preset Preset() => new() { Name = "Essai", System = PresetSystem.Linux };

    private static LinuxPackageIndexRequest Request(Preset preset, LinuxImageInfo image) => new(preset, "/images/x.iso", image, new BuildRequest { WorkspaceRoot = "/travail" });

    private static LinuxPackageIndex Index() => LinuxPackageIndex.Read(new MemoryStream(Zip(List)));

    private static byte[] Zip(string text)
    {
        using var file = new MemoryStream();
        using (var zip = new GZipStream(file, CompressionLevel.Fastest))
        {
            zip.Write(Encoding.UTF8.GetBytes(text));
        }

        return file.ToArray();
    }

    /// <summary>Système qui retient les étapes et rend la liste demandée.</summary>
    private sealed class RecordingHost : ILinuxHost, ILinuxSession
    {
        public string? Failing { get; init; }

        public List<string> Scripts { get; } = [];

        public string Name => "Essai";

        public string? Problem => null;

        public string ScriptCommand(string path) => path;

        public Task<ILinuxSession> OpenAsync(CancellationToken cancellationToken = default) => Task.FromResult<ILinuxSession>(this);

        public Task<int> RunAsync(LinuxScript script, Action<string> output, CancellationToken cancellationToken = default)
        {
            Scripts.Add(script.Name);
            output("ligne");
            output("##ntlike warning Dépôt lent.");
            output("##ntlike progress 50");
            if (script.HostPaths.TryGetValue("OUTPUT", out var file))
            {
                File.WriteAllBytes(file, Zip(List));
            }

            return Task.FromResult(Failing is not null && script.Name.EndsWith(Failing, StringComparison.Ordinal) ? 7 : 0);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
