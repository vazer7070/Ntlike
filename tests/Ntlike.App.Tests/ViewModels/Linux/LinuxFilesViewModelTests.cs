using Ntlike.App.Services.Linux;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Linux.Files;
using Ntlike.App.ViewModels.Linux.Rows;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Linux.Files;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Linux;

/// <summary>Page « Fichiers » d'une image Linux.</summary>
public sealed class LinuxFilesViewModelTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ntlike-files-" + Guid.NewGuid().ToString("N"));

    public LinuxFilesViewModelTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => TestFolder.Delete(_folder);

    [Fact]
    public void Folders_are_read_when_they_open() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var explorer = (await bench.OpenAsync<LinuxFilesViewModel>()).Explorer;

        Assert.Equal(["etc", "home", "tmp", "usr", "bin", "lib"], explorer.Rows.Select(r => r.Name));
        await Expand(explorer, "/etc");
        await Expand(explorer, "/etc/ssh");
        var file = Row(explorer, "/etc/ssh/sshd_config");
        Assert.Equal((2, "-rw-------", "root:root"), (file.Level, file.Mode, file.Owner));
        Row(explorer, "/etc").IsExpanded = false;
        Assert.Equal(6, explorer.Rows.Count);
        Assert.False(bench.Session.IsDirty);
    });

    [Fact]
    public void Another_image_opened_during_the_reading_is_shown() => UiThread.Run(async () =>
    {
        using var gate = new ManualResetEventSlim();
        using var bench = new LinuxBench(reader: new FakeLinuxRootReader(_ => gate.Wait(TimeSpan.FromSeconds(30)) ? LinuxSystemSample.Create() : null));
        var opening = bench.OpenAsync<LinuxFilesViewModel>();
        bench.Session.LinuxImage = LinuxSystemSample.Image with { Name = "Autre" };
        gate.Set();

        var explorer = (await opening).Explorer;
        await explorer.Loading;
        Assert.Equal(["etc", "home", "tmp", "usr", "bin", "lib"], explorer.Rows.Select(r => r.Name));
        Assert.False(explorer.IsBusy);
    });

    [Fact]
    public void Special_rights_are_shown() =>
        Assert.Equal(
            ["-rwsr-xr-x", "drwxrwxrwt", "lrwxrwxrwx", "-rwSr--r--"],
            new[] { (LinuxEntryType.File, "4755"), (LinuxEntryType.Directory, "1777"), (LinuxEntryType.Link, "777"), (LinuxEntryType.File, "4644") }
                .Select(e => LinuxFileText.Mode(new LinuxEntry("x", e.Item1, 0) { Mode = Convert.ToInt32(e.Item2, 8) })));

    [Fact]
    public void Removals_are_written_kept_and_restored() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var page = await bench.OpenAsync<LinuxFilesViewModel>();
        var explorer = page.Explorer;
        Assert.False(explorer.RemoveCommand.CanExecute(null));

        await Expand(explorer, "/etc");
        explorer.Selection = [Row(explorer, "/etc"), Row(explorer, "/etc/motd")];
        explorer.RemoveCommand.Execute(null);
        Assert.Equal(["/etc"], bench.Linux.Files.Remove);
        Assert.True(bench.TakeDirty());
        Assert.Equal(LinuxPathState.Removed, Row(explorer, "/etc/motd").State);
        Assert.Equal("Indispensable au système", Row(explorer, "/etc").Warning);

        explorer.Selection = [Row(explorer, "/etc/motd")];
        explorer.KeepCommand.Execute(null);
        Assert.Equal(["/etc", "!/etc/motd"], bench.Linux.Files.Remove);
        Assert.Null(Row(explorer, "/etc").IsRemoved);
        Assert.Equal("Conservé", Row(explorer, "/etc/motd").Choice);
        Assert.Equal(["/etc", "!/etc/motd"], page.Removals.Rows.Select(r => r.Pattern));

        explorer.Selection = [Row(explorer, "/etc")];
        explorer.RestoreCommand.Execute(null);
        Assert.Empty(bench.Linux.Files.Remove);

        Row(explorer, "/etc/hostname").IsRemoved = true;
        Assert.Equal(["/etc/hostname"], bench.Linux.Files.Remove);
    });

    /// <summary>Les flèches suivent le rang de la ligne choisie, même quand ce sont les autres qui changent.</summary>
    [Fact]
    public void The_arrows_follow_the_lines_added_and_removed_around_the_chosen_one() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var list = (await bench.OpenAsync<LinuxFilesViewModel>()).Removals;
        list.Text = "/opt/un";
        list.AddCommand.Execute(null);
        list.Selection = [list.Rows[0]];
        var told = 0;
        list.MoveDownCommand.CanExecuteChanged += (_, _) => told++;
        Assert.False(list.MoveDownCommand.CanExecute(null));

        list.Text = "/opt/deux";
        list.AddCommand.Execute(null);

        Assert.True(list.MoveDownCommand.CanExecute(null));
        Assert.Equal(1, told);
    });

    [Fact]
    public void Added_and_replaced_files_are_shown_in_their_place() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var page = await bench.OpenAsync<LinuxFilesViewModel>();
        var explorer = page.Explorer;
        await Expand(explorer, "/etc");

        explorer.Selection = [Row(explorer, "/etc/ssh")];
        bench.Host.Dialogs.FilesToOpen.Enqueue(@"C:\Presets\cle.pub");
        explorer.AddFilesCommand.Execute(null);
        explorer.Selection = [Row(explorer, "/etc/motd")];
        bench.Host.Dialogs.FilesToOpen.Enqueue(@"D:\motd.txt");
        explorer.ReplaceCommand.Execute(null);

        Assert.Equal([(@"{preset}\cle.pub", "/etc/ssh/", null), (@"D:\motd.txt", "/etc/motd", "0644")], bench.Linux.Files.Copy.Select(c => (c.Source, c.Path, c.Mode)));
        await Expand(explorer, "/etc/ssh");
        Assert.Equal("Ajouté", Row(explorer, "/etc/ssh/cle.pub").Choice);
        Assert.Equal("Remplacé", Row(explorer, "/etc/motd").Choice);
        Assert.True(bench.TakeDirty());

        explorer.Selection = [Row(explorer, "/etc/motd")];
        explorer.RestoreCommand.Execute(null);
        Assert.Single(bench.Linux.Files.Copy);
        Assert.Null(Row(explorer, "/etc/motd").Choice);

        bench.Linux.Files.Write.Add(new() { Path = "/opt/outil/config.ini" });
        bench.Session.LoadPreset(bench.Session.Preset, null);
        await explorer.Loading;
        Row(explorer, "/opt").IsExpanded = true;
        Row(explorer, "/opt/outil").IsExpanded = true;
        Assert.Equal("Ajouté", Row(explorer, "/opt/outil/config.ini").Choice);
    });

    [Fact]
    public void The_text_of_a_file_is_edited_in_the_preset() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var page = await bench.OpenAsync<LinuxFilesViewModel>();
        await page.Explorer.GoToAsync("/etc/ssh/sshd_config");
        page.Explorer.Selection = [page.Explorer.Current!];
        await page.Explorer.Previewing;
        Assert.Contains("UsePAM yes", page.Explorer.Preview!.Text, StringComparison.Ordinal);

        await page.Explorer.EditTextCommand.ExecuteAsync(null);
        var file = Assert.Single(bench.Linux.Files.Write);
        Assert.Equal(("/etc/ssh/sshd_config", "0600", "root:root"), (file.Path, file.Mode, file.Owner));
        Assert.Contains("UsePAM yes\n", file.Content, StringComparison.Ordinal);
        Assert.Equal(3, page.SelectedTab);

        await page.Explorer.EditTextCommand.ExecuteAsync(null);
        Assert.Single(bench.Linux.Files.Write);

        await page.Explorer.GoToAsync("/bin/bash");
        Assert.Equal("/usr/bin/bash", page.Explorer.Current!.Path);
        page.Explorer.Selection = [page.Explorer.Current];
        await page.Explorer.Previewing;
        Assert.Equal((null, "fichier binaire"), (page.Explorer.Preview!.Text, page.Explorer.Preview.Message));
        await page.Explorer.EditTextCommand.ExecuteAsync(null);
        Assert.Equal("bash : fichier binaire", Assert.Single(bench.Host.Dialogs.Messages).Message);
    });

    [Fact]
    public void Names_and_patterns_are_searched_everywhere() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var explorer = (await bench.OpenAsync<LinuxFilesViewModel>()).Explorer;
        explorer.Query = "SSH_";
        await explorer.GoCommand.ExecuteAsync(null);
        Assert.Equal([("ssh_config", "/etc/ssh")], explorer.Rows.Select(r => (r.Name, r.Folder)));

        explorer.Query = "ssh*_config";
        await explorer.GoCommand.ExecuteAsync(null);
        Assert.Equal("2 résultats", explorer.Summary);
        explorer.Selection = [explorer.Rows[1]];
        explorer.RemoveCommand.Execute(null);
        Assert.Equal(["/etc/ssh/sshd_config"], bench.Linux.Files.Remove);

        explorer.CloseSearchCommand.Execute(null);
        await explorer.Navigation;
        Assert.Equal("/etc/ssh/sshd_config", explorer.Current?.Path);

        explorer.Query = "/etc/absent";
        await explorer.GoCommand.ExecuteAsync(null);
        Assert.Equal("Introuvable : /etc/absent", explorer.Error);
    });

    [Fact]
    public void Files_are_extracted_to_this_computer() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var explorer = (await bench.OpenAsync<LinuxFilesViewModel>()).Explorer;
        await Expand(explorer, "/etc");
        explorer.Selection = [Row(explorer, "/etc/ssh"), Row(explorer, "/etc/motd")];
        bench.Host.Dialogs.FoldersToOpen.Enqueue(_folder);
        await explorer.ExtractCommand.ExecuteAsync(null);

        Assert.Equal("Bienvenue\n", File.ReadAllText(Path.Combine(_folder, "motd")));
        Assert.True(File.Exists(Path.Combine(_folder, "ssh", "ssh_config")));
        Assert.Contains(bench.Host.Get<Ntlike.App.Services.ActivityLog>().Entries, e => e.Message.StartsWith("3 fichiers extraits", StringComparison.Ordinal));

        // Une seconde fois : la question est posée, et un refus ne change rien.
        bench.Host.Dialogs.ConfirmAnswer = false;
        File.WriteAllText(Path.Combine(_folder, "motd"), "autre");
        bench.Host.Dialogs.FoldersToOpen.Enqueue(_folder);
        await explorer.ExtractCommand.ExecuteAsync(null);
        Assert.Equal("autre", File.ReadAllText(Path.Combine(_folder, "motd")));
    });

    [Fact]
    public void Names_that_windows_refuses_are_extracted_under_others()
    {
        var root = new FakeLinuxRoot().File("/d/a:b", "1").File("/d/a?b", "2").File("/d/Makefile", "3").File("/d/makefile", "4").Link("/d/lien", "absent");
        var result = new LinuxFileExtractor().Extract(root, ["/d"], _folder, null, CancellationToken.None);

        Assert.Equal((4, "/d/lien"), (result.Copied, Assert.Single(result.Skipped)));
        Assert.Equal(["Makefile", "a_b", "a_b~2", "makefile~2"], Directory.GetFiles(Path.Combine(_folder, "d")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Names_reserved_by_windows_are_extracted_under_others()
    {
        var root = new FakeLinuxRoot().File("/d/aux", "1").File("/d/nul.txt", "2").File("/d/_aux", "3").File("/d/auxiliaire", "4").File("/d/com1/x", "5").File("/d/com¹. ", "6");
        var result = new LinuxFileExtractor().Extract(root, ["/d"], _folder, null, CancellationToken.None);

        Assert.Equal((6, 0), (result.Copied, result.Skipped.Count));
        var folder = Path.Combine(_folder, "d");
        Assert.Equal(["_aux", "_aux~2", "_com¹", "_nul.txt", "auxiliaire"], Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal([Path.Combine(folder, "_com1")], Directory.GetDirectories(folder));
        Assert.Equal(["_aux"], new LinuxFileExtractor().FindExisting(["/d/aux"], folder));
    }

    [Fact]
    public void Collision_suffixes_are_included_in_the_replace_confirmation()
    {
        var target = Path.Combine(_folder, "a_b~2");
        File.WriteAllText(target, "original");

        var existing = new LinuxFileExtractor().FindExisting(["/a:b", "/a?b"], _folder);

        Assert.Equal(["a_b~2"], existing);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Interrupted_extraction_preserves_the_original_and_removes_partial_output(bool cancel)
    {
        using var stop = new CancellationTokenSource();
        using var root = new SingleFile(140000, () => new InterruptedStream(() =>
        {
            if (!cancel)
            {
                throw new IOException("Lecture interrompue.");
            }

            stop.Cancel();
        }));
        var target = Path.Combine(_folder, "motd");
        File.WriteAllText(target, "original");

        var error = Record.Exception(() => new LinuxFileExtractor().Extract(root, ["/motd"], _folder, null, stop.Token));

        if (cancel)
        {
            Assert.IsAssignableFrom<OperationCanceledException>(error);
        }
        else
        {
            Assert.IsType<IOException>(error);
        }

        Assert.Equal("original", File.ReadAllText(target));
        Assert.Equal([target], Directory.GetFiles(_folder));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void Wrong_size_does_not_publish_a_partial_file(int expected)
    {
        using var root = new SingleFile(expected, () => new MemoryStream([1, 2, 3]));

        Assert.ThrowsAny<IOException>(() => new LinuxFileExtractor().Extract(root, ["/motd"], _folder, null, CancellationToken.None));

        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void A_file_link_uses_the_size_of_the_target_and_replaces_the_confirmed_file()
    {
        using var root = new FakeLinuxRoot().File("/real", "bonjour").Link("/motd", "real").File("/empty");
        var target = Path.Combine(_folder, "motd");
        File.WriteAllText(target, "original");

        var result = new LinuxFileExtractor().Extract(root, ["/motd", "/empty"], _folder, null, CancellationToken.None);

        Assert.Equal(2, result.Copied);
        Assert.Equal("bonjour", File.ReadAllText(target));
        Assert.Equal(0, new FileInfo(Path.Combine(_folder, "empty")).Length);
        Assert.Equal(2, Directory.GetFiles(_folder).Length);
    }

    private sealed class SingleFile(long size, Func<Stream> open) : LinuxRoot
    {
        protected override LinuxEntry? FindDirect(string path) => path == "/motd" ? new("motd", LinuxEntryType.File, size) : null;

        protected override IReadOnlyList<LinuxEntry> ListDirect(string directory) => [];

        protected override Stream OpenDirect(string path) => open();
    }

    private sealed class InterruptedStream(Action interrupt) : MemoryStream(new byte[140000])
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position > 0)
            {
                interrupt();
            }

            return base.Read(buffer, offset, count);
        }
    }

    [Fact]
    public void Every_property_is_written() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench(withImage: false);
        var page = await bench.OpenAsync<LinuxFilesViewModel>();
        Assert.Equal("Aucune image", page.Explorer.EmptyText);

        page.Texts.Actions[0].Command.Execute(null);
        Fill(page.Texts.Selected!, "/etc/a", "un\r\ndeux ", "0600", "man:man");
        Checks(page.Texts.Selected!);
        page.Copies.Actions[2].Command.Execute(null);
        Fill(page.Copies.Selected!, @"D:\a", "/srv/", "0640", "1:1");
        page.Edits.Actions[0].Command.Execute(null);
        Fill(page.Edits.Selected!, "/etc/b", "x", "y");
        Checks(page.Edits.Selected!);
        page.Links.Actions[0].Command.Execute(null);
        Fill(page.Links.Selected!, "/l", "/m");
        page.Permissions.Actions[0].Command.Execute(null);
        Fill(page.Permissions.Selected!, "/p", "0700", "0750", "root");
        Checks(page.Permissions.Selected!);

        Assert.Equivalent(
            new LinuxFileOptions
            {
                Write = { new() { Path = "/etc/a", Content = "un\ndeux ", Mode = "0600", Owner = "man:man", Append = true } },
                Copy = { new() { Source = @"D:\a", Path = "/srv/", Mode = "0640", Owner = "1:1" } },
                Edit = { new() { Path = "/etc/b", Find = "x", Replace = "y", Regex = true } },
                Links = { new() { Path = "/l", Target = "/m" } },
                Permissions = { new() { Path = "/p", Mode = "0700", FolderMode = "0750", Owner = "root", Recursive = true } },
            },
            bench.Linux.Files,
            strict: true);
        Assert.True(bench.TakeDirty());

        await page.Copies.Inspection;
        Assert.Equal("Fichier introuvable.", page.Copies.Selected!.Attention?.Message);
        Fill(page.Links.Selected!, "relatif", "/m");
        await page.Links.Inspection;
        Assert.NotNull(page.Links.Selected!.Attention);

        bench.Session.LoadPreset(LinuxSystemSample.Preset(), null);
        Assert.All(new[] { page.Texts, page.Copies, page.Edits, page.Links, page.Permissions }, l => Assert.Empty(l.Rows));
    });

    [Fact]
    public void Removal_lines_are_typed_moved_and_checked() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var page = await bench.OpenAsync<LinuxFilesViewModel>();
        page.Removals.Text = "/usr/share/doc; !/usr/share/doc/bash; relatif";
        page.Removals.AddCommand.Execute(null);
        Assert.Equal(["/usr/share/doc", "!/usr/share/doc/bash", "relatif"], bench.Linux.Files.Remove);
        Assert.NotNull(page.Removals.Rows[2].Issue);
        Assert.Null(page.Removals.Rows[0].Issue);

        page.Removals.Selection = [page.Removals.Rows[1]];
        page.Removals.MoveUpCommand.Execute(null);
        Assert.Equal("!/usr/share/doc/bash", bench.Linux.Files.Remove[0]);
        page.Removals.Selection = [page.Removals.Rows[2]];
        page.Removals.RemoveCommand.Execute(null);
        page.Removals.Rows[0].Pattern = "/a";
        Assert.Equal(["/a", "/usr/share/doc"], bench.Linux.Files.Remove);
    });

    [Fact]
    public void Another_system_chosen_during_a_reading_is_shown() => UiThread.Run(async () =>
    {
        using var opened = new ManualResetEventSlim();
        using var bench = new LinuxBench(reader: new FakeLinuxRootReader(t =>
        {
            opened.Wait(TimeSpan.FromSeconds(30));
            return new FakeLinuxRoot().File("/etc/passwd", "").File("/etc/group", "").Directory("/" + t.Id);
        }));
        bench.Session.LinuxImage = LinuxSystemSample.TwoSystems;
        var explorer = bench.Host.Get<LinuxFilesViewModel>().Explorer;
        var first = explorer.OpenAsync();

        explorer.Contents.Target = explorer.Contents.Targets[1];
        opened.Set();
        await first;
        await explorer.Loading;
        Assert.Equal(["/etc", "/ubuntu-minimal"], explorer.Rows.Select(r => r.Path).Order());
    });

    [Fact]
    public void An_unreadable_image_says_why() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench(reader: new BrokenReader());
        var explorer = (await bench.OpenAsync<LinuxFilesViewModel>()).Explorer;
        Assert.Equal("Couche illisible", explorer.Error);

        using var installer = new LinuxBench(reader: new FakeLinuxRootReader(_ => null));
        explorer = (await installer.OpenAsync<LinuxFilesViewModel>()).Explorer;
        Assert.Equal("Cette image s'installe à partir de paquets", explorer.EmptyText);
    });

    private static LinuxFileRow Row(LinuxExplorerViewModel explorer, string path) => explorer.Rows.Single(r => r.Path == path);

    private static async Task Expand(LinuxExplorerViewModel explorer, string path)
    {
        Row(explorer, path).IsExpanded = true;
        await explorer.Loading;
    }

    /// <summary>Remplit les champs de texte dans leur ordre.</summary>
    internal static void Fill(Ntlike.App.ViewModels.Desktop.AdditionRowViewModel row, params string[] values)
    {
        var fields = Flat(((LinuxRowViewModel)row).Fields).Select(f => f switch { TextFieldViewModel t => t, RowBlock b => b.Field, RowSuggestion s => s.Field, _ => null }).OfType<TextFieldViewModel>().ToList();
        Assert.Equal(values.Length, fields.Count);
        for (var i = 0; i < values.Length; i++)
        {
            fields[i].Text = values[i];
        }
    }

    internal static void Checks(Ntlike.App.ViewModels.Desktop.AdditionRowViewModel row)
    {
        foreach (var check in Flat(((LinuxRowViewModel)row).Fields).OfType<RowCheck>())
        {
            check.IsChecked = !check.IsChecked;
        }
    }

    private static IEnumerable<object> Flat(IEnumerable<object> fields) => fields.SelectMany(f => f is RowPair pair ? [pair.Left, pair.Right] : new[] { f });

    private sealed class BrokenReader : ILinuxRootReader
    {
        public Task<ILinuxRoot?> OpenAsync(string imagePath, LinuxImageInfo image, LinuxTarget target, CancellationToken cancellationToken = default) => throw new IOException("Couche illisible");
    }
}
