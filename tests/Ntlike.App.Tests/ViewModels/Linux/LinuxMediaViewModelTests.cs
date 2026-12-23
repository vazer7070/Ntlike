using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services.Linux;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Linux.Media;
using Ntlike.App.ViewModels.Linux.Rows;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Linux;

public sealed class LinuxMediaViewModelTests
{
    [Fact]
    public void Entries_of_the_menu_are_removed_one_by_one_or_with_a_pattern() => UiThread.Run(async () =>
    {
        using var bench = new Bench();
        var page = await bench.OpenAsync();
        var titles = page.Entries.Select(e => e.Title).ToList();
        Assert.Contains("Try or Install Ubuntu Server", titles);
        Assert.False(bench.Session.IsDirty);

        bench.AssertWritten(() => page.Entries[0].IsRemoved = true);
        Assert.Equal([titles[0]], bench.Media.RemoveEntries);
        page.Entries[0].IsRemoved = false;
        Assert.Empty(bench.Media.RemoveEntries);

        page.RemoveEntries.Text = "*";
        page.RemoveEntries.AddCommand.Execute(null);
        Assert.All(page.Entries, e => Assert.True(e.IsRemoved));
        page.Entries[0].IsRemoved = false;
        Assert.Equal(titles.Skip(1), bench.Media.RemoveEntries);
        Assert.Contains(page.MenuDefault.Choices, c => c.Value == titles[0]);
    });

    [Fact]
    public void Every_property_is_written_at_once() => UiThread.Run(async () =>
    {
        using var bench = new Bench();
        var page = await bench.OpenAsync();

        bench.AssertWritten(() => page.MenuTimeout.Text = "-1");
        bench.AssertWritten(() => page.MenuDefault.Field.Text = "2");
        bench.AssertWritten(() => page.KernelParameters.Add(["nomodeset"]));
        bench.AssertWritten(() => page.RemoveKernelParameters.Add(["quiet"]));
        bench.AssertWritten(() => page.Copies.Add([new LinuxMediaCopy { Source = @"C:\a", Path = "/b" }]));
        bench.AssertWritten(() => page.InitrdFiles.Add([new LinuxMediaCopy { Source = @"C:\c", Path = "/d" }]));
        bench.AssertWritten(() => page.Removals.Add(["/doc"]));
        bench.AssertWritten(() => page.Packages.Add(["tree"]));
        bench.AssertWritten(() => page.EmbedPackages.IsChecked = false);
        bench.AssertWritten(() => page.StartCommands.Add(["true"]));
        bench.AssertWritten(() => page.InstalledKernel.IsChecked = true);
        bench.AssertWritten(() => page.Whitelabel.Text = @"{preset}\w.yaml");
        bench.AssertWritten(() => page.CreateIso.IsChecked = false);
        bench.AssertWritten(() => page.IsoPath.Text = @"D:\a.iso");
        bench.AssertWritten(() => page.IsoLabel.Text = "POSTES");
        bench.AssertWritten(() => page.Compression = LinuxCompression.Zstd);
        bench.AssertWritten(() => page.Compact.IsChecked = true);
        bench.AssertWritten(() => page.CheckIso.IsChecked = false);

        var media = bench.Media;
        Assert.Equal((-1, "2", false, true, @"{preset}\w.yaml"), (media.MenuTimeout, media.MenuDefault, media.EmbedPackages, media.InstalledKernel, media.Whitelabel));
        Assert.Equal(["nomodeset", "quiet", "/doc", "tree", "true"], [.. media.KernelParameters, .. media.RemoveKernelParameters, .. media.Remove, .. media.Packages, .. media.StartCommands]);
        Assert.Equal(("/b", "/d"), (media.Copy[0].Path, media.InitrdFiles[0].Path));
        var output = bench.Session.Preset.Linux.Output;
        Assert.Equal((false, @"D:\a.iso", "POSTES", false), (output.Iso.Enabled, output.Iso.Path, output.Iso.Label, output.Iso.Check));
        Assert.Equal((LinuxCompression.Zstd, true), (output.Compression, output.Compact));

        page.MenuTimeout.Text = "abc";
        Assert.Equal("Nombre entier attendu.", page.MenuTimeout.Issue?.Message);
        Assert.Equal(-1, media.MenuTimeout);
    });

    [Fact]
    public void Embedding_is_offered_when_the_installer_applies_the_changes() => UiThread.Run(async () =>
    {
        using var bench = new Bench();
        var page = await bench.OpenAsync();
        Assert.False(page.HasEmbedding);

        bench.Host.Session.LinuxImage = new() { Kind = LinuxImageKind.DebianInstaller, Family = LinuxFamily.Debian };
        Assert.True(page.HasEmbedding);
        bench.Host.Session.LinuxImage = null;
        Assert.True(page.HasEmbedding);
    });

    [Fact]
    public void Remarks_stand_next_to_their_field() => UiThread.Run(async () =>
    {
        using var bench = new Bench();
        var page = await bench.OpenAsync();
        page.IsoLabel.Text = "ÉTIQUETTE";
        page.Packages.Add([@"{preset}\absent.deb", "deux mots"]);
        page.MenuDefault.Field.Text = "Absente";
        await page.Inspection;

        Assert.Equal(IssueSeverity.Error, page.IsoLabel.Issue?.Severity);
        Assert.Equal("Fichier introuvable.", page.Packages.Rows[0].Issue?.Message);
        Assert.Equal(IssueSeverity.Error, page.Packages.Rows[1].Issue?.Severity);
        Assert.Equal(IssueSeverity.Warning, page.MenuDefault.Field.Issue?.Severity);
    });

    [Fact]
    public void The_tree_shows_and_edits_what_the_preset_does() => UiThread.Run(async () =>
    {
        using var bench = new Bench();
        var page = await bench.OpenAsync();
        var explorer = page.Explorer;
        Assert.Equal(["/casper", "/md5sum.txt", "/pool"], explorer.Rows.Select(r => r.Path));

        Row(explorer, "/pool").IsExpanded = true;
        Row(explorer, "/pool/main").IsExpanded = true;
        Assert.Equal(["/casper", "/md5sum.txt", "/pool", "/pool/main", "/pool/main/a.deb", "/pool/main/b.deb"], explorer.Rows.Select(r => r.Path));

        bench.AssertWritten(() => Row(explorer, "/pool/main/a.deb").IsRemoved = true);
        Assert.Equal(["/pool/main/a.deb"], bench.Media.Remove);
        Assert.Null(Row(explorer, "/pool").IsRemoved);
        Assert.Equal("6 éléments, 1 retiré (1 Ko)", explorer.Summary.Replace('\u00A0', ' '));
        Assert.Equal("Retraits (1)", page.RemovalsHeader);

        explorer.Selection = [Row(explorer, "/pool")];
        explorer.RemoveCommand.Execute(null);
        Assert.Equal(["/pool"], bench.Media.Remove);
        Assert.Equal("/pool", Assert.Single(page.Removals.Rows).Value);
        Assert.True(Row(explorer, "/pool/main/b.deb").IsRemoved);

        explorer.Selection = [Row(explorer, "/pool/main/b.deb")];
        explorer.RestoreCommand.Execute(null);
        Assert.Equal(["/pool", "!/pool/main/b.deb"], bench.Media.Remove);
        Assert.False(Row(explorer, "/pool/main/b.deb").IsRemoved);

        page.Removals.RemoveCommand.Execute(page.Removals.Rows[0]);
        Assert.False(Row(explorer, "/pool/main/a.deb").IsRemoved);
    });

    [Fact]
    public void Additions_take_their_place_in_the_tree() => UiThread.Run(async () =>
    {
        using var bench = new Bench();
        var page = await bench.OpenAsync();
        var explorer = page.Explorer;
        explorer.Selection = [Row(explorer, "/casper")];
        explorer.AddPaths([@"C:\Presets\outils"]);

        Assert.Equal((@"{preset}\outils", "/casper/outils"), (bench.Media.Copy[0].Source, bench.Media.Copy[0].Path));
        Assert.Equal("Ajouté", Row(explorer, "/casper/outils").Choice);

        bench.Host.Dialogs.FilesToOpen.Enqueue(@"C:\Presets\sommes.txt");
        explorer.Selection = [Row(explorer, "/md5sum.txt")];
        explorer.ReplaceCommand.Execute(null);
        Assert.Equal("Remplacé", Row(explorer, "/md5sum.txt").Choice);

        explorer.Selection = [Row(explorer, "/casper/outils"), Row(explorer, "/md5sum.txt")];
        explorer.RestoreCommand.Execute(null);
        Assert.Empty(bench.Media.Copy);
        Assert.Null(Row(explorer, "/md5sum.txt").Choice);
    });

    [Fact]
    public void A_file_copied_to_the_name_of_a_folder_is_shown_inside() => UiThread.Run(async () =>
    {
        using var bench = new Bench();
        bench.Media.Copy.AddRange([new LinuxMediaCopy { Source = @"{preset}\notice.pdf", Path = "/casper" }, new LinuxMediaCopy { Source = @"C:\Presets\paquets", Path = "/pool" }]);
        var explorer = (await bench.OpenAsync()).Explorer;
        Assert.Equal(((string?)null, "Remplacé"), (Row(explorer, "/casper").Choice, Row(explorer, "/pool").Choice));
        Row(explorer, "/casper").IsExpanded = true;
        Assert.Equal("Ajouté", Row(explorer, "/casper/notice.pdf").Choice);

        explorer.Selection = [Row(explorer, "/casper/notice.pdf")];
        explorer.RestoreCommand.Execute(null);
        Assert.Equal("/pool", Assert.Single(bench.Media.Copy).Path);
    });

    [Fact]
    public void Missing_files_are_shown_beside_their_field() => UiThread.Run(async () =>
    {
        using var bench = new Bench();
        bench.Session.LinuxImage = LinuxSamples.UbuntuDesktop();
        bench.Media.Copy.AddRange([new LinuxMediaCopy { Source = @"C:\Presets\notice.pdf", Path = "/" }, new LinuxMediaCopy { Source = @"C:\Presets\absent.pdf", Path = "/" }]);
        bench.Media.InitrdFiles.Add(new LinuxMediaCopy { Source = @"C:\Presets\absent.bin", Path = "/etc/" });
        bench.Media.Whitelabel = @"{preset}\absent.yaml";
        var page = await bench.OpenAsync();

        Assert.Equal(new[] { null, "Fichier introuvable." }, page.Copies.Items.Select(i => Problem(i)));
        Assert.Equal(["Fichier introuvable."], page.InitrdFiles.Items.Select(i => Problem(i)));
        Assert.Equal("Fichier introuvable.", page.Whitelabel.Issue?.Message);

        static string? Problem(object row) => ((LinuxRowViewModel)row).Fields.OfType<TextFieldViewModel>().First().Issue?.Message;
    });

    [Fact]
    public void A_search_crosses_the_folders() => UiThread.Run(async () =>
    {
        using var bench = new Bench();
        var explorer = (await bench.OpenAsync()).Explorer;
        explorer.Search = "DEB";
        Assert.Equal(["/pool/main/a.deb", "/pool/main/b.deb"], explorer.Rows.Select(r => r.Path));
        explorer.Search = string.Empty;
        Assert.Equal(3, explorer.Rows.Count);
    });

    [Fact]
    public void Another_image_or_preset_is_read_again() => UiThread.Run(async () =>
    {
        using var bench = new Bench();
        var page = await bench.OpenAsync();
        bench.Entries = [new("/live", true, 0)];
        bench.Session.SourcePath = @"D:\debian.iso";
        await page.Inspection;
        Assert.Equal("/live", Assert.Single(page.Explorer.Rows).Path);

        var preset = new Preset { System = PresetSystem.Linux };
        preset.Linux.Media.MenuTimeout = 3;
        preset.Linux.Media.Remove.Add("/live");
        bench.Session.LoadPreset(preset, null);
        await page.Inspection;
        Assert.Equal("3", page.MenuTimeout.Text);
        Assert.True(Row(page.Explorer, "/live").IsRemoved);

        bench.Session.LinuxImage = null;
        await page.Inspection;
        Assert.Equal((false, "Aucune image"), (page.HasEntries, page.Explorer.EmptyText));
        Assert.Empty(page.Explorer.Rows);
    });

    [Fact]
    public void A_failed_reading_is_shown_and_a_missing_image_is_not_an_error() => UiThread.Run(async () =>
    {
        using var bench = new Bench { Failure = new InvalidDataException("Image abîmée.") };
        var explorer = (await bench.OpenAsync()).Explorer;
        Assert.Equal("Image abîmée.", explorer.Error);
        Assert.False(explorer.IsBusy);

        using var missing = new Bench { Failure = new FileNotFoundException() };
        explorer = (await missing.OpenAsync()).Explorer;
        Assert.Equal((null, "Image introuvable"), (explorer.Error, explorer.EmptyText));
    });

    private static LinuxMediaRow Row(LinuxMediaExplorerViewModel explorer, string path) => explorer.Rows.Single(r => r.Path == path);

    private sealed class Bench : IDisposable
    {
        public Bench()
        {
            Host = new TestHost(s =>
            {
                s.AddSingleton<IPlanInputs>(new InMemoryPlanInputs().AddText(@"C:\Presets\notice.pdf", "x").AddText(@"C:\Presets\paquets\a.deb", "x"));
                s.AddSingleton<LinuxMediaRead>((_, _) => Failure is null ? Entries : throw Failure);
            });
            Session.LoadPreset(new Preset { Name = "Postes", System = PresetSystem.Linux }, @"C:\Presets\postes.ntlike.json");
            Session.LinuxImage = LinuxSamples.UbuntuServer();
            Session.SourcePath = @"D:\ubuntu.iso";
            Session.IsDirty = false;
        }

        public TestHost Host { get; }

        public Exception? Failure { get; init; }

        public Ntlike.App.Services.ProjectSession Session => Host.Session;

        public LinuxMediaOptions Media => Session.Preset.Linux.Media;

        public IReadOnlyList<LinuxMediaEntry> Entries { get; set; } =
        [
            new("/casper", true, 0),
            new("/md5sum.txt", false, 512),
            new("/pool", true, 0),
            new("/pool/main", true, 0),
            new("/pool/main/a.deb", false, 1024),
            new("/pool/main/b.deb", false, 2048),
        ];

        public async Task<LinuxMediaViewModel> OpenAsync()
        {
            var page = Host.Get<LinuxMediaViewModel>();
            page.EditDelay = TimeSpan.Zero;
            await page.OnActivatedAsync();
            return page;
        }

        public void AssertWritten(Action edit)
        {
            Session.IsDirty = false;
            edit();
            Assert.True(Session.IsDirty);
        }

        public void Dispose() => Host.Dispose();
    }
}
