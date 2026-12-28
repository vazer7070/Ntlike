using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Media;

/// <summary>Plans des supports live : systèmes ouverts, contenu du support, étapes.</summary>
public sealed class LiveMediaTests
{
    private const string Server = "ubuntu-server-minimal.ubuntu-server";

    [Fact]
    public void Only_the_changed_system_gets_a_layer()
    {
        var plan = Plan(LinuxSamples.UbuntuServer(), l =>
        {
            l.Image.Variants.Add("ubuntu-server");
            l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" });
        });

        Assert.Equal(["linux-open", "linux-mount", "files", "build-identity", "linux-pack", "linux-media", "linux-iso", "linux-check", "linux-close"], Names(plan));
        var pack = Script(plan, "linux-pack");
        Assert.Contains("ntl_pack_layer sys-ubuntu-server same", pack);
        Assert.Contains($"ntl_casper_place sys-ubuntu-server \"$SOURCE\" 'casper/{Server}' 'casper/{Server}.ntlike'", pack);
        var media = Script(plan, "linux-media");
        Assert.Contains($"path: {Server}.ntlike.squashfs", media);
        Assert.Contains("size: ntl-size:sys-ubuntu-server\n", media);
        Assert.Contains("path: ubuntu-server-minimal.squashfs\n", media);
        Assert.Contains("size: 2447507456\n", media);
        Assert.Contains("ntl_casper_sizes 'casper'", media);
    }

    /// <summary>L'ISO est construite sous un nom provisoire : sans l'étape qui la contrôle, elle n'est jamais livrée.</summary>
    [Fact]
    public void Every_iso_built_is_delivered()
    {
        LinuxImageInfo[] images =
        [
            LinuxSamples.UbuntuServer(), LinuxSamples.UbuntuDesktop(), LinuxSamples.UbuntuLegacy(), LinuxSamples.DebianInstaller(), LinuxSamples.Mint(),
            LinuxSamples.AlmaLinux(), LinuxSamples.FedoraLive(), LinuxSamples.Leap15(), LinuxSamples.Leap16(), LinuxSamples.Arch(),
        ];
        foreach (var image in images)
        {
            var plan = Plan(image, l => l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" }));
            var calls = plan.Steps.SelectMany(s => s.Actions).OfType<LinuxScriptAction>().SelectMany(a => a.Script.Body.Split('\n')).Select(l => l.Split(' ')[0]).Where(l => l is "ntl_build_iso" or "ntl_deliver_iso");
            Assert.True(calls.ToList() is ["ntl_build_iso", "ntl_deliver_iso"], image.Name);
        }
    }

    [Fact]
    public void Nothing_asked_changes_nothing()
    {
        var plan = Plan(LinuxSamples.UbuntuServer(), _ => { });

        Assert.Equal(["linux-open", "linux-iso", "linux-check", "linux-close"], Names(plan));
    }

    [Fact]
    public void The_space_asked_follows_the_work()
    {
        Assert.Equal(1L << 28, Space(_ => { }));
        Assert.Equal(2L << 30, Space(l => l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" }), "ubuntu-server"));
        Assert.Null(Space(l => l.Output.Archive.Enabled = true));

        static long? Space(Action<LinuxOptions> edit, string? variant = null) => Plan(LinuxSamples.UbuntuServer(), l =>
        {
            if (variant is not null)
            {
                l.Image.Variants.Add(variant);
            }

            edit(l);
        }).Steps[0].Actions.OfType<OpenLinuxSessionAction>().Single().Space;
    }

    [Fact]
    public void Other_systems_leave_with_their_layers()
    {
        var plan = Plan(LinuxSamples.UbuntuServer(), l =>
        {
            l.Image.Variants.Add("ubuntu-server-minimal");
            l.Image.RemoveOthers = true;
        });

        // La session live emploie encore la couche du système retiré.
        var media = Script(plan, "linux-media");
        Assert.DoesNotContain("id: ubuntu-server\n", media);
        Assert.Contains("default: true", media);
        Assert.DoesNotContain("/casper/ubuntu-server-minimal.ubuntu-server.squashfs", media);
    }

    [Fact]
    public void The_added_kernel_is_the_one_the_installer_asks_for()
    {
        const string Kernel = "kernel:\n  default: linux-generic\n";
        var sample = LinuxSamples.UbuntuServer();
        var image = sample with { Texts = new Dictionary<string, string> { ["casper/install-sources.yaml"] = Kernel + "sources:\n" + sample.Texts["casper/install-sources.yaml"].ReplaceLineEndings("\n") } };
        var plan = Plan(image, l =>
        {
            l.Image.Variants.Add("ubuntu-server");
            l.Kernel.Install.Add("linux-virtual");
        });

        Assert.Contains("kernel:\n  default: linux-virtual\n", Script(plan, "linux-media"));
        Assert.Single(plan.Issues, i => i.Code == "NTL-LMED-005");

        plan = Plan(image, l => l.Kernel.Install.Add("linux-virtual"));
        Assert.DoesNotContain(plan.Issues, i => i.Code == "NTL-LMED-005");
    }

    /// <summary>Avant Ubuntu 26.04, le catalogue ne nomme pas le noyau : sans réponses, l'installeur poserait le sien et effacerait celui du preset.</summary>
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void The_live_session_names_the_kernel_when_nobody_else_does(bool isWritten, bool keepsManual, bool isNamed)
    {
        var server = LinuxSamples.UbuntuServer();
        const string Catalogue = "casper/install-sources.yaml";
        var before = server with { Texts = new Dictionary<string, string>(server.Texts) { [Catalogue] = server.Texts[Catalogue].Replace("kernel:", "ancien:", StringComparison.Ordinal) } };
        foreach (var image in new[] { before, Desktop() })
        {
            var plan = Plan(image, l =>
            {
                l.Kernel.Install.Add("linux-virtual");
                l.Install.Enabled = isWritten;
                l.Install.KeepManual = keepsManual;
                l.Identity.Accounts.Add(new() { Name = "paul", Password = SecretValue.FromPlain("x"), Administrator = true });
            });

            var texts = plan.Steps.SelectMany(s => s.Actions).OfType<LinuxScriptAction>().Select(a => a.Script.Text()).ToList();
            Assert.Equal(isNamed, texts.Exists(t => t.Contains("ntl_media_kernel 'linux-virtual'", StringComparison.Ordinal)));
            Assert.Equal(isNamed, texts.Exists(t => t.Contains($"casper/{image.LiveLayers[^1]}.ntlike'", StringComparison.Ordinal)));
        }

        // Depuis, le catalogue le dit.
        Assert.DoesNotContain(Plan(server, l => l.Kernel.Install.Add("linux-virtual")).Steps, s => s.Actions.OfType<LinuxScriptAction>().Any(a => a.Script.Text().Contains("ntl_media_kernel '", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_single_language_becomes_the_system()
    {
        var plan = Plan(Desktop(), l =>
        {
            l.Image.Variants.Add("ubuntu-desktop-minimal");
            l.Image.Languages.Add("fr");
            l.Image.RemoveOthers = true;
            l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" });
        });

        var media = Script(plan, "linux-media");
        Assert.Contains("path: minimal.fr.ntlike.squashfs\n", media);
        Assert.Contains("type: fsimage-layered\n", media);
        Assert.DoesNotContain("preinstalled_langs", media);
        Assert.DoesNotContain("variations", media);
        Assert.Contains("/casper/minimal.en.squashfs\n", media);
        Assert.Contains("/casper/minimal.standard.fr.squashfs\n", media);
        Assert.DoesNotContain("/casper/minimal.fr.squashfs\n", media);
        Assert.DoesNotContain("/casper/minimal.standard.squashfs\n", media);
        Assert.Contains(plan.Issues, i => i.Code == "NTL-LMED-001");
    }

    [Fact]
    public void Several_languages_are_rebuilt_in_place()
    {
        var plan = Plan(Desktop(), l =>
        {
            l.Image.Variants.Add("ubuntu-desktop-minimal");
            l.Image.Languages.AddRange(["en", "fr"]);
            l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" });
        });

        Assert.Equal(2, plan.Steps.Count(s => Name(s) == "linux-mount" && Text(s).Contains("ntl_open_layers --into ", StringComparison.Ordinal)));
        Assert.Contains(plan.Steps, s => Text(s).Contains("'casper/minimal.fr' 'casper/minimal.fr'", StringComparison.Ordinal));
        var media = Script(plan, "linux-media");
        Assert.Contains("path: minimal.squashfs\n", media);
        Assert.Contains("size: ntl-size:sys-ubuntu-desktop-minimal-en,sys-ubuntu-desktop-minimal-fr\n", media);
    }

    /// <summary>Le catalogue note « '' » la couche « no-languages », que l'installeur prend pour toute langue absente de sa liste.</summary>
    [Theory]
    [InlineData(false, "fr", "no-languages")]
    [InlineData(true, "fr", "no-languages")]
    [InlineData(false)]
    public void Other_languages_keep_their_layer(bool isChanged, params string[] languages)
    {
        var plan = Plan(AllLanguages(), l =>
        {
            l.Image.Variants.Add("ubuntu-desktop-minimal");
            l.Image.Languages.AddRange(languages);
            l.Image.RemoveOthers = true;
            if (isChanged)
            {
                l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" });
            }
        });

        var media = Script(plan, "linux-media").Replace("'\\''", "'", StringComparison.Ordinal);
        Assert.Contains(languages.Length > 0 ? "  preinstalled_langs:\n  - fr\n  - ''\n" : "  preinstalled_langs:\n  - en\n  - fr\n  - ''\n", media);
        Assert.DoesNotContain("/casper/minimal.no-languages.squashfs", media);
        Assert.Equal(languages.Length > 0, media.Contains("/casper/minimal.en.squashfs\n", StringComparison.Ordinal));
        Assert.Equal(isChanged, plan.Steps.Any(s => Text(s).Contains("'casper/minimal.no-languages' 'casper/minimal.no-languages'", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_live_session_starts_from_its_own_layer()
    {
        var plan = Plan(LinuxSamples.UbuntuServer(), l =>
        {
            l.Image.Variants.Add(LinuxTargets.None);
            l.Image.ModifyLive = true;
            l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" });
        });

        Assert.Contains("live-seed", Names(plan));
        Assert.Contains($"layerfs-path={Server}.installer.generic.ntlike.squashfs", Script(plan, "linux-media"));
        Assert.DoesNotContain("install-sources.yaml", Script(plan, "linux-media"));
    }

    [Fact]
    public void Single_images_are_packed_again()
    {
        var image = Single(LinuxImageKind.Casper, "casper");
        var plan = Plan(image, l => l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" }));

        Assert.Contains("ntl_pack_root sys-system same\nntl_casper_place sys-system \"$SOURCE\" 'casper/filesystem' 'casper/filesystem' --full", Script(plan, "linux-pack"));
        Assert.Contains("/casper/filesystem.squashfs.gpg\n", Script(plan, "linux-media"));

        plan = Plan(Single(LinuxImageKind.DebianLive, "live"), l => l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" }));
        Assert.Contains("ntl_casper_place sys-system \"$SOURCE\" 'live/filesystem' 'live/filesystem' --full", Script(plan, "linux-pack"));
    }

    [Theory]
    [InlineData("/pool/restricted")]
    [InlineData("/*nvidia*")]
    [InlineData("dists")]
    public void Changed_repositories_are_signed_again(string pattern)
    {
        var plan = Plan(LinuxSamples.UbuntuServer(), l => l.Media.Remove.Add(pattern));

        Assert.Equal(["linux-open", "linux-pool-key"], Names(plan).Take(2));
        Assert.Contains("ntl_pool_build \"$SOURCE\"\nntl_pool_check ", Script(plan, "linux-media"));

        // Les deux systèmes reçoivent la clé, même sans modification.
        Assert.Equal(2, Names(plan).Count(n => n == "linux-pack"));
    }

    [Theory]
    [InlineData("/casper/a")]
    [InlineData("!/pool/main")]
    [InlineData("/doc*")]
    public void Other_removals_leave_the_repository_alone(string pattern) =>
        Assert.DoesNotContain("linux-pool-key", Names(Plan(LinuxSamples.UbuntuServer(), l => l.Media.Remove.Add(pattern))));

    [Theory]
    [InlineData("/travail/pool", "/", true)]
    [InlineData("/travail/pool", "/pool", true)]
    [InlineData("/travail/main", "/./pool/", true)]
    [InlineData("/travail/main", "/pool/main", true)]
    [InlineData("/travail/pool", "/outils/", false)]
    [InlineData("/travail/pool", "/pool2", false)]
    public void Copied_packages_join_the_repository(string source, string path, bool isIndexed) =>
        Assert.Equal(isIndexed, Names(Plan(LinuxSamples.UbuntuServer(), l => l.Media.Copy.Add(new() { Source = source, Path = path }))).Contains("linux-pool-key"));

    [Fact]
    public void Missing_files_are_found_before_the_build()
    {
        var plan = PlanWith(LinuxSamples.UbuntuServer(), "/images/x.iso", l =>
        {
            l.Media.Copy.AddRange([new() { Source = "/f/a.txt", Path = "/" }, new() { Source = "/f/absent.txt", Path = "/" }]);
            l.Media.InitrdFiles.Add(new() { Source = "/f/fw.bin", Path = "/lib/firmware/" });
            l.Media.Packages.AddRange(["tree", "/f/outil.deb", "/paquets"]);
            l.Media.Whitelabel = "/f/w.yaml";
        });

        Assert.Equal(
            [
                ("linux.media.copy[1].source", "Introuvable : /f/absent.txt"),
                ("linux.media.initrdFiles[0].source", "Introuvable : /f/fw.bin"),
                ("linux.media.packages[1]", "Introuvable : /f/outil.deb"),
                ("linux.media.whitelabel", "Introuvable : /f/w.yaml"),
            ],
            plan.Issues.Where(i => i is { Code: "NTL-LMED-006", Severity: IssueSeverity.Error }).Select(i => (i.Path!, i.Message)));

        // Sans ISO, rien de tout cela ne sert.
        plan = PlanWith(LinuxSamples.UbuntuServer(), "/images/x.iso", l =>
        {
            l.Media.Copy.Add(new() { Source = "/f/absent.txt", Path = "/" });
            l.Output.Iso.Enabled = false;
        });
        Assert.DoesNotContain(plan.Issues, i => i.Code == "NTL-LMED-006");
    }

    [Fact]
    public void A_file_copied_to_the_name_of_a_folder_goes_inside()
    {
        var plan = PlanWith(LinuxSamples.UbuntuServer() with { Folders = ["casper", "pool", "pool/main"] }, "/images/x.iso", l => l.Media.Copy.AddRange(
        [
            new() { Source = "/f/a.txt", Path = "/casper" },
            new() { Source = "/paquets", Path = "/pool/main" },
            new() { Source = "/paquets", Path = "/outils" },
            new() { Source = "/f/a.txt", Path = "/outils" },
            new() { Source = "/f/a.txt", Path = "/b" },
        ]));

        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
        var lines = plan.Steps.Single(s => Name(s) == "linux-media").Actions.OfType<LinuxScriptAction>().Single().Lines;
        Assert.Equal(["/casper/a.txt", "/pool/main", "/outils", "/outils/a.txt", "/b"], lines.SkipWhile(l => l != "/casper/a.txt").Take(5));
    }

    [Theory]
    [InlineData("/images/x.iso", "/images/x.iso", true)]
    [InlineData("/images/x.iso", "/images//x.iso", true)]
    [InlineData("/images/x.iso", "/images/X.iso", false)]
    [InlineData("/images/x.iso", "/images/t/../x.iso", true)]
    [InlineData("/images/./x.iso", "/images/x.iso", true)]
    [InlineData("/images/x.iso", "/images/x.iso.", false)]
    [InlineData(@"C:\Images\x.iso", @"\\?\C:\Images\t\..\x.iso", true)]
    [InlineData(@"C:\Images\x.iso", "c:/images/X.ISO", true)]
    [InlineData(@"\\serveur\images\x.iso", @"\\SERVEUR\images\x.iso", true)]
    [InlineData("/travail/Output/Essai.iso", null, true)]
    [InlineData("/images/x.iso", null, false)]
    public void The_source_is_never_the_result(string source, string? output, bool isRefused)
    {
        var plan = PlanWith(LinuxSamples.UbuntuServer(), source, l => l.Output.Iso.Path = output);

        Assert.Equal(isRefused, plan.Issues.Any(i => i is { Code: "NTL-ISO-006", Severity: IssueSeverity.Error, Path: "linux.output.iso.path" }));
        Assert.Equal(isRefused, plan.HasErrors);
    }

    [Fact]
    public void The_iso_asked_for_one_build_never_replaces_the_source()
    {
        var request = new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = LinuxSamples.UbuntuServer(), IsoOutputPath = "/images/x.iso" };
        Assert.Contains(new PlanBuilder().Build(new Preset { System = PresetSystem.Linux }, request).Issues, i => i is { Code: "NTL-ISO-006", Severity: IssueSeverity.Error });
    }

    [Fact]
    public void A_packed_root_never_replaces_its_source()
    {
        var root = Single(LinuxImageKind.RootFileSystem, "x");
        Assert.Contains(PlanWith(root, "/travail/Output/Essai.squashfs", _ => { }).Issues, i => i is { Code: "NTL-ISO-006", Severity: IssueSeverity.Error });
        Assert.False(PlanWith(root, "/images/system.squashfs", _ => { }).HasErrors);
    }

    /// <summary>Plan dont les fichiers de l'ordinateur sont connus.</summary>
    private static BuildPlan PlanWith(LinuxImageInfo image, string source, Action<LinuxOptions> change)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        change(preset.Linux);
        var inputs = new InMemoryPlanInputs().AddText("/f/a.txt", "a").AddText("/paquets/a.deb", "a");
        return new PlanBuilder(inputs: inputs).Build(preset, new BuildRequest { SourcePath = source, WorkspaceRoot = "/travail", LinuxImage = image });
    }

    [Fact]
    public void Media_options_reach_the_media()
    {
        var plan = Plan(LinuxSamples.UbuntuServer(), l =>
        {
            l.Media.StartCommands.Add("touch /run/essai");
            l.Media.InitrdFiles.Add(new() { Source = @"C:\a\essai.conf", Path = "/etc/essai.conf" });
            l.Media.Copy.Add(new() { Source = @"C:\a\notice.pdf", Path = "/doc/" });
            l.Media.Remove.Add("!/doc/a");
        });

        Assert.Contains("ntl_initrd_files \"$SOURCE\" '/casper/initrd' initrd-1 'essai.conf' '/etc/essai.conf'", Script(plan, "linux-initrd-files"));
        var media = Script(plan, "linux-media");
        Assert.Contains("initrd\t/casper/initrd /ntlike/initrd.img", media);
        Assert.Contains("layerfs-path=ubuntu-server-minimal.ubuntu-server.installer.generic.ntlike.squashfs", media);
        Assert.Contains("ntl_media_start", Script(plan, "live-start"));
        Assert.Contains("touch /run/essai", media);
        Assert.Contains("'/doc/notice.pdf'", media);
        Assert.Contains("!/doc/a\n", media);
    }

    [Fact]
    public void Live_commands_of_a_single_image_open_its_system()
    {
        var plan = Plan(Single(LinuxImageKind.Casper, "casper"), l => l.Media.StartCommands.Add("touch /run/essai"));

        Assert.Contains("ntl_media_start", Script(plan, "live-start"));
        Assert.Contains("ntl_pack_root", Script(plan, "linux-pack"));
        Assert.Contains("ntlike/live-start.sh", Script(plan, "linux-media"));
    }

    [Fact]
    public void Compaction_follows_the_kept_systems()
    {
        var plan = Plan(LinuxSamples.UbuntuServer(), l =>
        {
            l.Image.Variants.Add("ubuntu-server");
            l.Image.RemoveOthers = true;
            l.Output.Compact = true;
            l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" });
        });

        Assert.Equal(2, Names(plan).Count(n => n == "linux-compact"));
        Assert.Contains(plan.Steps, s => Text(s).Contains($" -- '1335300096:156299264:squashfs:casper/{Server}.squashfs' '@casper/{Server}.ntlike.squashfs'", StringComparison.Ordinal));

        // Un système gardé tel quel montre tout le contenu de sa couche.
        plan = Plan(LinuxSamples.UbuntuServer(), l =>
        {
            l.Image.Variants.Add("ubuntu-server");
            l.Output.Compact = true;
            l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" });
        });
        Assert.Equal(1, Names(plan).Count(n => n == "linux-compact"));
    }

    [Fact]
    public void Identifiers_of_an_image_never_reach_the_shell_unquoted()
    {
        var sample = LinuxSamples.UbuntuServer();
        var image = sample with
        {
            Variants = [sample.Variants[1] with { Id = "a; rm -rf $(x)" }],
            Texts = new Dictionary<string, string> { ["casper/install-sources.yaml"] = sample.Texts["casper/install-sources.yaml"].Replace("id: ubuntu-server\n", "id: a; rm -rf $(x)\n", StringComparison.Ordinal) },
        };
        var plan = Plan(image, l => l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" }));

        Assert.StartsWith("ntl_open_layers sys-a--rm--rf---x \"$SOURCE\" ", Script(plan, "linux-mount"));
    }

    /// <summary>Bureau dont une couche sert aux langues qui n'ont pas la leur.</summary>
    private static LinuxImageInfo AllLanguages()
    {
        var desktop = Desktop();
        const string Catalogue = "casper/install-sources.yaml";
        return desktop with
        {
            Layers = [.. desktop.Layers, new LinuxLayer("minimal.no-languages", 4096, 4096) { Path = "casper/minimal.no-languages.squashfs" }],
            Variants = [desktop.Variants[0] with { Languages = new Dictionary<string, string>(desktop.Variants[0].Languages) { ["no-languages"] = "minimal.no-languages" } }, desktop.Variants[1]],
            Texts = new Dictionary<string, string>(desktop.Texts) { [Catalogue] = desktop.Texts[Catalogue].Replace("  - fr\n  size: 48", "  - fr\n  - ''\n  size: 48", StringComparison.Ordinal) },
        };
    }

    private static LinuxImageInfo Desktop()
    {
        var sample = LinuxSamples.UbuntuDesktop();
        return sample with
        {
            Texts = new Dictionary<string, string>(sample.Texts)
            {
                ["casper/install-sources.yaml"] = """
                    - default: true
                      id: ubuntu-desktop-minimal
                      path: minimal.squashfs
                      preinstalled_langs:
                      - en
                      - fr
                      size: 4826120192
                      type: fsimage
                      variations:
                        enhanced-secureboot:
                          path: minimal.secure.squashfs
                    - id: ubuntu-desktop
                      path: minimal.standard.squashfs
                      preinstalled_langs:
                      - en
                      - fr
                      size: 6521954304
                      type: fsimage-layered

                    """.ReplaceLineEndings("\n"),
            },
        };
    }

    private static LinuxImageInfo Single(LinuxImageKind kind, string folder) => new()
    {
        Kind = kind,
        Family = LinuxFamily.Debian,
        Layers = [new LinuxLayer("filesystem", 2048, 4096) { Path = folder + "/filesystem.squashfs" }],
        LiveLayers = ["filesystem"],
    };

    private static BuildPlan Plan(LinuxImageInfo image, Action<LinuxOptions> change)
    {
        var plan = LinuxStepTrial.Plan(change, image with { Texts = image.Texts.ToDictionary(t => t.Key, t => t.Value.ReplaceLineEndings("\n")) });
        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
        return plan;
    }

    private static string Name(PlanStep step) => step.Id.Split(':')[1];

    private static IEnumerable<string> Names(BuildPlan plan) => plan.Steps.Select(Name);

    private static string Script(BuildPlan plan, string name) => Text(plan.Steps.First(s => Name(s) == name));

    private static string Text(PlanStep step) => string.Join('\n', step.Actions.OfType<LinuxScriptAction>().Select(a => a.Script.Body));
}
