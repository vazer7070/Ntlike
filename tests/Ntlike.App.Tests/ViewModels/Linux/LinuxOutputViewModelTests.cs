using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services.Usb;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.Tests.ViewModels.Usb;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Linux.Install;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Linux;

public sealed class LinuxOutputViewModelTests
{
    [Fact]
    public void Every_property_is_written_at_once() => UiThread.Run(async () =>
    {
        using var bench = new Bench();
        var page = await bench.OpenAsync();
        Assert.False(bench.Session.IsDirty);

        bench.AssertWritten(() => page.HasIso.IsChecked = false);
        bench.AssertWritten(() => page.IsoPath.Text = @"D:\a.iso");
        bench.AssertWritten(() => page.IsoLabel.Text = "POSTES");
        bench.AssertWritten(() => page.CheckIso.IsChecked = false);
        bench.AssertWritten(() => page.Compact.IsChecked = true);
        bench.AssertWritten(() => Select(page.Compression, LinuxCompression.Zstd));
        bench.AssertWritten(() => page.DiskPath.Text = @"D:\a.vhdx");
        bench.AssertWritten(() => page.DiskSize.Text = "40");
        bench.AssertWritten(() => Select(page.DiskBoot, LinuxDiskBoot.Uefi));
        bench.AssertWritten(() => Select(page.DiskPartitions, LinuxDiskPartitions.Install));
        bench.AssertWritten(() => Select(page.DiskFileSystem, "xfs"));
        bench.AssertWritten(() => page.DiskSwap.Text = "2048");
        bench.AssertWritten(() => page.DiskGrow.IsChecked = false);
        bench.AssertWritten(() => page.DiskRebuild.IsChecked = true);
        bench.AssertWritten(() => page.ArchivePath.Text = @"D:\a.wsl");
        bench.AssertWritten(() => page.WslName.Text = "Postes");
        bench.AssertWritten(() => page.WslUser.Text = "marie");
        bench.AssertWritten(() => page.WslIcon.Text = @"{preset}\logo.ico");
        bench.AssertWritten(() => Select(page.WslSystemd, true));
        bench.AssertWritten(() => page.WslAskAccount.IsChecked = false);
        bench.AssertWritten(() => page.HasContent.IsChecked = true);
        bench.AssertWritten(() => Select(page.ContentFormat, LinuxContentFormat.Zip));
        bench.AssertWritten(() => page.ContentPath.Text = @"D:\contenu.zip");
        bench.AssertWritten(() => page.ContentSplit.Text = "4000");
        bench.AssertWritten(() => page.ContentNetwork.IsChecked = true);
        bench.AssertWritten(() => page.Variants.Add(["ubuntu-server"]));
        bench.AssertWritten(() => page.Generalize.IsChecked = false);

        var output = bench.Output;
        Assert.Equal((false, @"D:\a.iso", "POSTES", false), (output.Iso.Enabled, output.Iso.Path, output.Iso.Label, output.Iso.Check));
        Assert.Equal((LinuxCompression.Zstd, true, false), (output.Compression, output.Compact, output.Generalize));
        Assert.Equal((@"D:\a.vhdx", 40, LinuxDiskBoot.Uefi, LinuxDiskPartitions.Install, "xfs", 2048, false, true), (output.Disk.Path, output.Disk.Gigabytes, output.Disk.Boot, output.Disk.Partitions, output.Disk.FileSystem, output.Disk.SwapMegabytes, output.Disk.Grow, output.Disk.Rebuild));
        var wsl = output.Archive.Wsl;
        Assert.Equal((@"D:\a.wsl", "Postes", "marie", @"{preset}\logo.ico", true, false), (output.Archive.Path, wsl.Name, wsl.User, wsl.Icon, wsl.Systemd, wsl.AskAccount));
        Assert.Equal((true, LinuxContentFormat.Zip, @"D:\contenu.zip", 4000, true), (output.Content.Enabled, output.Content.Format, output.Content.Path, output.Content.SplitMegabytes, output.Content.NetworkOnly));
        Assert.Equal(["ubuntu-server"], output.Variants);
        Assert.Contains(page.Variants.Choices, c => c.Value == "ubuntu-server");
    });

    [Fact]
    public void Formats_are_ticked_and_the_last_one_ends_the_result() => UiThread.Run(async () =>
    {
        using var bench = new Bench();
        var page = await bench.OpenAsync();
        page.HasDisk.IsChecked = true;
        Assert.Equal(["qcow2"], Ticked(page));

        Tick(page, "VHDX", true);
        Tick(page, "qcow2", false);
        Tick(page, "Brut", true);
        Assert.Equal((LinuxDiskFormat.Vhdx, LinuxDiskFormat.Raw), (bench.Output.Disk.Format, Assert.Single(bench.Output.Disk.MoreFormats)));

        Tick(page, "VHDX", false);
        Tick(page, "Brut", false);
        Assert.False(page.HasDisk.IsChecked);
        Assert.Equal(["Brut"], Ticked(page));

        page.HasArchive.IsChecked = true;
        Assert.False(page.IsWsl);
        page.ArchiveFormats.Single(f => f.Label == "WSL").IsChecked = true;
        Assert.True(page.IsWsl);
        Assert.Equal([LinuxArchiveFormat.TarGz, LinuxArchiveFormat.Wsl], bench.Output.Archive.Formats);
    });

    [Fact]
    public void Only_what_the_image_allows_is_shown() => UiThread.Run(async () =>
    {
        using var bench = new Bench();
        var page = await bench.OpenAsync();
        Assert.Equal((true, true, false, false), (page.IsNewDisk, page.IsSimple, page.HasPassphrase, page.HasSystems));
        Assert.True(page.HasIsoSource);

        bench.Session.LinuxImage = new LinuxImageInfo { Kind = LinuxImageKind.Disk };
        bench.Session.SourcePath = @"D:\nuage.qcow2";
        Assert.Equal((false, false, true, true), (page.IsNewDisk, page.IsSimple, page.HasPassphrase, page.HasSystems));
        Assert.False(page.HasIsoSource);
        page.DiskRebuild.IsChecked = true;
        Assert.True(page.IsSimple);
        Select(page.DiskPartitions, LinuxDiskPartitions.Install);
        Assert.False(page.IsSimple);
    });

    [Fact]
    public void Compression_is_shown_once_where_it_serves() => UiThread.Run(async () =>
    {
        using var bench = new Bench();
        var page = await bench.OpenAsync();
        page.HasArchive.IsChecked = true;
        Tick(page.ArchiveFormats, "squashfs", true);
        Assert.False(page.HasArchiveCompression);

        page.HasIso.IsChecked = false;
        Assert.True(page.HasArchiveCompression);
        Tick(page.ArchiveFormats, "squashfs", false);
        Assert.False(page.HasArchiveCompression);

        page.HasArchive.IsChecked = false;
        bench.Session.LinuxImage = new LinuxImageInfo { Kind = LinuxImageKind.RootFileSystem, Layers = [new("racine", 0, 1000)] };
        bench.Session.SourcePath = @"D:\racine.squashfs";
        Assert.True(page.HasArchiveCompression);
        page.HasDisk.IsChecked = true;
        Assert.False(page.HasArchiveCompression);
    });

    [Fact]
    public void Browsing_proposes_the_extension_of_the_first_format() => UiThread.Run(async () =>
    {
        using var bench = new Bench();
        var page = await bench.OpenAsync();
        var dialogs = bench.Host.Dialogs;
        page.HasDisk.IsChecked = true;
        Tick(page.DiskFormats, "VHDX", true);
        Tick(page.DiskFormats, "qcow2", false);
        page.DiskPath.ActionCommand!.Execute(null);
        Assert.Equal(("Disque (*.vhdx)|*.vhdx", "Postes.vhdx"), dialogs.LastSave);
        page.HasArchive.IsChecked = true;
        page.ArchivePath.ActionCommand!.Execute(null);
        Assert.Equal(("Archive (*.tar.gz)|*.tar.gz", "Postes.tar.gz"), dialogs.LastSave);
    });

    [Fact]
    public void The_key_starts_from_what_was_built() => UiThread.Run(async () =>
    {
        using var bench = new Bench();
        var page = await bench.OpenAsync();
        page.IsoLabel.Text = "POSTES";
        page.CreateUsbKeyCommand.Execute(null);
        Assert.Equal((null, null), bench.Key.Calls[^1]);

        page.HasDisk.IsChecked = true;
        Tick(page.DiskFormats, "Brut", true);
        page.DiskPath.Text = @"D:\poste.raw";
        bench.Session.LinuxImage = new LinuxImageInfo { Kind = LinuxImageKind.RootFileSystem, Label = "UBUNTU", Layers = [new("racine", 0, 1000)] };
        bench.Files.AddFile(@"D:\poste.raw", "");
        page.CreateUsbKeyCommand.Execute(null);
        Assert.Equal((@"D:\poste.raw", "POSTES"), bench.Key.Calls[^1]);

        page.IsoPath.Text = @"D:\postes.iso";
        bench.Files.AddFile(@"D:\postes.iso", "");
        page.CreateUsbKeyCommand.Execute(null);
        Assert.Equal((@"D:\postes.iso", "POSTES"), bench.Key.Calls[^1]);
    });

    [Fact]
    public void Remarks_stand_next_to_their_field() => UiThread.Run(async () =>
    {
        using var bench = new Bench();
        var page = await bench.OpenAsync();
        page.HasDisk.IsChecked = true;
        page.DiskSize.Text = "1";
        page.IsoLabel.Text = "ÉTIQUETTE";
        await page.Inspection;

        Assert.Equal(IssueSeverity.Error, page.DiskSize.Issue?.Severity);
        Assert.Equal(IssueSeverity.Warning, page.HasDisk.Issue?.Severity);
        Assert.Equal(IssueSeverity.Error, page.IsoLabel.Issue?.Severity);
    });

    private static IEnumerable<string> Ticked(LinuxOutputViewModel page) => page.DiskFormats.Where(f => f.IsChecked).Select(f => f.Label);

    private static void Tick(LinuxOutputViewModel page, string label, bool isChecked) => Tick(page.DiskFormats, label, isChecked);

    private static void Tick(IReadOnlyList<LinuxFormatCheck> formats, string label, bool isChecked) => formats.Single(f => f.Label == label).IsChecked = isChecked;

    private static void Select(InstallChoice choice, object value) => choice.Selected = choice.Choices.Single(c => Equals(c.Value, value));

    private sealed class Bench : IDisposable
    {
        public Bench()
        {
            Host = new TestHost(s => s.AddSingleton<IPlanInputs>(new InMemoryPlanInputs()).AddSingleton<IFileSystem>(Files).AddSingleton<IUsbKeyDialog>(Key));
            Session.LoadPreset(new Preset { Name = "Postes", System = PresetSystem.Linux }, @"C:\Presets\postes.ntlike.json");
            Session.LinuxImage = LinuxSamples.UbuntuServer();
            Session.SourcePath = @"D:\ubuntu.iso";
            Session.IsDirty = false;
        }

        public TestHost Host { get; }

        public FakeFileSystem Files { get; } = new();

        public FakeUsbKeyDialog Key { get; } = new();

        public Ntlike.App.Services.ProjectSession Session => Host.Session;

        public LinuxOutputOptions Output => Session.Preset.Linux.Output;

        public async Task<LinuxOutputViewModel> OpenAsync()
        {
            var page = Host.Get<LinuxOutputViewModel>();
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
