using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.Services.PostSetup;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.ViewModels.PostSetup;

public class CommandsViewModelTests
{
    [Fact]
    public void EveryStageHasALabelInBuildOrder()
    {
        Assert.Equal(Enum.GetValues<BuildStage>().Order(), PostSetupText.Stages.Select(s => s.Value).Order());
        Assert.Equal(BuildStage.BeforeBuild, PostSetupText.Stages[0].Value);
        Assert.Equal(BuildStage.AfterBuild, PostSetupText.Stages[^1].Value);
    }

    [Fact]
    public void PropertiesAreWritten() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost();
        var page = await host.OpenAsync<CommandsViewModel>();
        page.NewCommandCommand.Execute(null);
        var item = (CommandItemViewModel)page.List.Selected!;

        item.NameField.Text = "Copie";
        item.Kind = BuildCommandKind.Cmd;
        item.UseFile = true;
        item.File.Text = @"D:\copie.cmd";
        item.Arguments.Text = "{mount}";
        item.Timeout.Text = "5";
        item.ContinueOnError = true;
        item.Enabled = false;
        item.Stage = BuildStage.MediaReady;

        Assert.Equivalent(
            new BuildCommandItem
            {
                Name = "Copie",
                Kind = BuildCommandKind.Cmd,
                Path = @"D:\copie.cmd",
                Arguments = "{mount}",
                TimeoutMinutes = 5,
                ContinueOnError = true,
                Enabled = false,
                Stage = BuildStage.MediaReady,
            },
            Assert.Single(host.Preset.Commands),
            strict: true);
        Assert.True(host.Session.IsDirty);
    });

    [Fact]
    public void CommandsFollowTheBuildAndReload() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(
            new() { Name = "Fin", Stage = BuildStage.AfterBuild, Content = "1" },
            new() { Name = "WinRE", Stage = BuildStage.WinREMounted, Content = "1" },
            new() { Name = "Registre", Stage = BuildStage.RegistryLoaded, Content = "1" },
            new() { Name = "Début", Stage = BuildStage.BeforeBuild, Content = "1" }));
        var page = await host.OpenAsync<CommandsViewModel>();

        Assert.Equal(["Début", "WinRE", "Registre", "Fin"], page.List.Items.Select(i => i.Name));

        host.Session.LoadPreset(CreatePreset(new BuildCommandItem { Name = "Autre" }), null);
        await page.Check;
        Assert.Equal("Autre", Assert.Single(page.List.Items).Name);
        Assert.Equal("Commande vide : « Autre »", page.List.Items[0].Attention?.Message);
    });

    [Fact]
    public void VariablesFollowKindAndStage() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(new BuildCommandItem { Name = "A", Content = "1" }));
        var page = await host.OpenAsync<CommandsViewModel>();
        var item = (CommandItemViewModel)page.List.Items[0];

        Assert.Equal("$env:NTLIKE_MOUNT", item.Variables[0].Value);
        item.Kind = BuildCommandKind.Cmd;
        Assert.Equal("%NTLIKE_MOUNT%", item.Variables[0].Value);
        item.Kind = BuildCommandKind.Dism;
        item.Stage = BuildStage.AfterBuild;
        Assert.Equal("{media}", item.Variables[0].Value);

        item.CopyVariableCommand.Execute(item.Variables[0].Value);
        Assert.Equal("{media}", host.Host.Clipboard.Text);
    });

    [Fact]
    public void PowerShellTestRunsTheExpandedScript() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(new BuildCommandItem { Name = "A", Stage = BuildStage.BeforeBuild, Content = "Get-Item '{workspace}'", TimeoutMinutes = 2 }));
        string? script = null;
        host.Processes.When(_ => true, _ =>
        {
            script = host.Files.Files.Values.Single();
            return new ProcessResult(3, string.Empty, string.Empty, TimeSpan.Zero);
        });
        var page = await host.OpenAsync<CommandsViewModel>();

        await page.TestCommand.ExecuteAsync(null);

        var request = Assert.Single(host.Processes.Requests);
        Assert.Contains("commande.ps1", request.Arguments);
        Assert.Equal(TimeSpan.FromMinutes(2), request.Timeout);
        Assert.Equal(@"C:\NTLike", request.Environment!["NTLIKE_WORKSPACE"]);
        Assert.Equal(@"D:\Presets", request.Environment["NTLIKE_PRESET"]);
        Assert.False(request.Environment.ContainsKey("NTLIKE_MOUNT"));
        Assert.Equal(@"Get-Item 'C:\NTLike'", script);
        Assert.Empty(host.Files.Files);
        Assert.Equal("Échec, code 3.", page.TestResult);
        Assert.False(page.IsTesting);
    });

    [Fact]
    public void DismTestNeedsTheMatchingImage() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(new BuildCommandItem
        {
            Name = "A",
            Stage = BuildStage.WinPEMounted,
            Kind = BuildCommandKind.Dism,
            Content = "/Add-Driver /Driver:{media}\\P\n\n/Get-Drivers",
        }));
        host.Processes.When(r => r.Arguments.Contains("Get-Drivers", StringComparison.Ordinal), lines: ["ligne"]);
        var page = await host.OpenAsync<CommandsViewModel>();
        Assert.False(page.TestCommand.CanExecute(null));
        host.Mount();
        Assert.False(page.TestCommand.CanExecute(null));

        host.Mount(@"C:\NTLike\Media\sources\boot.wim");
        Assert.True(page.TestCommand.CanExecute(null));
        await page.TestCommand.ExecuteAsync(null);

        Assert.Equal(
            ["/Image:\"C:\\NTLike\\Mount\\Browse\" /Add-Driver /Driver:C:\\NTLike\\Media\\P", "/Image:\"C:\\NTLike\\Mount\\Browse\" /Get-Drivers"],
            host.Processes.Requests.Select(r => r.Arguments));
        Assert.Equal(["ligne"], page.Output);
        Assert.Equal("Réussi.", page.TestResult);
        page.CloseOutputCommand.Execute(null);
        Assert.False(page.HasOutput);
    });

    [Fact]
    public void FileCommandIsRunWithItsArguments() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(new BuildCommandItem { Name = "A", Stage = BuildStage.AfterBuild, Kind = BuildCommandKind.Cmd, Path = @"{preset}\a b.cmd", Arguments = "{output}" }));
        var page = await host.OpenAsync<CommandsViewModel>();
        Assert.Equal("Fichier introuvable.", ((CommandItemViewModel)page.List.Items[0]).File.Issue?.Message);

        await page.TestCommand.ExecuteAsync(null);

        var request = Assert.Single(host.Processes.Requests);
        Assert.Equal("/d /s /c \"\"D:\\Presets\\a b.cmd\" C:\\NTLike\\Output\"", request.Arguments);
    });

    [Fact]
    public void TestCanBeCancelledAndFailureIsShown() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(new BuildCommandItem { Name = "A", Stage = BuildStage.AfterBuild, Content = "1" }));
        var page = await host.OpenAsync<CommandsViewModel>();
        var answers = new Queue<Exception>([new OperationCanceledException(), new InvalidOperationException("powershell.exe introuvable")]);
        host.Processes.When(_ => true, _ =>
        {
            Assert.True(page.IsTesting);
            if (answers.Peek() is OperationCanceledException)
            {
                page.StopCommand.Execute(null);
            }

            throw answers.Dequeue();
        });

        await page.TestCommand.ExecuteAsync(null);
        Assert.Equal("Annulé.", page.TestResult);
        Assert.Empty(host.Dialogs.Messages);

        await page.TestCommand.ExecuteAsync(null);
        Assert.Equal("Échec.", page.TestResult);
        Assert.Contains("powershell.exe introuvable", Assert.Single(host.Dialogs.Messages).Message);
        Assert.False(page.IsTesting);
        Assert.Empty(host.Files.Files);
    });

    [Theory]
    [InlineData(true, BuildStage.RegistryLoaded)]
    [InlineData(false, BuildStage.BeforeBuild)]
    public void TestIsNotOfferedWhenItMakesNoSense(bool isWindows, BuildStage stage) => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(new BuildCommandItem { Name = "A", Stage = stage, Content = "1" }), isWindows);
        host.Mount();
        var page = await host.OpenAsync<CommandsViewModel>();

        Assert.False(page.TestCommand.CanExecute(null));
        Assert.NotEqual("Exécuter maintenant sur cet ordinateur", page.TestToolTip);
    });

    private static Preset CreatePreset(params BuildCommandItem[] items)
    {
        var preset = new Preset();
        preset.Commands.AddRange(items);
        return preset;
    }
}
