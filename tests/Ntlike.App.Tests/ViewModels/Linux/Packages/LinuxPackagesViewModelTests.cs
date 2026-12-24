using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Linux.Packages;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Presets;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Linux.Packages;

/// <summary>Page « Paquets » avec un bureau Ubuntu en mémoire.</summary>
public sealed class LinuxPackagesViewModelTests : IDisposable
{
    private readonly TestHost _host = new(s => s.AddSingleton<ILinuxRootReader>(new FakeLinuxRootReader(_ => LinuxRootSamples.UbuntuDesktop(20))));

    private LinuxPackagesViewModel Page => _host.Main.Pages.OfType<LinuxPackagesViewModel>().Single();

    private LinuxOptions Options => _host.Session.Preset.Linux;

    private LinuxPackageOptions Packages => Options.Packages;

    public void Dispose() => _host.Dispose();

    [Fact]
    public void Packages_of_the_image_are_listed_with_their_applications() => UiThread.Run(async () =>
    {
        var page = await OpenAsync();

        Assert.Equal(68, page.Installed.Rows.Count);
        var nautilus = Row("nautilus");
        Assert.Equal(("Fichiers", 5L << 20, false), (nautilus.Description, nautilus.Size, nautilus.IsRemoved));
        Assert.NotNull(Row("bash").Danger);
        Assert.True(page.HasSeveralTargets);
        Assert.StartsWith("68 paquets", page.Installed.Summary);
    });

    [Theory]
    [InlineData(LinuxPackageFilter.Applications, new[] { "libreoffice-writer", "nautilus", "rhythmbox" })]
    [InlineData(LinuxPackageFilter.Languages, new[] { "hunspell-de-de", "hunspell-fr", "language-pack-fr", "language-pack-fr-base", "libreoffice-l10n-fr" })]
    [InlineData(LinuxPackageFilter.Kernels, new[] { "linux-firmware", "linux-generic", "linux-headers-6.8.0-79-generic", "linux-image-6.8.0-79-generic", "linux-modules-6.8.0-79-generic" })]
    public void Filters_show_their_packages(LinuxPackageFilter filter, string[] names) => UiThread.Run(async () =>
    {
        var page = await OpenAsync();
        page.Installed.Filter = filter;
        Assert.Equal(names, page.Installed.Rows.Select(r => r.Name));
    });

    [Fact]
    public void Search_ignores_case_and_accents_and_reads_summaries() => UiThread.Run(async () =>
    {
        var page = await OpenAsync();
        page.Installed.SearchText = "SUDOKU";
        Assert.Equal(["gnome-sudoku"], page.Installed.Rows.Select(r => r.Name));
        page.Installed.SearchText = "fichiérs";
        Assert.Equal(["nautilus"], page.Installed.Rows.Select(r => r.Name));
        page.Installed.SearchText = "zzz";
        Assert.Equal("Aucun paquet", page.Installed.EmptyText);
    });

    [Fact]
    public void Effect_is_shown_before_the_choice_then_applied() => UiThread.Run(async () =>
    {
        var page = await OpenAsync();
        await SelectAsync("libreoffice-common");

        Assert.Contains("avec 5 autres paquets", page.Installed.Preview);
        Assert.Contains("libreoffice-writer", page.Installed.Preview);
        Assert.Empty(Packages.Remove);

        page.Installed.RemoveCommand.Execute(null);
        await page.Completion;

        Assert.Equal(["libreoffice-common"], Packages.Remove);
        Assert.True(_host.Session.IsDirty);
        Assert.Equal(LinuxPackageFate.Dependent, Row("libreoffice-writer").Fate);
        Assert.StartsWith("Avec libreoffice-co", Row("libreoffice-writer").Choice);
        Assert.Equal(LinuxPackageFate.Unused, Row("libboost-locale1.83.0").Fate);
        Assert.StartsWith("6 paquets retirés", page.Installed.Summary);
        Assert.Empty(page.Installed.Preview);
    });

    [Fact]
    public void Any_package_can_leave_with_its_danger_shown() => UiThread.Run(async () =>
    {
        var page = await OpenAsync();
        await SelectAsync("bash");
        Assert.StartsWith("bash : ", page.Installed.Danger);

        Row("bash").IsRemoved = true;
        await page.Completion;
        Assert.Equal(["bash"], Packages.Remove);
        Assert.True(Row("bash").IsRemoved);
    });

    [Fact]
    public void A_package_of_a_group_or_a_pattern_can_stay() => UiThread.Run(async () =>
    {
        var page = await OpenAsync(o =>
        {
            o.Packages.RemoveGroups.Add("games");
            o.Packages.Remove.AddRange(["hunspell-*", "rhythmbox"]);
        });
        Assert.Equal(LinuxPackageFate.Removed, Row("gnome-sudoku").Fate);

        await SelectAsync("gnome-sudoku", "hunspell-fr", "rhythmbox", "librhythmbox-core10");
        page.Installed.RestoreCommand.Execute(null);
        await page.Completion;

        Assert.Equal(["hunspell-*", "!gnome-sudoku", "!hunspell-fr"], Packages.Remove);
        Assert.All(["gnome-sudoku", "hunspell-fr", "rhythmbox", "librhythmbox-core10"], n => Assert.False(Row(n).IsRemoved));
        Assert.True(Row("gnome-mahjongg").IsRemoved);
    });

    [Fact]
    public void A_dependent_can_be_kept_and_a_package_removed_alone() => UiThread.Run(async () =>
    {
        var page = await OpenAsync(o => o.Packages.Remove.Add("cups-client"));
        Assert.Equal(("Avec cups-client", true), (Row("cups").Choice, Row("cups").IsRemoved));

        Row("cups").IsRemoved = false;
        await page.Completion;
        Assert.Equal(["cups"], Packages.Keep);
        Assert.False(Row("cups").IsRemoved);

        await SelectAsync("libc6");
        page.Installed.RemoveAloneCommand.Execute(null);
        await page.Completion;
        Assert.Equal(["libc6"], Packages.RemoveOnly);
        Assert.Equal("Retiré seul", Row("libc6").Choice);
        Assert.False(Row("bash").IsRemoved);
    });

    [Fact]
    public void Unused_packages_and_settings_follow_the_options() => UiThread.Run(async () =>
    {
        var page = await OpenAsync(o => o.Packages.Remove.Add("aisleriot"));
        Assert.Equal("Inutile", Row("guile-3.0-libs").Choice);

        page.Installed.RemoveUnused = false;
        page.Installed.KeepConfiguration = true;
        await page.Completion;

        Assert.False(Row("guile-3.0-libs").IsRemoved);
        Assert.Equal((false, true), (Packages.RemoveUnused, Packages.KeepConfiguration));
    });

    [Fact]
    public void Groups_have_their_size_in_this_image() => UiThread.Run(async () =>
    {
        var page = await OpenAsync(o => o.Packages.Languages.Add("fr"));
        var games = page.Groups.AllRows.Single(r => r.Group.Id == "games");
        Assert.Equal((4, 35L << 20), (games.Count, games.Size));
        Assert.Equal(280_000 + 0L, page.Groups.AllRows.Single(r => r.Group.Id == "web-browser").Size);
        Assert.Equal(16_384 + (4L << 20), page.Groups.AllRows.Single(r => r.Group.Id == "other-languages").Size);
        Assert.DoesNotContain(page.Groups.Rows, r => r.Group.Id == "raid-lvm");

        games.IsRemoved = true;
        await page.Completion;
        Assert.Equal(["games"], Packages.RemoveGroups);
        Assert.Equal(LinuxPackageFate.Removed, Row("aisleriot").Fate);

        page.Groups.Selection = [games];
        page.Groups.ToggleSelectionCommand.Execute(null);
        Assert.Empty(Packages.RemoveGroups);
    });

    [Fact]
    public void Lines_accept_anything_the_engine_accepts() => UiThread.Run(async () =>
    {
        var page = await OpenAsync();
        Assert.Equal(2, page.Lists.Removed.Editor.AddRange(["lib*-dev", "section:games"]));
        Assert.Equal(0, page.Lists.Removed.Editor.AddRange(["paquet interdit"]));
        Assert.Equal("paquet interdit : valeur impossible.", page.Lists.Removed.Editor.Error);
        page.Lists.Alone.Editor.AddRange(["cups"]);
        page.Lists.Kept.Editor.AddRange(["sudo"]);
        page.Lists.Blocked.Editor.AddRange(["snapd"]);
        page.Lists.Held.Editor.AddRange(["linux-generic=6.8*"]);
        page.Lists.Files.Editor.AddRange(["/usr/share/help", "!/usr/share/help/fr"]);
        await page.Completion;

        Assert.Equal(["lib*-dev", "section:games"], Packages.Remove);
        Assert.Equal(["cups", "sudo", "snapd", "linux-generic=6.8*", "/usr/share/help", "!/usr/share/help/fr"], [.. Packages.RemoveOnly, .. Packages.Keep, .. Packages.Block, .. Packages.Hold, .. Packages.ExcludeFiles]);
        Assert.Equal(("Gardé", "Retenu"), (Row("sudo").Choice, Row("linux-generic").Choice));
    });

    [Fact]
    public void Additions_write_every_option() => UiThread.Run(async () =>
    {
        var page = await OpenAsync();
        var additions = page.Additions;
        var gnome = additions.AllRows.Single(r => r.Group.Id == "gnome");
        gnome.IsFull = true;
        Assert.Equal(["gnome:full"], Packages.InstallGroups);
        gnome.IsFull = false;
        Assert.Equal(["gnome"], Packages.InstallGroups);
        gnome.IsAdded = false;
        Assert.Empty(Packages.InstallGroups);

        additions.Packages.AddRange(["htop", "nginx=1.24*", "kubuntu-desktop^"]);
        additions.Files.AddRange([@"D:\a.deb", @"D:\a.rpm"]);
        additions.Languages.AddRange(["pt_BR"]);
        additions.Recommended = LinuxRecommendedChoice.No;
        additions.Upgrade = LinuxUpgrade.All;
        additions.AutomaticUpdates = LinuxAutomaticUpdates.Security;

        Assert.Equal(["htop", "nginx=1.24*", "kubuntu-desktop^"], Packages.Install);
        Assert.Equal([@"D:\a.deb"], Packages.Files);
        Assert.Equal(["pt_BR"], Packages.Languages);
        Assert.Equal((false, LinuxUpgrade.All, LinuxAutomaticUpdates.Security), (Packages.Recommended, Packages.Upgrade, Packages.AutomaticUpdates));
    });

    [Fact]
    public void Snaps_can_leave_one_by_one_all_or_all_but_one() => UiThread.Run(async () =>
    {
        var page = await OpenAsync(o => o.Packages.RemoveGroups.Add("app-store"));
        var firefox = page.Snaps.Rows.Single(r => r.Id == "firefox");
        var store = page.Snaps.Rows.Single(r => r.Id == "snap-store");
        Assert.Equal((true, "Par un groupe"), (store.IsRemoved, store.Choice));

        store.IsRemoved = false;
        firefox.IsRemoved = true;
        Assert.Equal(["!snap-store", "firefox"], Options.Snaps.Remove);

        page.Snaps.RemoveSnapd = true;
        Assert.True(Options.Snaps.RemoveSnapd);
        Assert.True(firefox.IsRemoved);
        firefox.IsRemoved = false;
        Assert.False(page.Snaps.RemoveSnapd);
        Assert.Contains("*", Options.Snaps.Remove);
        Assert.Contains("!firefox", Options.Snaps.Remove);
        Assert.True(page.Snaps.Rows.Single(r => r.Id == "gnome-42-2204").IsRemoved);

        var row = (LinuxSnapViewModel)page.Snaps.Added.Add([new LinuxSnap()])[0];
        row.SnapName.Text = "code";
        row.Classic = true;
        row.File.Text = "\"D:\\code_190.snap\"";
        row.Channel.Text = "latest/edge";
        row.Assertion.Text = @"D:\code_190.assert";
        var snap = Assert.Single(Options.Snaps.Install);
        Assert.Equal(("code", true, @"D:\code_190.snap", "latest/edge", @"D:\code_190.assert"), (snap.Name, snap.Classic, snap.File, snap.Channel, snap.Assertion));
    });

    [Fact]
    public void Snap_files_bring_their_name_and_their_signature() => UiThread.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-snaps-").FullName;
        try
        {
            string[] files = [Path.Combine(folder, "code_190.snap"), Path.Combine(folder, "firefox_12.snap"), Path.Combine(folder, "hello")];
            foreach (var file in files.Append(Path.Combine(folder, "code_190.assert")))
            {
                await File.WriteAllTextAsync(file, string.Empty);
            }

            var page = await OpenAsync();
            _host.Session.LoadPreset(new Preset { System = PresetSystem.Linux }, Path.Combine(folder, "poste.ntlike.json"));
            await page.Completion;
            page.Snaps.Added.AddPaths!(files);
            _host.Dialogs.FilesToOpen.Enqueue(files[2]);
            page.Snaps.Added.Actions[1].Command.Execute(null);

            Assert.Equal(["code", "firefox", "hello"], Options.Snaps.Install.Select(s => s.Name));
            Assert.Equal([@"{preset}\code_190.assert", null, null], Options.Snaps.Install.Select(s => s.Assertion));
            Assert.All(Options.Snaps.Install, s => Assert.StartsWith("{preset}", s.File));
        }
        finally
        {
            TestFolder.Delete(folder);
        }
    });

    [Fact]
    public void Flatpaks_and_their_remotes_are_written() => UiThread.Run(async () =>
    {
        var page = await OpenAsync();
        page.Flatpaks.Added.AddRange(["org.videolan.VLC"]);
        page.Flatpaks.Files.AddRange([@"D:\a.flatpak", @"D:\a.txt"]);
        page.Flatpaks.Removed.AddRange(["org.gnome.*", "!org.gnome.Maps"]);
        page.Flatpaks.Remotes.AddTemplateCommand.Execute(page.Flatpaks.Remotes.Templates.Single(t => t.Label == "Flathub"));
        await page.Flatpaks.Remotes.Inspection;

        Assert.Equal(["org.videolan.VLC"], Options.Flatpaks.Install);
        Assert.Equal([@"D:\a.flatpak"], Options.Flatpaks.Files);
        Assert.Equal(["org.gnome.*", "!org.gnome.Maps"], Options.Flatpaks.Remove);
        var row = (LinuxFlatpakRemoteViewModel)page.Flatpaks.Remotes.Selected!;
        Assert.Equal("flathub", Options.Flatpaks.Remotes.Single().Name);
        Assert.Null(row.Attention);

        row.Url.Text = "http://depot.example/flatpak";
        await page.Flatpaks.Remotes.Inspection;
        Assert.Contains("clé", row.Url.Issue?.Message);
    });

    [Fact]
    public void Without_image_the_page_stays_editable() => UiThread.Run(async () =>
    {
        _host.Session.LoadPreset(new Preset { System = PresetSystem.Linux }, null);
        await Page.OnActivatedAsync();

        Assert.Equal("Aucune image", Page.Installed.EmptyText);
        Assert.False(Page.HasSeveralTargets);
        Page.Groups.AllRows.Single(r => r.Group.Id == "libreoffice").IsRemoved = true;
        Page.Lists.Removed.Editor.AddRange(["vim*"]);
        Assert.Equal(["libreoffice"], Packages.RemoveGroups);
        Assert.Equal(["vim*"], Packages.Remove);
    });

    [Fact]
    public void Another_preset_replaces_every_choice() => UiThread.Run(async () =>
    {
        var page = await OpenAsync(o =>
        {
            o.Packages.Remove.Add("sudo");
            o.Packages.RemoveGroups.AddRange(["games", "groupe-perso"]);
            o.Snaps.Remove.Add("firefox");
        });
        Assert.Contains(page.Groups.Rows, r => r is { Name: "groupe-perso", IsRemoved: true });

        _host.Session.LoadPreset(new Preset { System = PresetSystem.Linux, Linux = { Packages = { Remove = { "totem" } } } }, null);
        await page.Completion;

        Assert.Equal(["totem"], page.Lists.Removed.Editor.Items);
        Assert.Equal((false, true), (Row("sudo").IsRemoved, Row("totem").IsRemoved));
        Assert.DoesNotContain(page.Groups.AllRows, r => r.IsRemoved);
        Assert.DoesNotContain(page.Snaps.Rows, r => r.IsRemoved);
    });

    private LinuxPackageRow Row(string name) => Page.Installed.AllRows.Single(r => r.Name == name);

    private async Task SelectAsync(params string[] names)
    {
        Page.Installed.Selection = names.Select(Row).ToList();
        await Page.Completion;
    }

    private async Task<LinuxPackagesViewModel> OpenAsync(Action<LinuxOptions>? change = null)
    {
        var preset = new Preset { System = PresetSystem.Linux };
        change?.Invoke(preset.Linux);
        _host.Session.LoadPreset(preset, null);
        _host.Session.LinuxImage = LinuxSamples.UbuntuDesktop();
        _host.Session.SourcePath = "/images/ubuntu.iso";
        await Page.OnActivatedAsync();
        await Page.Completion;
        return Page;
    }
}
