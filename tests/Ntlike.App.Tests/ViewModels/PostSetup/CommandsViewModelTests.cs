using Ntlike.App.Services;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.Services.PostSetup;
using Ntlike.Core.Execution;
using Ntlike.Core.Installed;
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
        item.SuccessExitCodes.Text = "0, 3";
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
                SuccessExitCodes = [0, 3],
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

        Assert.Contains(item.Variables, v => v is { Value: "$env:NTLIKE_MOUNT", Label: "Image montée" });
        Assert.Contains(item.Variables, v => v.Value == "$env:NTLIKE_EDITION_ID");
        item.Kind = BuildCommandKind.Cmd;
        Assert.Contains(item.Variables, v => v.Value == "%NTLIKE_MOUNT%");
        item.Kind = BuildCommandKind.Dism;
        Assert.Equal("{mount}", item.Variables[0].Value);
        item.Stage = BuildStage.AfterBuild;
        Assert.Equal("{media}", item.Variables[0].Value);
        foreach (var stage in Enum.GetValues<BuildStage>())
        {
            // Un libellé français pour chaque variable et chaque jeton du planificateur.
            Assert.All(CommandTester.VariablesOf(BuildCommandKind.Cmd, stage), v => Assert.DoesNotContain(v.Label, v.Value));
            Assert.All(CommandTester.VariablesOf(BuildCommandKind.Dism, stage), v => Assert.NotEqual(v.Value.Trim('{', '}'), v.Label));
        }

        item.CopyVariableCommand.Execute(item.Variables[0].Value);
        Assert.Equal("{media}", host.Host.Clipboard.Text);
    });

    [Fact]
    public void PowerShellTestRunsTheExpandedScript() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(new BuildCommandItem { Name = "A", Stage = BuildStage.BeforeBuild, Content = "Get-Item '{workspace}'", TimeoutMinutes = 2, SuccessExitCodes = [0, 3] }));
        string? script = null;
        host.Processes.When(_ => true, _ =>
        {
            script = host.Files.Files.Values.Single();
            return new ProcessResult(3, string.Empty, string.Empty, TimeSpan.Zero);
        });
        var page = await host.OpenAsync<CommandsViewModel>();

        await page.TestCommand.ExecuteAsync(null);

        var request = Assert.Single(host.Processes.Requests);
        Assert.Contains(@"C:\NTLike\Temp\global\Commands\001.ps1", request.Arguments);
        Assert.Equal("BeforeBuild", request.Environment!["NTLIKE_STAGE"]);
        Assert.Equal(TimeSpan.FromMinutes(2), request.Timeout);
        Assert.Equal(@"C:\NTLike", request.Environment!["NTLIKE_WORKSPACE"]);
        Assert.Equal(@"D:\Presets", request.Environment["NTLIKE_PRESET"]);
        Assert.False(request.Environment.ContainsKey("NTLIKE_MOUNT"));
        Assert.Equal(@"Get-Item 'C:\NTLike'", script);
        Assert.Empty(host.Files.Files);
        Assert.Equal("Réussi, code 3.", page.TestResult);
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

        Assert.Equal(2, host.Processes.Requests.Count);
        Assert.StartsWith("/Image:\"C:\\NTLike\\Mount\\Browse\" /Add-Driver /Driver:C:\\NTLike\\Media\\P /English /LogPath:", host.Processes.Requests.ElementAt(0).Arguments);
        Assert.StartsWith("/Image:\"C:\\NTLike\\Mount\\Browse\" /Get-Drivers /English", host.Processes.Requests.ElementAt(1).Arguments);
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
        Assert.Empty(host.Processes.Requests);
        Assert.Contains("introuvable", Assert.Single(host.Dialogs.Messages).Message);

        host.Inputs.AddBytes(@"D:\Presets\a b.cmd", [0]);
        await page.TestCommand.ExecuteAsync(null);

        var request = Assert.Single(host.Processes.Requests);
        Assert.Equal("/d /s /c \"\"D:\\Presets\\a b.cmd\" C:\\NTLike\\Output\"", request.Arguments);
    });

    [Fact]
    public void ImageTokensComeFromTheMountedImage() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(new BuildCommandItem { Name = "A", Kind = BuildCommandKind.Cmd, Path = "reg.exe", Arguments = "query {index} {build} \"{mount}\"" }));
        var page = await host.OpenAsync<CommandsViewModel>();
        Assert.Null(page.List.Items[0].Attention);
        Assert.False(page.TestCommand.CanExecute(null));

        host.Mount(index: 6);
        await page.TestCommand.ExecuteAsync(null);

        var request = Assert.Single(host.Processes.Requests);
        Assert.Equal("/d /s /c \"\"reg.exe\" query 6 26100 \"C:\\NTLike\\Mount\\Browse\"\"", request.Arguments);
        Assert.Equal("6", request.Environment!["NTLIKE_INDEX"]);
    });

    [Fact]
    public void ACommandOfTheImageIsNeverTriedOnAnInstalledWindows() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(
            new BuildCommandItem { Name = "A", Kind = BuildCommandKind.Cmd, Content = "rd /s /q \"%NTLIKE_MOUNT%\\ProgramData\\Essai\"" },
            new BuildCommandItem { Name = "B", Kind = BuildCommandKind.Dism, Content = "/Get-Drivers" }));
        var page = await host.OpenAsync<CommandsViewModel>();
        host.Session.Mounted = new MountedImageState(@"C:\", 1, @"C:\", ReadOnly: true, null) { Installed = new InstalledWindows { Root = @"C:\", Online = true, Computer = "PC-12" } };

        foreach (var item in page.List.Items)
        {
            page.List.Selected = item;
            Assert.False(page.TestCommand.CanExecute(null));
        }

        Assert.Empty(host.Processes.Requests);
    });

    [Fact]
    public void RegFileIsImportedOnThisComputer() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost();
        var page = await host.OpenAsync<CommandsViewModel>();

        page.AddFiles([@"D:\Presets\a b.reg", @"D:\c.ps1"]);

        Assert.Equal((BuildCommandKind.Cmd, "reg.exe", "import \"{preset}\\a b.reg\""), (host.Preset.Commands[0].Kind, host.Preset.Commands[0].Path, host.Preset.Commands[0].Arguments));
        Assert.Equal((BuildCommandKind.PowerShell, @"D:\c.ps1"), (host.Preset.Commands[1].Kind, host.Preset.Commands[1].Path));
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
