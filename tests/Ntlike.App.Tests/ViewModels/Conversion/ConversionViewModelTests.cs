using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Conversion;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Linux;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Finish;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Conversion;
using Ntlike.Core.Conversion;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Conversion;

/// <summary>Fenêtre « Convertir » : vraies images lues, vrai planificateur ; aucun processus n'est lancé.</summary>
public sealed class ConversionViewModelTests : IDisposable
{
    private const string Wim = @"D:\Images\install.wim";

    private readonly FinishHost _host;
    private readonly InMemoryPlanInputs _inputs = new();
    private LinuxImageInfo? _linux;
    private Func<ConversionSource, ConversionSource> _change = source => source;

    public ConversionViewModelTests()
    {
        _host = new FinishHost(services =>
        {
            services.AddSingleton<LinuxImageRead>((_, _, _) => _linux);
            services.AddSingleton<IPlanInputs>(_inputs);
            services.AddSingleton<ConversionSourceRead>(path => _change(ConversionFiles.Read(path)));
        });
    }

    public void Dispose() => _host.Dispose();

    [Fact]
    public void Image_BecomesAnEsdBesideIt() => UiThread.Run(async () =>
    {
        var box = await OpenAsync(new ConversionStart(Wim));

        Assert.Equal(["Windows 11 Famille", "Windows 11 Professionnel", "Windows 11 Entreprise"], box.Editions.Select(e => e.Name));
        Assert.Equal(["1", "2", "3"], box.Editions.Select(e => e.Number));
        Assert.Equal((InstallImageFormat.Esd, @"D:\Images\install.esd"), (box.Target!.Format, box.Destination));
        Assert.Equal((false, false, true, false), (box.HasCompression, box.HasPartSize, box.HasIntegrity, box.HasImageFormat));
        Assert.Null(box.ReplacesText);
        Assert.Contains(box.Issues, i => i.Code == ConversionIssues.SlowCompression);
        Assert.True(box.StartCommand.CanExecute(null));
    });

    [Fact]
    public void ChangingTheResult_ChangesTheExtension_AndKeepsATypedPath() => UiThread.Run(async () =>
    {
        var box = await OpenAsync(new ConversionStart(Wim));

        box.Target = box.Targets.First(t => t.Value.Format == InstallImageFormat.Swm).Value;
        Assert.Equal(@"D:\Images\install.swm", box.Destination);
        Assert.True(box.HasPartSize);
        Assert.True(box.HasCompression);

        box.Destination = @"D:\Images\poste.swm";
        box.Target = box.Targets.First(t => t.Value.Result == ConversionResult.VirtualDisk).Value;
        Assert.Equal(@"D:\Images\poste.vhdx", box.Destination);
        Assert.True(box.IsDisk);
        Assert.False(box.HasIntegrity);

        box.Destination = " ";
        Assert.False(box.StartCommand.CanExecute(null));
    });

    [Fact]
    public void ExistingName_IsNeverSuggested_AndATypedOneIsAnnounced() => UiThread.Run(async () =>
    {
        _host.Files.AddFile(@"D:\Images\install.esd", "x");
        var box = await OpenAsync(new ConversionStart(Wim));
        Assert.Equal(@"D:\Images\install (2).esd", box.Destination);

        box.Destination = @"D:\Images\install.esd";
        await box.Checking;
        Assert.Equal("install.esd sera remplacé", box.ReplacesText);
        Assert.DoesNotContain(box.Issues, i => i.Code == ConversionIssues.DestinationExists);

        _host.Dialogs.ConfirmAnswer = false;
        await box.StartCommand.ExecuteAsync(null);
        Assert.Contains(@"D:\Images\install.esd", Assert.Single(_host.Dialogs.Messages).Message);
        Assert.Null(box.Run);
    });

    [Fact]
    public void Editions_AreRenamedCopiedMovedAndDropped() => UiThread.Run(async () =>
    {
        var box = await OpenAsync(new ConversionStart(Wim));

        box.SelectedEdition = box.Editions[1];
        box.DuplicateCommand.Execute(null);
        Assert.Equal("Windows 11 Professionnel (2)", box.SelectedEdition!.Name);
        box.SelectedEdition.Name = "Salle 12";
        Assert.Equal("Salle 12", box.SelectedEdition.DisplayName);
        box.MoveDownCommand.Execute(null);
        Assert.False(box.MoveDownCommand.CanExecute(null));
        box.Editions[0].IsChecked = false;

        Assert.Equal([(1, null), (2, null), (3, null), (2, "Salle 12")], box.Editions.Select(e => (e.Index, e.ToEdition(0).Name)));
        Assert.Equal(["", "1", "2", "3"], box.Editions.Select(e => e.Number));
        var request = box.CreateRequest(box.Destination);
        Assert.Equal([2, 3, 2], request.Editions.Select(e => e.Index));
        Assert.Equal(("Salle 12", "Salle 12"), (request.Editions[2].Name, request.Editions[2].DisplayName));

        // Un texte propre au programme d'installation n'est pas écrasé par le nom.
        box.SelectedEdition.DisplayName = "Poste";
        box.SelectedEdition.Name = "Salle 13";
        Assert.Equal("Poste", box.SelectedEdition.DisplayName);
    });

    [Fact]
    public void TranslatedEdition_IsRenamedAndCopiedUnderBothNames() => UiThread.Run(async () =>
    {
        _change = source => source with { Images = [.. source.Images.Select(i => i.Info.Index == 2 ? new ConversionImage(new WimImageInfo { Index = 2, Name = "Windows 11 Pro" }) { DisplayName = "Windows 11 Professionnel" } : i)] };
        var box = await OpenAsync(new ConversionStart(Wim));
        box.SelectedEdition = box.Editions[1];
        Assert.Equal("Windows 11 Professionnel", box.SelectedEdition.ShownName);
        box.DuplicateCommand.Execute(null);
        Assert.Equal(("Windows 11 Pro (2)", "Windows 11 Professionnel (2)"), (box.SelectedEdition!.Name, box.SelectedEdition.DisplayName));

        // Le nom montré suit celui qu'on tape, et revient avec lui.
        var row = box.Editions[1];
        row.Name = "Salle 12";
        Assert.Equal("Salle 12", row.DisplayName);
        row.Name = "Windows 11 Pro";
        Assert.Equal("Windows 11 Professionnel", row.DisplayName);
        Assert.Equal((null, null), (row.ToEdition(0).Name, row.ToEdition(0).DisplayName));
    });

    [Theory]
    [InlineData(EditionChange.Rename, 3)]
    [InlineData(EditionChange.Duplicate, 4)]
    [InlineData(EditionChange.Delete, 2)]
    public void ChangingAnEdition_IsDoneInItsOwnFile(EditionChange change, int kept) => UiThread.Run(async () =>
    {
        _host.Files.AddFile(Wim, "x");
        var box = await OpenAsync(new ConversionStart(Wim) { Edition = 2, Change = change });

        Assert.Equal((Wim, InstallImageFormat.Wim), (box.Destination, box.Target!.Format));
        Assert.Equal(kept, box.Editions.Count(e => e.IsChecked));
        Assert.Equal("install.wim sera remplacé", box.ReplacesText);
    });

    [Fact]
    public void PartsOfAnotherImage_AreNamedBeforeTheyAreReplaced() => UiThread.Run(async () =>
    {
        _inputs.AddText(@"D:\Images\neuf2.swm", "x");
        var box = await OpenAsync(new ConversionStart(Wim));
        box.Target = box.Targets.First(t => t.Value.Format == InstallImageFormat.Swm).Value;
        box.Destination = @"D:\Images\neuf.swm";
        await box.Checking;
        Assert.Equal("neuf2.swm sera remplacé", box.ReplacesText);

        _host.Files.AddFile(@"D:\Images\neuf.swm", "x");
        box.Destination = @"D:\Images\NEUF.swm";
        await box.Checking;
        Assert.Equal("NEUF.swm, neuf2.swm seront remplacés", box.ReplacesText);

        _host.Dialogs.ConfirmAnswer = false;
        await box.StartCommand.ExecuteAsync(null);
        Assert.Contains(@"D:\Images\neuf2.swm", Assert.Single(_host.Dialogs.Messages).Message, StringComparison.Ordinal);
        Assert.Null(box.Run);
    });

    [Fact]
    public void SplitSet_KeepsTheSizeOfItsParts_WhenItIsChanged() => UiThread.Run(async () =>
    {
        _change = source => source with { LargestPartBytes = 700L << 20 };
        var set = @"D:\Images\install.swm";

        Assert.Equal(700, (await OpenAsync(new ConversionStart(set) { Edition = 1, Change = EditionChange.Rename })).PartSizeMb);
        Assert.Equal(ConversionRequest.DefaultPartSizeMb, (await OpenAsync(new ConversionStart(set))).PartSizeMb);
    });

    [Fact]
    public void Iso_ShowsTheLabelItWillHave() => UiThread.Run(async () =>
    {
        var label = "CCCOMA_X64";
        _change = source => source with { Kind = ConversionSourceKind.Iso, MediaImage = "install.wim", Label = label };
        var box = await OpenAsync(new ConversionStart(Wim));
        Assert.Equal(label, box.DefaultIsoLabel);

        label = null!;
        Assert.Equal("NTLIKE_WIN", (await OpenAsync(new ConversionStart(Wim))).DefaultIsoLabel);
    });

    [Fact]
    public void ReplacingTheOpenImage_TellsTheNewNumbers() => UiThread.Run(async () =>
    {
        _host.Files.AddFile(Wim, "x");
        var sent = _host.Capture<ImageReplacedMessage>();
        var box = await OpenAsync(new ConversionStart(Wim) { Edition = 1, Change = EditionChange.Delete });

        await box.StartCommand.ExecuteAsync(null);

        Assert.True(box.HasResult, box.ResultText);
        var message = Assert.Single(sent);
        Assert.Equal(Wim, message.Path);
        Assert.Equal([(2, 1), (3, 2)], message.Numbers.OrderBy(n => n.Key).Select(n => (n.Key, n.Value)));

        var opened = _host.Capture<OpenSourceRequest>();
        var closed = false;
        box.CloseRequested += (_, _) => closed = true;
        box.OpenResultCommand.Execute(null);
        Assert.Equal((Wim, true), (Assert.Single(opened).Path, closed));
    });

    [Fact]
    public void MountedImage_IsNotReplaced() => UiThread.Run(async () =>
    {
        _host.Files.AddFile(Wim, "x");
        _host.Session.Mounted = new MountedImageState(Wim, 1, @"C:\M", ReadOnly: true, Info: null);
        var box = await OpenAsync(new ConversionStart(Wim) { Edition = 2, Change = EditionChange.Delete });

        await box.StartCommand.ExecuteAsync(null);

        Assert.StartsWith("Démontez d'abord", Assert.Single(_host.Dialogs.Messages).Message, StringComparison.Ordinal);
        Assert.Null(box.Run);
    });

    [Fact]
    public void SeveralSources_AreGathered() => UiThread.Run(async () =>
    {
        var other = @"D:\Images\autre.esd";
        var box = await OpenAsync(new ConversionStart(Wim));
        Assert.False(box.HasSeveralSources);

        _host.Dialogs.FilesToOpen.Enqueue(other);
        await box.AddFileCommand.ExecuteAsync(null);

        Assert.True(box.HasSeveralSources);
        Assert.Equal(6, box.Editions.Count);
        Assert.Equal(InstallImageFormat.Wim, box.Target!.Format);
        Assert.Equal([0, 0, 0, 1, 1, 1], box.CreateRequest(box.Destination).Editions.Select(e => e.Source));
        await box.Checking;
        Assert.Contains(box.Issues, i => i.Code == ConversionIssues.Renamed);

        box.SelectedSource = box.Sources[0];
        box.RemoveSourceCommand.Execute(null);
        Assert.Equal((1, 3), (box.Sources.Count, box.Editions.Count));
    });

    [Fact]
    public void UnreadableFile_IsSaid_AndTheOthersStay() => UiThread.Run(async () =>
    {
        var box = await OpenAsync(new ConversionStart(Wim, @"D:\Images\absent.wim"));

        Assert.NotNull(box.SourceError);
        Assert.Single(box.Sources);
        Assert.True(box.StartCommand.CanExecute(null));
    });

    [Fact]
    public void WithoutSource_NothingStarts() => UiThread.Run(async () =>
    {
        var box = await OpenAsync(new ConversionStart());

        Assert.Empty(box.Destination);
        Assert.False(box.HasEditions);
        Assert.False(box.StartCommand.CanExecute(null));
    });

    [Fact]
    public void Cancelling_StopsTheRun() => UiThread.Run(async () =>
    {
        var box = await OpenAsync(new ConversionStart(Wim));
        var gate = _host.Runner.Hold(string.Empty);

        var running = box.StartCommand.ExecuteAsync(null);
        await gate.Reached;
        Assert.True(box.IsRunning);
        Assert.False(box.CanEdit);
        Assert.False(box.StartCommand.CanExecute(null));
        box.CancelCommand.Execute(null);
        gate.Release();
        await running;

        Assert.Equal((false, true, "Annulé"), (box.IsRunning, box.HasFailed, box.ResultText));
        Assert.False(box.HasResult);
        Assert.True(box.CanEdit);
    });

    [Fact]
    public void LinuxImage_HasItsOwnResults_AndStaysAlone() => UiThread.Run(async () =>
    {
        _linux = LinuxSamples.UbuntuServer();
        var iso = @"D:\Images\ubuntu.iso";
        var box = await OpenAsync(new ConversionStart(iso));

        Assert.True(box.IsLinux);
        Assert.Equal(LinuxConversion.Formats(_linux).Select(f => f.Label), box.Targets.Select(t => t.Label));
        Assert.Equal(@"D:\Images\ubuntu.qcow2", box.Destination);
        Assert.False(box.CanEditTexts);
        Assert.False(box.HasIntegrity || box.HasCompression || box.IsDisk || box.IsIso);

        _linux = null;
        await box.AddCommand.ExecuteAsync(new[] { Wim });
        Assert.Equal("Une image Linux se convertit seule.", box.SourceError);
        Assert.Single(box.Sources);
    });

    [Fact]
    public void LinuxImageOfSeveralSystems_AnnouncesTheFileItReplaces() => UiThread.Run(async () =>
    {
        _linux = LinuxSamples.UbuntuServer();
        Assert.True(_linux.Variants.Count > 1);
        var file = $@"D:\Images\copie-{_linux.Variants[^1].Id}.qcow2";
        _host.Files.AddFile(file, "x");
        var box = await OpenAsync(new ConversionStart(@"D:\Images\ubuntu.iso"));

        box.Destination = @"D:\Images\copie.qcow2";
        await box.Checking;
        Assert.Contains(WinPath.GetFileName(file), box.ReplacesText, StringComparison.Ordinal);

        box.Editions[^1].IsChecked = false;
        await box.Checking;
        Assert.Null(box.ReplacesText);
    });

    private async Task<ConversionViewModel> OpenAsync(ConversionStart start)
    {
        var box = _host.Get<ConversionViewModel>();
        box.CheckDelay = TimeSpan.Zero;
        await box.LoadAsync(start);
        await box.Checking;
        return box;
    }
}
