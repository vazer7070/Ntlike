using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Linux.Install;
using Ntlike.App.ViewModels.Linux.Rows;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Linux;

public sealed class LinuxInstallViewModelTests
{
    [Fact]
    public void Opening_changes_nothing_and_every_property_is_written_at_once() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var page = await bench.OpenAsync<LinuxInstallViewModel>();
        Assert.False(bench.TakeDirty());
        var install = bench.Linux.Install;

        page.IsEnabled.IsChecked = true;
        page.Unattended.IsChecked = false;
        page.KeepManual.IsChecked = false;
        page.ThirdParty.IsChecked = true;
        page.Oem.IsChecked = true;
        page.KeepExisting.IsChecked = true;
        page.Tpm.IsChecked = true;
        page.EraseDisk.IsChecked = true;
        page.RemovableBootloader.IsChecked = true;
        page.Variant.Field.Text = "ubuntu-desktop";
        page.Mirror.Text = "http://m.exemple.fr/ubuntu";
        page.Proxy.Text = "http://p:3128";
        page.Disk.Field.Text = "ssd";
        page.FileSystem.Field.Text = "xfs";
        page.Swap.Text = "2 Go";
        page.VolumeGroup.Text = "vg0";
        page.Efi.Text = "300";
        page.Boot.Text = "0";
        page.Bootloader.Field.Text = "none";
        page.AnswerFile.Text = @"{preset}\a.yaml";
        page.Extra.Field.Text = "a: 1\r\nb: 2";
        page.CommandsBefore.Field.Text = "echo a\r\necho b";
        page.CommandsAfter.Field.Text = "echo c";
        page.Questions.Add(["network"]);
        page.MoreDisks.Add(["/dev/sdb"]);
        page.RemoveFromMedia.Add(["samba*"]);
        Pick(page.End, LinuxInstallEnd.Wait);
        Pick(page.Updates, false);
        Pick(page.Offline, true);
        Pick(page.Raid, LinuxRaid.Raid1);
        Pick(page.Firmware, LinuxFirmware.Uefi);
        Pick(page.Layout, LinuxDiskLayout.Lvm);

        Assert.True(install is { Enabled: true, Unattended: false, KeepManual: false, ThirdParty: true, Oem: true, KeepExisting: true, Tpm: true, EraseDisk: true, RemovableBootloader: true });
        Assert.True(install is { Variant: "ubuntu-desktop", Mirror: "http://m.exemple.fr/ubuntu", Proxy: "http://p:3128", Disk: "ssd", FileSystem: "xfs", SwapMegabytes: 2048, VolumeGroup: "vg0", EfiMegabytes: 300, BootMegabytes: 0 });
        Assert.True(install is { Bootloader: "none", AnswerFile: @"{preset}\a.yaml", Extra: "a: 1\nb: 2", End: LinuxInstallEnd.Wait, Updates: false, Offline: true, Raid: LinuxRaid.Raid1, Firmware: LinuxFirmware.Uefi, Layout: LinuxDiskLayout.Lvm });
        Assert.Equal(["echo a", "echo b"], install.CommandsBefore);
        Assert.Equal(["echo c"], install.CommandsAfter);
        Assert.Equal(["network"], install.Questions);
        Assert.Equal(["/dev/sdb"], install.MoreDisks);
        Assert.Equal(["samba*"], install.RemoveFromMedia);
        Assert.True(bench.TakeDirty());

        page.Mirror.Text = string.Empty;
        page.Disk.Field.Text = string.Empty;
        Assert.Null(install.Mirror);
        Assert.Equal("largest", install.Disk);
    });

    [Fact]
    public void Secrets_are_protected_and_never_shown() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var page = await bench.OpenAsync<LinuxInstallViewModel>();

        page.DiskPassphrase.Input.Text = "phrase secrete";
        page.RecoveryPassphrase.Input.Text = "secours";

        Assert.Equal(SecretStorage.Protected, bench.Linux.Install.DiskPassphrase?.Storage);
        Assert.Equal(SecretStorage.Protected, bench.Linux.Install.RecoveryPassphrase?.Storage);
        page.SelectedTab = 4;
        await page.Inspection;
        Assert.DoesNotContain("phrase secrete", page.Preview.Text);
        Assert.DoesNotContain("secours", page.Preview.Text);
    });

    [Fact]
    public void Partitions_are_edited_moved_and_checked() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var page = await bench.OpenAsync<LinuxInstallViewModel>();
        Pick(page.Layout, LinuxDiskLayout.Custom);
        Assert.True(page.IsCustom);

        page.Partitions.AddCommand.Execute(null);
        var list = bench.Linux.Install.Partitions;
        Assert.Equal(["/", "/home"], list.Select(p => p.Mount));
        page.Partitions.AddCommand.Execute(null);
        var row = page.Partitions.Rows[2];
        row.Mount = " /srv ";
        row.Size = "1,5 Go";
        row.FileSystem = "btrfs";
        row.Label = "donnees";
        row.Options = "noatime";
        row.VolumeName = "srv";
        row.Disk = "2";
        row.Lvm = "yes";
        row.Device = "3";
        row.Keep = true;
        Assert.True(list[2] is { Mount: "/srv", Megabytes: 1536, FileSystem: "btrfs", Label: "donnees", Options: "noatime", Name: "srv", Disk: 2, Lvm: true, Device: "3", Keep: true });

        row.Size = "beaucoup";
        Assert.True(row.IsSizeInvalid);
        Assert.Equal(1536, list[2].Megabytes);
        row.Size = string.Empty;
        Assert.Null(list[2].Megabytes);

        // Ce qui est tapé reste dans le champ, une espace à la fin comprise ; le preset garde la valeur nette.
        (row.Label, row.Options, row.Device, row.VolumeName) = ("mes ", "noatime, ", "/dev/disk ", "srv ");
        Assert.Equal(("mes ", "noatime, ", "/dev/disk ", "srv "), (row.Label, row.Options, row.Device, row.VolumeName));
        Assert.True(list[2] is { Label: "mes", Options: "noatime,", Device: "/dev/disk", Name: "srv" });

        // Un numéro illisible laisse la partition sur son disque.
        row.Disk = "0";
        Assert.True(row.IsDiskInvalid);
        Assert.Equal(2, list[2].Disk);
        row.Disk = "3";
        Assert.False(row.IsDiskInvalid);
        Assert.Equal(3, list[2].Disk);
        row.Disk = string.Empty;
        Assert.False(row.IsDiskInvalid);
        Assert.Equal(1, list[2].Disk);

        page.Partitions.MoveUpCommand.Execute(row);
        Assert.Equal(["/", "/srv", "/home"], list.Select(p => p.Mount));
        Assert.Same(row, page.Partitions.Rows[1]);
        Assert.False(page.Partitions.MoveUpCommand.CanExecute(page.Partitions.Rows[0]));
        Assert.False(page.Partitions.MoveDownCommand.CanExecute(page.Partitions.Rows[2]));
        Assert.True(page.Partitions.MoveDownCommand.CanExecute(row));
        page.Partitions.MoveUpCommand.Execute(page.Partitions.Rows[0]);
        page.Partitions.MoveDownCommand.Execute(page.Partitions.Rows[2]);
        Assert.Equal(["/", "/srv", "/home"], list.Select(p => p.Mount));

        page.Partitions.Rows[0].Mount = "racine";
        await page.Inspection;
        Assert.Equal(IssueSeverity.Error, page.Partitions.Rows[0].Issue?.Severity);
        Assert.Null(page.Partitions.Rows[2].Issue);
        page.Partitions.RemoveCommand.Execute(page.Partitions.Rows[0]);
        await page.Inspection;
        Assert.Equal(2, list.Count);
        Assert.NotNull(page.Partitions.Issue);
    });

    [Fact]
    public void The_bar_shows_the_disks_as_they_will_be()
    {
        var simple = Assert.Single(LinuxDiskBarViewModel.Of(new LinuxInstallOptions { SwapMegabytes = 2048 }));
        Assert.Equal("Le plus grand disque", simple.Title);
        Assert.Equal([("BIOS", ""), ("EFI", "512 Mo"), ("Échange", "2 Go"), ("/", "Le reste")], simple.Parts.Select(p => (p.Title, p.Size)));

        var raid = Assert.Single(LinuxDiskBarViewModel.Of(new LinuxInstallOptions { MoreDisks = { "/dev/sdb" }, Raid = LinuxRaid.Raid1 }));
        Assert.Equal("RAID 1 : Le plus grand disque + /dev/sdb", raid.Title);

        var custom = new LinuxInstallOptions { Layout = LinuxDiskLayout.Custom, MoreDisks = { "ssd" }, Partitions = { new() { Mount = "/", Megabytes = 1536 }, new() { Mount = "/srv", Disk = 2, Device = "1", Keep = true } } };
        var bars = LinuxDiskBarViewModel.Of(custom);
        Assert.Equal(2, bars.Count);
        Assert.Contains(bars[1].Parts, p => p is { Title: "/srv", IsKept: true });
        Assert.Contains(bars[0].Parts, p => p is { Title: "/", Size: "1,5 Go" });

        Assert.Empty(LinuxDiskBarViewModel.Of(new LinuxInstallOptions { Layout = LinuxDiskLayout.Ask }));

        var encrypted = new LinuxInstallOptions { DiskPassphrase = new() { Storage = SecretStorage.Prompt }, Layout = LinuxDiskLayout.Custom, Partitions = { new() { Mount = "/", Megabytes = 9000 }, new() { Mount = "/srv", Lvm = false } } };
        Assert.Equal("ext4, chiffré", LinuxDiskBarViewModel.Of(encrypted)[0].Parts.Single(p => p.Title == "/srv").ToolTip);
        Assert.Equal("ext4, LVM, chiffré", LinuxDiskBarViewModel.Of(encrypted, LinuxInstaller.DebianInstaller)[0].Parts.Single(p => p.Title == "/srv").ToolTip);
        Assert.All(LinuxDiskBarViewModel.Of(new LinuxInstallOptions { Layout = LinuxDiskLayout.Lvm })[0].Parts.Where(p => p.Title == "/"), p => Assert.True(p.IsLogical));
    }

    [Fact]
    public void Other_installations_have_their_own_fields() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var page = await bench.OpenAsync<LinuxInstallViewModel>();
        page.Profiles.Actions[0].Command.Execute(null);
        var row = Assert.IsType<LinuxRowViewModel>(Assert.Single(page.Profiles.Items));
        var fields = row.Fields.OfType<TextFieldViewModel>().ToList();
        var choices = row.Fields.OfType<InstallChoice>().ToList();
        var partitions = Assert.Single(row.Fields.OfType<LinuxPartitionsViewModel>());
        Assert.False(partitions.IsVisible);

        fields[0].Text = "Salle";
        fields[1].Text = "salle-1";
        row.Fields.OfType<RowSuggestion>().First().Field.Text = "minimal";
        row.Fields.OfType<RowSuggestion>().ElementAt(1).Field.Text = "ssd";
        row.Fields.OfType<RowSuggestion>().ElementAt(2).Field.Text = "xfs";
        Pick(choices[0], LinuxDiskLayout.Custom);
        Pick(choices[1], LinuxInstallEnd.ShutDown);
        Assert.True(partitions.IsVisible);
        partitions.AddCommand.Execute(null);
        row.Fields.OfType<RowBlock>().Single().Field.Text = "a: 1";
        fields[2].Text = @"C:\a.yaml";

        var profile = Assert.Single(bench.Linux.Install.Profiles);
        Assert.True(profile is { Name: "Salle", HostName: "salle-1", Variant: "minimal", Disk: "ssd", FileSystem: "xfs", Layout: LinuxDiskLayout.Custom, End: LinuxInstallEnd.ShutDown, Extra: "a: 1", AnswerFile: @"C:\a.yaml" });
        Assert.Equal(2, profile.Partitions.Count);
        Assert.Equal("Le plus grand SSD", row.Kind);
        Assert.Equal("minimal", row.Extra);

        // La table remplie sert encore quand le partitionnement est celui de l'installation principale.
        Pick(choices[0], null);
        Assert.Null(profile.Layout);
        Assert.True(partitions.IsVisible);
        Pick(choices[0], LinuxDiskLayout.Custom);
        await page.Inspection;
        Assert.Null(fields[1].Issue);

        fields[1].Text = "salle_1";
        await page.Inspection;
        Assert.Equal(IssueSeverity.Error, fields[1].Issue?.Severity);
    });

    [Fact]
    public void The_preview_follows_the_preset_and_the_format() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench(withImage: false);
        var page = await bench.OpenAsync<LinuxInstallViewModel>();
        Assert.Null(page.Preview.Text);

        page.SelectedTab = 4;
        await page.Inspection;
        Assert.StartsWith("version: 1", page.Preview.Text, StringComparison.Ordinal);
        Assert.True(page.Preview.ShowFormats);
        Assert.False(page.Preview.HasSeveral);
        Assert.Null(page.Preview.Error);

        page.Extra.Field.Text = "apt: [";
        await page.Inspection;
        Assert.StartsWith("Ligne ", page.Preview.Error, StringComparison.Ordinal);
        Assert.NotNull(page.Preview.Text);
        page.Extra.Field.Text = string.Empty;

        page.Preview.Format = Ntlike.Core.Linux.Images.LinuxInstaller.DebianInstaller;
        await page.Inspection;
        Assert.Contains("d-i ", page.Preview.Text, StringComparison.Ordinal);

        bench.Linux.Install.Profiles.Add(new LinuxInstallProfile { Name = "Salle", Disk = "/dev/sdz" });
        page.Mirror.Text = "http://miroir.exemple.fr/debian";
        await page.Inspection;
        Assert.Contains("miroir.exemple.fr", page.Preview.Text, StringComparison.Ordinal);
        Assert.True(page.Preview.HasSeveral);
        page.Preview.File = page.Preview.Files[1];
        Assert.Contains("/dev/sdz", page.Preview.Text, StringComparison.Ordinal);
        page.Preview.CopyCommand.Execute(null);
        Assert.False(bench.Linux.Install.Enabled);
    });

    [Fact]
    public void An_image_offers_its_variants_and_one_without_answers_says_so() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench(withImage: false);
        bench.Session.SourcePath = @"D:\ISO\serveur.iso";
        bench.Session.LinuxImage = LinuxSamples.UbuntuServer();
        var page = await bench.OpenAsync<LinuxInstallViewModel>();
        Assert.Contains(page.Variant.Choices, c => c.Value == "ubuntu-server-minimal");

        bench.Session.LinuxImage = LinuxSamples.AlmaLinux() with { Installer = Ntlike.Core.Linux.Images.LinuxInstaller.Calamares };
        page.SelectedTab = 4;
        await page.Inspection;
        Assert.NotNull(page.Preview.Error);
        Assert.Null(page.Preview.Text);
        Assert.False(page.Preview.SaveCommand.CanExecute(null));
    });

    [Fact]
    public void Another_preset_is_shown_at_once() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var page = await bench.OpenAsync<LinuxInstallViewModel>();
        var preset = new Preset { System = PresetSystem.Linux };
        preset.Linux.Install.Layout = LinuxDiskLayout.Custom;
        preset.Linux.Install.Partitions.Add(new() { Mount = "/", Options = "noatime" });
        preset.Linux.Install.Mirror = "http://autre";

        bench.Session.LoadPreset(preset, null);
        await page.Inspection;

        Assert.Equal("http://autre", page.Mirror.Text);
        Assert.Equal(LinuxDiskLayout.Custom, page.Layout.Selected?.Value);
        Assert.True(Assert.Single(page.Partitions.Rows).IsExpanded);
    });

    private static void Pick(InstallChoice choice, object? value) => choice.Selected = choice.Choices.Single(c => Equals(c.Value, value));
}
