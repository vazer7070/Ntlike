using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Media;

/// <summary>Plans des supports de Fedora, de Red Hat, d'openSUSE et d'Arch.</summary>
public sealed class RpmMediaTests
{
    [Fact]
    public void Anaconda_runs_the_steps_after_any_installation()
    {
        var plan = Plan(LinuxSamples.AlmaLinux(), l => l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" }));

        Assert.Equal(["linux-open", "linux-media", "linux-boot", "linux-iso", "linux-check", "linux-close"], Names(plan));
        Assert.Contains("ntl_anaconda_hook \"$SOURCE\"", Script(plan, "linux-boot"));
        Assert.Contains("ntl_treeinfo \"$SOURCE\"", Script(plan, "linux-boot"));
        Assert.EndsWith("ntl_media_sum \"$SOURCE\" \"$OUTPUT.partial\"", Script(plan, "linux-iso"));
    }

    [Fact]
    public void The_content_of_the_iso_is_delivered_alone()
    {
        foreach (var image in new[] { LinuxSamples.AlmaLinux(), LinuxSamples.FedoraLive(), LinuxSamples.Leap15(), LinuxSamples.Leap16(), LinuxSamples.Arch() })
        {
            var plan = Plan(image, l =>
            {
                l.Install.Enabled = true;
                l.Output.Iso.Enabled = false;
                l.Output.Content.Enabled = true;
            });
            Assert.True(Script(plan, "linux-iso").Contains("ntl_media_sum \"$SOURCE\" \"$NTL_SESSION/content.iso.partial\"", StringComparison.Ordinal), image.Name);
            Assert.True(Script(plan, "linux-check").Contains("ntl_content_save \"$NTL_SESSION/content.iso\"", StringComparison.Ordinal), image.Name);
            Assert.Contains("rsync", plan.Steps[0].Actions.OfType<OpenLinuxSessionAction>().Single().Tools);
        }
    }

    [Fact]
    public void Nothing_is_prepared_for_an_iso_nobody_wants()
    {
        foreach (var image in new[] { LinuxSamples.AlmaLinux(), LinuxSamples.Leap16() })
        {
            var plan = Plan(image, l =>
            {
                l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" });
                l.Output.Iso.Enabled = false;
            });
            Assert.Equal(["linux-open", "linux-close"], Names(plan));
        }
    }

    [Fact]
    public void A_new_label_reaches_every_menu()
    {
        var plan = Plan(LinuxSamples.AlmaLinux(), l =>
        {
            l.Install.Enabled = true;
            l.Output.Iso.Label = "Alma maison";
        });
        Assert.Contains("ntl_media_label \"$SOURCE\" 'AlmaLinux-10-1-x86_64-dvd' 'Alma-maison'", Script(plan, "linux-boot"));
        Assert.Contains("inst.ks=hd:LABEL=Alma-maison:/ntlike/auto.ks", Script(plan, "linux-media"));
    }

    [Fact]
    public void Added_packages_are_embedded_with_their_dependencies()
    {
        var plan = Plan(LinuxSamples.AlmaLinux(), l => l.Packages.Install.Add("htop"));
        var script = Script(plan, "linux-pool");
        Assert.Contains("'arch' 'x86_64' 'release' '10' 'platform' 'platform:el10'", script);
        Assert.Contains("'repo' 'baseos mirrorlist https://mirrors.almalinux.org/mirrorlist/$releasever/baseos'", script);
        Assert.Contains("'base' '@core'", script);
        Assert.EndsWith("'package' 'htop'", script.TrimEnd('\n'));
    }

    [Fact]
    public void Packages_of_the_computer_only_need_their_dependencies_on_the_media()
    {
        var plan = Plan(LinuxSamples.AlmaLinux(), l => l.Packages.Files.Add("/paquets/maison-1-1.noarch.rpm"));
        Assert.Contains("'local' 'rpm-1.rpm'", Script(plan, "linux-pool"));
        Assert.DoesNotContain(Plan(LinuxSamples.AlmaLinux(), l =>
        {
            l.Packages.Files.Add("/paquets/maison-1-1.noarch.rpm");
            l.Media.EmbedPackages = false;
        }).Steps, s => Name(s) == "linux-pool");
    }

    [Fact]
    public void A_live_system_is_packed_in_its_own_form()
    {
        var plan = Plan(LinuxSamples.FedoraLive(), l =>
        {
            l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" });
            l.Media.StartCommands.Add("touch /tmp/pret");
        });
        var names = Names(plan).ToList();
        Assert.Contains("ntl_live_pack ", Script(plan, "linux-pack"));
        Assert.Contains("'LiveOS/squashfs.img'", Script(plan, "linux-pack"));
        Assert.True(names.IndexOf("live-start") > names.IndexOf("files") && names.IndexOf("live-labels") > names.IndexOf("live-start"), string.Join(' ', names));
    }

    [Fact]
    public void Arch_steps_run_in_the_installed_system()
    {
        var plan = Plan(LinuxSamples.Arch(), l =>
        {
            l.Install.Enabled = true;
            l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" });
        });
        Assert.DoesNotContain("linux-pack", Names(plan));
        Assert.Contains("ntlike/install.sh", Script(plan, "linux-media"));

        var live = Plan(LinuxSamples.Arch(), l => l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" }));
        Assert.Contains("ntl_live_pack ", Script(live, "linux-pack"));
        Assert.Contains("ntl_archiso_sums \"$SOURCE\" 'arch/x86_64/airootfs.sfs'\nntl_media_list ", Script(live, "linux-boot"));
    }

    [Fact]
    public void Agama_receives_the_steps_even_by_hand()
    {
        var plan = Plan(LinuxSamples.Leap16(), l => l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" }));
        Assert.Contains("inst.script=file:///run/initramfs/live/ntlike/manual.sh", Script(plan, "linux-media"));
        Assert.DoesNotContain(plan.Issues, i => i.Code == "NTL-LMED-007");
    }

    [Fact]
    public void Yast_receives_the_steps_from_its_profile_only()
    {
        void Motd(LinuxOptions l) => l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" });
        Assert.Contains(Plan(LinuxSamples.Leap15(), Motd).Issues, i => i.Code == "NTL-LMED-007");
        var plan = Plan(LinuxSamples.Leap15(), l =>
        {
            Motd(l);
            l.Install.Enabled = true;
        });
        Assert.DoesNotContain(plan.Issues, i => i.Code == "NTL-LMED-007");
        Assert.Contains("autoyast=relurl://ntlike/auto.xml", Script(plan, "linux-media"));
    }

    [Fact]
    public void Systemd_boot_entries_follow_the_preset()
    {
        var image = Normal(LinuxSamples.Arch());
        var entries = LinuxBootMenus.Read(image);
        Assert.Equal(["Arch Linux install medium (x86_64, UEFI)", "Memtest86+", "Arch Linux install medium (x86_64, BIOS)", "Reboot"], entries.Select(e => e.Title));
        Assert.True(entries[0].IsDefault);

        var content = new LinuxMediaContent();
        content.Entries.Add(new LinuxBootEntry("auto", "Installation automatique") { Parameters = ["script=/run/archiso/bootmnt/ntlike/auto.sh"], IsDefault = true });
        content.KernelParameters.Add("console=ttyS0");
        content.Initrds.Add("/ntlike/plus.img");
        var files = LinuxBootMenus.Apply(image, content, new() { MenuTimeout = 5, RemoveEntries = ["Memtest*"] }).ToDictionary(f => f.Path, f => f.Content!);

        Assert.Equal(
            "title Installation automatique\nsort-key 0-00\nlinux /arch/boot/x86_64/vmlinuz-linux\ninitrd /arch/boot/x86_64/initramfs-linux.img\ninitrd /ntlike/plus.img\n"
            + "options archisobasedir=arch archisosearchuuid=2026-12-01-08-00-00-00 console=ttyS0 script=/run/archiso/bootmnt/ntlike/auto.sh\n", files["loader/entries/ntlike-auto.conf"]);
        Assert.Equal("beep on\ndefault ntlike-auto.conf\ntimeout 5\n", files["loader/loader.conf"]);
        Assert.StartsWith("#", files["loader/entries/03-archiso-memtest86+x64.conf"]);
        Assert.Contains("initrd   /arch/boot/x86_64/initramfs-linux.img\ninitrd /ntlike/plus.img\noptions archisobasedir=arch", files["loader/entries/01-archiso-linux.conf"]);
        Assert.Contains("console=ttyS0", files["boot/syslinux/archiso_sys-linux.cfg"]);
    }

    [Theory]
    [InlineData("Fedora 45 maison", "Fedora-45-maison")]
    [InlineData("A_b.c", "A_b.c")]
    public void Labels_keep_what_every_loader_reads(string label, string expected) => Assert.Equal(expected, MediaLabel.Clean(label));

    [Fact]
    public void Old_labels_are_written_as_udev_does() => Assert.Equal("CentOS\\x208", MediaLabel.Escape("CentOS 8"));

    private static LinuxImageInfo Normal(LinuxImageInfo image) => image with { Texts = image.Texts.ToDictionary(t => t.Key, t => t.Value.ReplaceLineEndings("\n")) };

    private static BuildPlan Plan(LinuxImageInfo image, Action<LinuxOptions> change)
    {
        var plan = LinuxStepTrial.Plan(change, Normal(image));
        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
        return plan;
    }

    private static string Name(PlanStep step) => step.Id.Split(':')[1];

    private static IEnumerable<string> Names(BuildPlan plan) => plan.Steps.Select(Name);

    private static string Script(BuildPlan plan, string name) => string.Join('\n', plan.Steps.First(s => Name(s) == name).Actions.OfType<LinuxScriptAction>().Select(a => a.Script.Body));
}
