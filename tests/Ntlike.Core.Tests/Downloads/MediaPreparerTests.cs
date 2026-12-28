using Ntlike.Core.Downloads;
using Ntlike.Core.Imaging;
using Ntlike.Core.Tests.Dism;

namespace Ntlike.Core.Tests.Downloads;

public sealed class MediaPreparerTests : IDisposable
{
    private readonly DownloadSandbox _sandbox = new();
    private readonly MediaDism _dism = new();
    private readonly string _esd;
    private readonly string _media;

    public MediaPreparerTests()
    {
        _esd = _sandbox.At("w.esd");
        _media = _sandbox.At("w");
        File.WriteAllBytes(_esd, DownloadSandbox.Wim());
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_sandbox.Folder, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        _sandbox.Dispose();
    }

    [Fact]
    public async Task Media_is_built_with_the_expected_commands()
    {
        var progress = new RecordingProgress<PreparationProgress>();
        await new MediaPreparer(_dism).PrepareAsync(_esd, _media, progress);

        var work = _media + ".preparation";
        var boot = Path.Combine(work, "sources", "boot.wim");
        var install = Path.Combine(work, "sources", "install.wim");
        Assert.Equal(
            [
                $"/Apply-Image {Option("ImageFile", _esd)} /Index:1 {Option("ApplyDir", work)}",
                $"/Export-Image {Option("SourceImageFile", _esd)} /SourceIndex:2 {Option("DestinationImageFile", boot)} /Compress:max /CheckIntegrity",
                $"/Export-Image {Option("SourceImageFile", _esd)} /SourceIndex:3 {Option("DestinationImageFile", boot)} /Compress:max /Bootable /CheckIntegrity",
                $"/Export-Image {Option("SourceImageFile", _esd)} /SourceIndex:4 {Option("DestinationImageFile", install)} /Compress:max /CheckIntegrity",
                $"/Export-Image {Option("SourceImageFile", _esd)} /SourceIndex:5 {Option("DestinationImageFile", install)} /Compress:max /CheckIntegrity",
            ],
            _dism.Commands);
        Assert.True(File.Exists(Path.Combine(_media, "setup.exe")));
        Assert.True(File.Exists(Path.Combine(_media, "sources", "install.wim")));
        Assert.False(Directory.Exists(work));

        var percents = progress.Values.Select(p => p.Percent).ToList();
        Assert.Equal(percents.Order(), percents);
        Assert.Equal(100, percents[^1]);
        Assert.Contains(progress.Values, p => p.Step == "Éditions (1 sur 2)");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public async Task Cancelling_removes_the_partial_folder(int command)
    {
        using var stop = new CancellationTokenSource();
        _dism.Before = n =>
        {
            if (n == command)
            {
                stop.Cancel();
            }
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new MediaPreparer(_dism).PrepareAsync(_esd, _media, null, stop.Token));
        Assert.Equal([_esd], Directory.EnumerateFileSystemEntries(_sandbox.Folder));
    }

    [Fact]
    public async Task Dism_failure_is_explained_and_cleaned()
    {
        _dism.Before = _ => throw new DismException("échec", 87, "0x80070057", string.Empty);
        var error = await Assert.ThrowsAsync<DownloadException>(() => new MediaPreparer(_dism).PrepareAsync(_esd, _media));
        Assert.Equal("DISM n'a pas pu préparer l'image (0x80070057).", error.Message);
        Assert.Equal([_esd], Directory.EnumerateFileSystemEntries(_sandbox.Folder));
    }

    /// <summary>Le nettoyage rend la place : elle se mesure avant lui.</summary>
    [Theory]
    [InlineData(5, "5", 333)]
    [InlineData(-2147024784, "0x80070070", 733)]
    [InlineData(112, "112", 733)]
    [InlineData(112, null, null)]
    public async Task A_disk_filled_by_the_preparation_is_named(int exitCode, string? errorCode, int? freeMegabytes)
    {
        _dism.Before = _ => throw new DismException("échec", exitCode, errorCode, string.Empty);
        var preparer = new MediaPreparer(_dism)
        {
            FreeSpace = _ => (Directory.Exists(_media + MediaPreparer.WorkExtension) ? freeMegabytes : 733) * 1024L * 1024,
        };

        var error = await Assert.ThrowsAsync<DownloadException>(() => preparer.PrepareAsync(_esd, _media));

        Assert.Equal(DownloadErrorKind.DiskFull, error.Kind);
        Assert.Equal("Le disque est plein : libérez de la place, puis relancez la préparation.", error.Message);
        Assert.Equal([_esd], Directory.EnumerateFileSystemEntries(_sandbox.Folder));
    }

    [Fact]
    public async Task Folder_created_during_preparation_is_not_replaced_without_permission()
    {
        var existing = Path.Combine(_media, "keep.txt");
        _dism.Before = command =>
        {
            if (command == 5)
            {
                Directory.CreateDirectory(_media);
                File.WriteAllText(existing, "original");
            }
        };

        await FailsAsync(DownloadErrorKind.Preparation);

        Assert.Equal("original", File.ReadAllText(existing));
        Assert.False(Directory.Exists(_media + MediaPreparer.WorkExtension));
    }

    [Theory]
    [InlineData("boot.wim")]
    [InlineData("install.wim")]
    public async Task An_empty_export_cannot_replace_the_previous_installation(string name)
    {
        Directory.CreateDirectory(_media);
        var existing = Path.Combine(_media, "keep.txt");
        File.WriteAllText(existing, "original");
        _dism.Before = command =>
        {
            if (command == 5)
            {
                File.WriteAllBytes(Path.Combine(_media + MediaPreparer.WorkExtension, "sources", name), []);
            }
        };

        var error = await Assert.ThrowsAsync<DownloadException>(() => new MediaPreparer(_dism).PrepareAsync(_esd, _media, replace: true));

        Assert.Equal(DownloadErrorKind.Preparation, error.Kind);
        Assert.Equal("original", File.ReadAllText(existing));
        Assert.False(Directory.Exists(_media + MediaPreparer.WorkExtension));
    }

    [Theory]
    [InlineData("")]
    [InlineData(MediaPreparer.WorkExtension)]
    [InlineData(MediaPreparer.ReplacedExtension)]
    public async Task Source_inside_a_folder_that_would_be_deleted_is_preserved(string suffix)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_media + suffix, "sub"));
        var source = Path.Combine(folder.FullName, "..", "source.esd");
        File.Copy(_esd, source);

        var error = await Assert.ThrowsAsync<DownloadException>(() => new MediaPreparer(_dism).PrepareAsync(source, _media, replace: true));

        Assert.Equal(DownloadErrorKind.Preparation, error.Kind);
        Assert.Empty(_dism.Commands);
        Assert.Equal(File.ReadAllBytes(_esd), File.ReadAllBytes(source));
    }

    [Fact]
    public async Task Source_at_the_lock_path_is_not_opened_for_deletion()
    {
        var source = _media + MediaPreparer.WorkExtension + ".verrou";
        File.Copy(_esd, source);

        var error = await Assert.ThrowsAsync<DownloadException>(() => new MediaPreparer(_dism).PrepareAsync(source, _media));

        Assert.Equal(DownloadErrorKind.Preparation, error.Kind);
        Assert.Equal(File.ReadAllBytes(_esd), File.ReadAllBytes(source));
        Assert.Empty(_dism.Commands);
    }

    [Fact]
    public async Task First_installation_leaves_a_previous_backup_alone()
    {
        var backup = Directory.CreateDirectory(_media + MediaPreparer.ReplacedExtension);
        var existing = Path.Combine(backup.FullName, "keep.txt");
        File.WriteAllText(existing, "original");

        await new MediaPreparer(_dism).PrepareAsync(_esd, _media);

        Assert.Equal("original", File.ReadAllText(existing));
        Assert.True(File.Exists(Path.Combine(_media, "sources", "install.wim")));
    }

    [Fact]
    public async Task Replacement_cut_between_its_two_renames_leaves_no_hidden_backup()
    {
        Directory.CreateDirectory(_media + MediaPreparer.ReplacedExtension);

        await new MediaPreparer(_dism).PrepareAsync(_esd, _media, replace: true);

        Assert.True(File.Exists(Path.Combine(_media, "sources", "install.wim")));
        Assert.False(Directory.Exists(_media + MediaPreparer.ReplacedExtension));
    }

    [Fact]
    public async Task Invalid_input_does_not_clean_a_work_folder_that_was_never_claimed()
    {
        var leftover = Directory.CreateDirectory(_media + MediaPreparer.WorkExtension);
        var existing = Path.Combine(leftover.FullName, "keep.txt");
        File.WriteAllText(existing, "original");
        _dism.Images.Clear();

        await FailsAsync(DownloadErrorKind.Preparation);

        Assert.Equal("original", File.ReadAllText(existing));
    }

    [Fact]
    public async Task Replacement_accepts_a_trailing_separator_and_keeps_staging_outside_the_target()
    {
        Directory.CreateDirectory(_media);
        File.WriteAllText(Path.Combine(_media, "old.txt"), "old");

        await new MediaPreparer(_dism).PrepareAsync(_esd, _media + Path.DirectorySeparatorChar, replace: true);

        Assert.True(File.Exists(Path.Combine(_media, "sources", "install.wim")));
        Assert.False(File.Exists(Path.Combine(_media, "old.txt")));
        Assert.False(Directory.Exists(_media + MediaPreparer.ReplacedExtension));
    }

    [Fact]
    public async Task Leftover_of_an_interrupted_preparation_is_replaced()
    {
        var leftover = Path.Combine(_media + ".preparation", "sources");
        Directory.CreateDirectory(leftover);
        await File.WriteAllTextAsync(Path.Combine(leftover, "install.wim"), "ancien");
        await new MediaPreparer(_dism).PrepareAsync(_esd, _media);
        Assert.Equal("xx", await File.ReadAllTextAsync(Path.Combine(_media, "sources", "install.wim")));
    }

    [Fact]
    public async Task Other_files_are_refused()
    {
        _dism.Images.RemoveRange(3, 2);
        await FailsAsync(DownloadErrorKind.Preparation);
        await File.WriteAllBytesAsync(_esd, DownloadSandbox.Wim("<WIM><ESD><ENCRYPTED/></ESD></WIM>"));
        await FailsAsync(DownloadErrorKind.Encrypted);
        Directory.CreateDirectory(_media);
        await FailsAsync(DownloadErrorKind.Preparation);
        Assert.Empty(_dism.Commands);
    }

    [Fact]
    public void Files_are_identified_by_their_content()
    {
        Assert.Equal(WindowsImageFileKind.Wim, WindowsImageFile.Identify(_esd));
        Assert.Equal(WindowsImageFileKind.EncryptedEsd, Identify(DownloadSandbox.Wim("<ENCRYPTED>1</ENCRYPTED>")));
        Assert.Equal(WindowsImageFileKind.Iso, Identify(DownloadSandbox.Iso()));
        Assert.Equal(WindowsImageFileKind.Unknown, Identify(DownloadSandbox.RandomBytes(100_000)));
        Assert.Equal(WindowsImageFileKind.Unknown, Identify([]));

        WindowsImageFileKind Identify(byte[] content)
        {
            var path = _sandbox.At("x");
            File.WriteAllBytes(path, content);
            return WindowsImageFile.Identify(path);
        }
    }

    private static string Option(string name, string value) => Ntlike.Core.Utilities.CommandLine.Option(name, value);

    private async Task FailsAsync(DownloadErrorKind kind)
    {
        var error = await Assert.ThrowsAsync<DownloadException>(() => new MediaPreparer(_dism).PrepareAsync(_esd, _media));
        Assert.Equal(kind, error.Kind);
    }
}
