using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Usb;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Finish;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Downloads;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Usb;
using Ntlike.Core.Downloads;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Media.Usb;
using Ntlike.Core.Planning;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Usb;

/// <summary>Boîte « Clé USB » avec le vrai planificateur et le vrai moteur ; disques, processus et fichiers simulés.</summary>
public class UsbKeyViewModelTests
{
    private const string Iso = @"D:\ISO\Win11.iso";

    [Fact]
    public void Opening_ShowsTheKeysAndSelectsTheOnlyOne() => UiThread.Run(async () =>
    {
        using var bench = new UsbBench(UsbDisks.Windows, UsbDisks.Key, UsbDisks.Internal);

        var box = await bench.OpenAsync();

        Assert.Equal(["SanDisk Ultra"], box.Disks.Select(d => d.Name));
        Assert.Equal(("USB, n° 2", "28,7 Go", "E: DONNEES (FAT32, 10,0 Go utilisés)"), (box.Disks[0].BusText, box.Disks[0].SizeText, box.Disks[0].Contents));
        Assert.Same(box.Disks[0], box.SelectedDisk);
        Assert.Equal((Iso, UsbKeyLayout.MbrFat32), (box.Source, box.Layout));
        Assert.Null(box.EmptyText);
        Assert.Empty(box.Issues);
        Assert.True(box.CreateCommand.CanExecute(null));
        Assert.False(box.CancelCommand.CanExecute(null));
    });

    [Fact]
    public void Loader_IsOfferedForWindowsOnly_AndGoesToThePlan() => UiThread.Run(async () =>
    {
        using var bench = new UsbBench(UsbDisks.Windows, UsbDisks.Key);
        var box = await bench.OpenAsync();
        Assert.True(box.CanChooseLoader);
        Assert.Null(box.Loader);
        box.Loader = Ntlike.Core.Presets.IsoBootCertificate.Both;

        await box.CreateCommand.ExecuteAsync(null);

        Assert.Contains(box.Run!.Plan.Steps.SelectMany(s => s.Actions), a => a is Ntlike.Core.SecureBoot.SwitchBootLoaderAction { Choice: Ntlike.Core.Presets.IsoBootCertificate.Both });
        box.Layout = UsbKeyLayout.Raw;
        Assert.False(box.CanChooseLoader);
    });

    [Fact]
    public void OtherDisks_AppearOnRequest_AndTheOnesInUseCannotBeChosen() => UiThread.Run(async () =>
    {
        using var bench = new UsbBench(UsbDisks.Windows, UsbDisks.Key, UsbDisks.Internal);
        var box = await bench.OpenAsync();

        box.ShowAllDisks = true;

        Assert.Equal(["disque de Windows", null, "contient l'image"], box.Disks.Select(d => d.Blocker));
        Assert.Equal([false, true, false], box.Disks.Select(d => d.CanSelect));
        Assert.Equal("SanDisk Ultra", box.SelectedDisk?.Name);

        // L'image n'est plus sur le disque interne : il peut être choisi, avec un avertissement.
        box.Source = @"F:\Autre.iso";
        box.SelectedDisk = box.Disks[2];
        await box.Checking;
        Assert.Equal([UsbIssues.NotRemovable], box.Issues.Select(i => i.Code));
        Assert.True(box.CreateCommand.CanExecute(null));

        // L'image revient dessus : il n'est plus choisi.
        box.Source = Iso;
        Assert.Equal("SanDisk Ultra", box.SelectedDisk?.Name);
    });

    [Fact]
    public void LinuxImage_IsCopiedAsItIs_UnlessAskedOtherwise() => UiThread.Run(async () =>
    {
        using var bench = new UsbBench(UsbDisks.Key) { Linux = LinuxSamples.UbuntuServer() };
        var box = await bench.OpenAsync();
        Assert.Equal((UsbKeyLayout.Raw, false, true), (box.Layout, box.HasLabel, box.CanPersist));

        // Le choix reste, même pour une autre image.
        box.Layout = UsbKeyLayout.MbrFat32;
        box.IsPersistent = true;
        box.Source = @"D:\ISO\Autre.iso";
        await box.Checking;
        Assert.Equal((UsbKeyLayout.MbrFat32, true), (box.Layout, box.HasLabel));
    });

    [Fact]
    public void RawDisk_IsCopiedAsItIs() => UiThread.Run(async () =>
    {
        using var bench = new UsbBench(UsbDisks.Key);
        bench.Host.Files.AddFile(@"D:\poste.raw", "");
        var box = await bench.OpenAsync(@"D:\poste.raw");
        Assert.Equal(UsbKeyLayout.Raw, box.Layout);
    });

    [Fact]
    public void WindowsImage_KeepsItsPartitions() => UiThread.Run(async () =>
    {
        using var bench = new UsbBench(UsbDisks.Key) { Linux = LinuxSamples.UbuntuServer() };
        var box = await bench.OpenAsync();
        bench.Linux = null;
        box.Source = @"D:\ISO\Win11.iso ";
        box.Source = @"D:\ISO\Win10.iso";
        await box.Checking;
        Assert.Equal((UsbKeyLayout.MbrFat32, false), (box.Layout, box.CanPersist));
    });

    [Fact]
    public void SeveralKeys_NoneIsChosen() => UiThread.Run(async () =>
    {
        using var bench = new UsbBench(UsbDisks.Key, UsbDisks.Card);
        var box = await bench.OpenAsync();

        Assert.Equal(2, box.Disks.Count);
        Assert.Null(box.SelectedDisk);
        Assert.False(box.CreateCommand.CanExecute(null));
    });

    [Fact]
    public void EmptyList_AndReadingErrors_AreShown() => UiThread.Run(async () =>
    {
        using var bench = new UsbBench(UsbDisks.Windows);
        var box = await bench.OpenAsync();
        Assert.Equal("Aucune clé USB", box.EmptyText);

        bench.Reader.Error = "Lecture des disques refusée.";
        await box.RefreshCommand.ExecuteAsync(null);
        Assert.Equal((null, "Lecture des disques refusée."), (box.EmptyText, box.DiskError));

        bench.Reader.Error = null;
        bench.Reader.Disks = [UsbDisks.Key];
        await box.RefreshCommand.ExecuteAsync(null);
        Assert.Null(box.DiskError);
        Assert.NotNull(box.SelectedDisk);
    });

    [Fact]
    public void Refresh_KeepsTheChosenKey_WhenItsNumberChanges() => UiThread.Run(async () =>
    {
        using var bench = new UsbBench(UsbDisks.Key, UsbDisks.Card);
        var box = await bench.OpenAsync();
        box.SelectedDisk = box.Disks[1];

        bench.Reader.Disks = [UsbDisks.Key with { Number = 3 }, UsbDisks.Card with { Number = 2 }];
        await box.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(("Lecteur SD", 2), (box.SelectedDisk!.Name, box.SelectedDisk.Disk.Number));
    });

    [Fact]
    public void Sources_AreTheMediaOfTheWorkspace() => UiThread.Run(async () =>
    {
        using var bench = new UsbBench(UsbDisks.Key);
        var layout = new WorkspaceLayout(bench.Host.Workspace);
        bench.Host.Files.AddFile(layout.MediaDirectory + @"\sources\boot.wim");
        bench.Host.Files.AddFile(layout.OutputDirectory + @"\NetworkKit\Media\sources\boot.wim");
        bench.Host.Session.Preset.Output.IsoLabel = "Poste été";

        var box = await bench.OpenAsync(source: null, name: null);

        Assert.Equal([layout.MediaDirectory, layout.OutputDirectory + @"\NetworkKit\Media"], box.Sources);
        Assert.Equal((layout.MediaDirectory, UsbVolumeLabel.Suggest("Poste été")), (box.Source, box.Label));

        // Image d'une autre page : la première, avec son nom.
        box = await bench.OpenAsync(Iso, "Windows 11");
        Assert.Equal((3, Iso, UsbVolumeLabel.Suggest("Windows 11")), (box.Sources.Count, box.Source, box.Label));
    });

    [Fact]
    public void Browse_FillsTheSource() => UiThread.Run(async () =>
    {
        using var bench = new UsbBench(UsbDisks.Key);
        var box = await bench.OpenAsync(source: null, name: null);
        Assert.Equal(string.Empty, box.Source);
        Assert.False(box.CreateCommand.CanExecute(null));

        bench.Host.Dialogs.FilesToOpen.Enqueue(Iso);
        box.BrowseIsoCommand.Execute(null);
        Assert.Equal(Iso, box.Source);
        bench.Host.Dialogs.FoldersToOpen.Enqueue(@"D:\Support");
        box.BrowseFolderCommand.Execute(null);
        Assert.Equal(@"D:\Support", box.Source);
        box.BrowseFolderCommand.Execute(null);
        Assert.Equal(@"D:\Support", box.Source);
    });

    [Fact]
    public void Creation_IsConfirmedOnce_AndNamesTheDisk() => UiThread.Run(async () =>
    {
        using var bench = new UsbBench(UsbDisks.Key);
        var box = await bench.OpenAsync();
        bench.Host.Dialogs.ConfirmAnswer = false;

        await box.CreateCommand.ExecuteAsync(null);

        var question = Assert.Single(bench.Host.Dialogs.Messages);
        Assert.Equal("confirm", question.Kind);
        foreach (var text in new[] { "Effacer ce disque ?", "Disque 2", "SanDisk Ultra", "28,7 Go", "4C530001", "E:", "DONNEES" })
        {
            Assert.Contains(text, question.Message, StringComparison.Ordinal);
        }

        Assert.Null(bench.Runs.Current);
        Assert.Empty(bench.Host.Runner.Commands);

        bench.Host.Dialogs.ConfirmAnswer = true;
        await box.CreateCommand.ExecuteAsync(null);

        Assert.Equal(2, bench.Host.Dialogs.Messages.Count);
        Assert.Equal((PlanRunState.Succeeded, "Clé prête", false), (box.Run!.State, box.ResultText, box.HasFailed));
        Assert.False(box.IsRunning);
        Assert.Equal(2, bench.Reader.Reads);
    });

    [Fact]
    public void Errors_StopTheCreation() => UiThread.Run(async () =>
    {
        using var bench = new UsbBench(UsbDisks.Key);
        var box = await bench.OpenAsync();
        box.Label = "A*B";
        await box.Checking;
        Assert.Equal([UsbIssues.InvalidLabel], box.Issues.Select(i => i.Code));

        await box.CreateCommand.ExecuteAsync(null);
        Assert.Empty(bench.Host.Dialogs.Messages);
        Assert.Null(bench.Runs.Current);

        box.Label = "WIN11";
        await box.Checking;
        Assert.Empty(box.Issues);
        bench.Host.Environment.IsElevated = false;
        await box.CreateCommand.ExecuteAsync(null);
        Assert.Equal("warning", Assert.Single(bench.Host.Dialogs.Messages).Kind);
        Assert.Null(bench.Runs.Current);
    });

    [Fact]
    public void Progress_ThenCancel() => UiThread.Run(async () =>
    {
        using var bench = new UsbBench(UsbDisks.Key);
        var box = await bench.OpenAsync();
        var gate = bench.Host.Runner.Hold("copy.ps1");

        var creation = box.CreateCommand.ExecuteAsync(null);
        await gate.Reached;

        Assert.Equal((true, false, "Copie des fichiers"), (box.IsRunning, box.CanEdit, box.StepText));
        Assert.Equal("Étape 4 sur 7", box.Run!.PositionText);
        Assert.False(box.CreateCommand.CanExecute(null));

        // Une autre boîte ouverte pendant ce temps montre la même création.
        var other = bench.Host.Get<UsbKeyViewModel>();
        Assert.Same(box.Run, other.Run);
        other.Close();
        Assert.Null(other.Run);

        Assert.True(box.CancelCommand.CanExecute(null));
        box.CancelCommand.Execute(null);
        Assert.False(box.CancelCommand.CanExecute(null));
        await creation;

        Assert.Equal(("Annulé : la clé est inachevée", true, true), (box.ResultText, box.HasFailed, box.CanEdit));
        Assert.True(box.CreateCommand.CanExecute(null));
    });

    [Fact]
    public void CancelBeforeErasing_LeavesTheKeyAsItWas() => UiThread.Run(async () =>
    {
        using var bench = new UsbBench(UsbDisks.Key);
        var box = await bench.OpenAsync();
        var gate = bench.Host.Runner.Hold("source.ps1");

        var creation = box.CreateCommand.ExecuteAsync(null);
        await gate.Reached;
        box.CancelCommand.Execute(null);
        await creation;

        Assert.Equal("Annulé", box.ResultText);
    });

    [Fact]
    public void AnotherRun_BlocksTheCreation() => UiThread.Run(async () =>
    {
        using var bench = new UsbBench(UsbDisks.Key);
        var box = await bench.OpenAsync();
        bench.Runs.IsRunning = true;
        Assert.Equal(("Une exécution est en cours", false), (box.BusyText, box.CreateCommand.CanExecute(null)));

        bench.Runs.IsRunning = false;
        Assert.Null(box.BusyText);
        Assert.True(box.CreateCommand.CanExecute(null));
    });

    [Fact]
    public void OutputPage_OpensTheBox()
    {
        using var bench = new UsbBench();
        bench.Host.Get<OutputViewModel>().CreateUsbKeyCommand.Execute(null);
        Assert.Equal([(null, null)], bench.Dialog.Calls);
    }

    [Fact]
    public void DownloadPage_OffersReadyIsosAndMedia()
    {
        using var bench = new UsbBench();
        var page = bench.Host.Get<DownloadViewModel>();
        Assert.False(Row(@"D:\Images\win.esd", LibraryState.ToPrepare).CanCreateUsbKey);
        Assert.False(Row(@"D:\Images\install.wim", LibraryState.Ready).CanCreateUsbKey);
        var row = Row(@"D:\Images\Win11.ISO", LibraryState.Ready);
        Assert.True(row.CanCreateUsbKey);

        page.CreateUsbKeyCommand.Execute(Row(@"D:\Images\win.esd", LibraryState.ToPrepare));
        page.CreateUsbKeyCommand.Execute(row);
        Assert.Equal([(row.Path, row.Title)], bench.Dialog.Calls);

        static LibraryRowViewModel Row(string path, LibraryState state) => new(new LibraryItem("Win11", path, state, 5, DateTimeOffset.UnixEpoch, null));
    }

    [Fact]
    public void ApplyPage_OffersTheResultOfASuccessfulBuild() => UiThread.Run(async () =>
    {
        using var bench = new UsbBench();
        var page = bench.Host.Get<ApplyViewModel>();
        Assert.Null(page.UsbSource);

        await RunAsync(new PlanRunOptions { MediaFolder = @"C:\W\Media", Artifacts = [new RunArtifact("ISO", @"C:\W\out.iso")] });
        Assert.Null(page.UsbSource);

        // Le support n'est plus là : l'ISO le remplace.
        bench.Host.Files.AddFile(@"C:\W\out.iso");
        Assert.Equal(@"C:\W\out.iso", page.UsbSource);
        bench.Host.Files.AddFile(@"C:\W\Media\sources\boot.wim");
        Assert.Equal(@"C:\W\Media", page.UsbSource);
        page.CreateUsbKeyCommand.Execute(null);
        Assert.Equal([(@"C:\W\Media", null)], bench.Dialog.Calls);

        await RunAsync(new PlanRunOptions { MediaFolder = @"C:\W\Media", WhatIf = true });
        Assert.Null(page.UsbSource);

        Task RunAsync(PlanRunOptions options) =>
            bench.Runs.RunAsync(new BuildPlan { Title = "Essai", PresetName = "Essai", Layout = new WorkspaceLayout(bench.Host.Workspace) }, options);
    });
}

internal static class UsbDisks
{
    private const long Gigabyte = 1024L * 1024 * 1024;

    public static UsbDisk Windows { get; } = new()
    {
        Number = 0,
        Model = "Samsung SSD 980",
        SizeBytes = 477 * Gigabyte,
        Bus = UsbDiskBus.Other,
        BusName = "NVMe",
        DevicePath = @"\\?\scsi#0",
        IsSystem = true,
        Partitions = [new UsbPartition { Number = 3, Letter = 'C', FileSystem = "NTFS", SizeBytes = 476 * Gigabyte, FreeBytes = 200 * Gigabyte, Content = UsbVolumeContent.Windows, AccessPaths = [@"C:\"] }],
    };

    public static UsbDisk Internal { get; } = new()
    {
        Number = 1,
        Model = "WDC WD10EZEX",
        SizeBytes = 931 * Gigabyte,
        Bus = UsbDiskBus.Other,
        BusName = "SATA",
        DevicePath = @"\\?\scsi#1",
        Partitions = [new UsbPartition { Number = 1, Letter = 'D', Label = "Données", FileSystem = "NTFS", SizeBytes = 930 * Gigabyte, FreeBytes = 500 * Gigabyte, AccessPaths = [@"D:\"] }],
    };

    public static UsbDisk Key { get; } = new()
    {
        Number = 2,
        Model = "SanDisk Ultra",
        SerialNumber = "4C530001",
        SizeBytes = 30_784_094_208,
        Bus = UsbDiskBus.Usb,
        BusName = "USB",
        DevicePath = @"\\?\usbstor#4c530001",
        DiskId = "305419896",
        Partitions = [new UsbPartition { Number = 1, Letter = 'E', Label = "DONNEES", FileSystem = "FAT32", SizeBytes = 28 * Gigabyte, FreeBytes = 18 * Gigabyte, AccessPaths = [@"E:\"] }],
    };

    public static UsbDisk Card { get; } = new()
    {
        Number = 3,
        Model = "Lecteur SD",
        SizeBytes = 64 * Gigabyte,
        Bus = UsbDiskBus.Sd,
        BusName = "SD",
        DevicePath = @"\\?\sd#1",
    };
}

internal sealed class FakeUsbDiskReader(params UsbDisk[] disks) : IUsbDiskReader
{
    public IReadOnlyList<UsbDisk> Disks { get; set; } = disks;

    public string? Error { get; set; }

    public int Reads { get; private set; }

    public Task<IReadOnlyList<UsbDisk>> ReadAsync(CancellationToken cancellationToken = default)
    {
        Reads++;
        return Error is null ? Task.FromResult(Disks) : throw new UsbDiskException(Error);
    }
}

internal sealed class FakeUsbKeyDialog : IUsbKeyDialog
{
    public List<(string? Source, string? Name)> Calls { get; } = [];

    public void Show(string? source, string? name = null) => Calls.Add((source, name));
}

internal sealed class UsbBench : IDisposable
{
    public UsbBench(params UsbDisk[] disks)
    {
        Reader = new FakeUsbDiskReader(disks);
        Host = new FinishHost(services =>
        {
            services.AddSingleton<IUsbDiskReader>(Reader);
            services.AddSingleton<IUsbKeyDialog>(Dialog);
            services.AddSingleton<LinuxImageRead>((_, _, _) => Linux);
        });
    }

    public FinishHost Host { get; }

    public FakeUsbDiskReader Reader { get; }

    /// <summary>Image Linux lue dans toutes les sources ; null pour Windows.</summary>
    public LinuxImageInfo? Linux { get; set; }

    public FakeUsbKeyDialog Dialog { get; } = new();

    public PlanRunService Runs => Host.Get<PlanRunService>();

    /// <summary>Boîte ouverte et contrôlée, sans attente de frappe.</summary>
    public async Task<UsbKeyViewModel> OpenAsync(string? source = @"D:\ISO\Win11.iso", string? name = "WIN11")
    {
        var box = Host.Get<UsbKeyViewModel>();
        box.CheckDelay = TimeSpan.Zero;
        await box.LoadAsync(source, name);
        await box.Checking;
        return box;
    }

    public void Dispose() => Host.Dispose();
}
