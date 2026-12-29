using Ntlike.App.Messages;
using Ntlike.App.Services.Finish;
using Ntlike.App.Tests.ViewModels.Finish;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Execution;
using Ntlike.Core.Installed;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.ViewModels.Installed;

public sealed class InstalledViewModelTests : IDisposable
{
    private readonly FinishHost _host = new();

    private InstalledViewModel Page => _host.Get<InstalledViewModel>();

    public void Dispose() => _host.Dispose();

    private static Preset CreatePreset()
    {
        var preset = new Preset { Name = "Poste" };
        preset.Components.RemoveAppx.Add("Clipchamp.Clipchamp");
        return preset;
    }

    private async Task OpenAsync()
    {
        _host.Session.LoadPreset(CreatePreset(), null);
        await Page.OnActivatedAsync();
        await Page.OpenCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task Activation_ReadsNoWindows()
    {
        await Page.OnActivatedAsync();

        Assert.Equal([InstalledViewModel.ThisComputer, @"E:\"], Page.Targets);
        Assert.Empty(_host.Host.Installed.Calls);
        Assert.False(Page.IsOpen);
        Assert.False(Page.Preset.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public async Task Open_ShowsTheWindowsInEveryPage_AndCloses()
    {
        await OpenAsync();

        var mounted = _host.Session.Mounted!;
        Assert.Equal(DismImageRef.Online, mounted.ImageRef);
        Assert.True(mounted.ReadOnly);
        Assert.Equal("Windows installé", mounted.StatusText);
        Assert.Equal("PC-COMPTA-12", mounted.DisplayName);
        Assert.Equal(@"Professional 25H2 (26200.6584) · fr-FR · x64 · C:\", Page.Description);

        await Page.CloseCommand.ExecuteAsync(null);
        Assert.Null(_host.Session.Mounted);
        Assert.DoesNotContain(_host.Dism.Calls, c => c.StartsWith("Unmount", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VirtualDisk_IsDetachedOnClose()
    {
        await Page.OnActivatedAsync();
        _host.Dialogs.FilesToOpen.Enqueue(@"D:\VM\poste.vhdx");
        Page.ChooseDiskCommand.Execute(null);
        await Page.OpenCommand.ExecuteAsync(null);

        Assert.Equal(DismImageRef.Offline(@"F:\"), _host.Session.Mounted!.ImageRef);
        Assert.False(Page.Preset.CanUseUsers);
        await Page.CloseCommand.ExecuteAsync(null);
        Assert.Equal([@"open D:\VM\poste.vhdx", @"close D:\VM\poste.vhdx"], _host.Host.Installed.Calls);
    }

    [Fact]
    public async Task Compare_ShowsDifferencesBySection_AndSavesThem()
    {
        _host.Host.Installed.Comparison = new InstalledComparison
        {
            Computer = new ComparedComputer { Name = "PC-COMPTA-12" },
            Differences = [new InstalledDifference { Section = "components", Kind = DifferenceKind.Present, Name = "Clipchamp" }],
            Notes = ["Outil"],
        };
        await OpenAsync();
        Page.Preset.Users = true;
        await Page.Preset.CompareCommand.ExecuteAsync(null);

        Assert.Contains("compare users", _host.Host.Installed.Calls);
        Assert.Equal("PC-COMPTA-12 : 1 différence", Page.Preset.Verdict);
        Assert.Equal("Clipchamp", Assert.Single(Assert.Single(Page.Preset.Groups).Items).Name);

        var file = Path.Combine(Path.GetTempPath(), "ntlike-comparaison-" + Guid.NewGuid().ToString("N") + ".html");
        _host.Dialogs.FilesToSave.Enqueue(file);
        Page.Preset.SaveCommand.Execute(null);
        Assert.Contains("Clipchamp", File.ReadAllText(file), StringComparison.Ordinal);
        File.Delete(file);
    }

    [Fact]
    public async Task Apply_AsksForThisComputer_ThenRunsThePlan()
    {
        await OpenAsync();
        _host.Dialogs.ConfirmAnswer = false;
        await Page.Preset.ApplyCommand.ExecuteAsync(null);
        Assert.Null(Page.Context.Run);
        Assert.Contains(_host.Dialogs.Messages, m => m.Kind == "confirm" && m.Message.StartsWith("Modifier PC-COMPTA-12 ?", StringComparison.Ordinal));

        _host.Dialogs.ConfirmAnswer = true;
        await Page.Preset.ApplyCommand.ExecuteAsync(null);
        var run = Page.Context.Run!;
        Assert.True(run.State is PlanRunState.Succeeded or PlanRunState.SucceededWithWarnings, run.Error);
        Assert.Contains(run.Steps, s => s.Title.Length > 0);
    }

    [Fact]
    public async Task Simulate_AsksNothing()
    {
        await OpenAsync();
        await Page.Preset.SimulateCommand.ExecuteAsync(null);

        Assert.True(Page.Context.Run!.IsSimulation);
        Assert.Empty(_host.Dialogs.Messages);
        Assert.Empty(_host.Runner.Commands);
    }

    [Fact]
    public async Task Error_IsShown()
    {
        _host.Host.Installed.Error = new InstalledHostException("Pas de Windows sur ce disque.", "x.vhdx");
        await OpenAsync();

        Assert.Contains(_host.Dialogs.Messages, m => m is ("error", _, "Pas de Windows sur ce disque.\nx.vhdx"));
        Assert.False(Page.IsOpen);
    }

    [Fact]
    public void Source_LeadsToThePage()
    {
        var messages = _host.Capture<NavigateToPageNamedRequest>();
        _host.Get<SourceViewModel>().ShowInstalledCommand.Execute(null);
        Assert.Equal(nameof(InstalledViewModel), Assert.Single(messages).PageTypeName);
    }
}
