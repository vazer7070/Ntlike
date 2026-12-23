using Ntlike.App.Services.Deploy;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.Core.Deployment;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.Tests.ViewModels.Deploy;

public sealed class WdsScriptsViewModelTests
{
    private const string Folder = @"C:\NTLike\Output\WDS";

    [Fact]
    public void TheFilesFollowTheSettingsAndHideThePassword() => UiThread.Run(async () =>
    {
        using var host = new WdsHost(ClientPreset(SecretValue.FromPlain("Secret-Visible-1")));
        var page = host.WdsPage;
        await page.OnActivatedAsync();
        page.SelectedTab = 3;
        await page.Scripts.Preview.Completion;
        Assert.Contains(page.Scripts.Preview.Files, f => f.FileName == DeploymentLayout.WdsInstallImageScriptFileName);
        Assert.Contains(page.Scripts.Preview.Files, f => f.FileName == DeploymentLayout.WdsClientUnattendScriptFileName);
        Assert.All(page.Scripts.Preview.Files, f => Assert.DoesNotContain("Secret-Visible-1", f.Content, StringComparison.Ordinal));
        Assert.All(page.Scripts.Preview.Files, f => Assert.DoesNotContain("Secret-non-resolu", f.Content, StringComparison.Ordinal));

        page.Import.ImageGroup.Text = "Atelier";
        await page.Scripts.Preview.Completion;
        Assert.Contains("'Atelier'", page.Scripts.Preview.Files.Single(f => f.FileName == DeploymentLayout.WdsInstallImageScriptFileName).Content, StringComparison.Ordinal);

        page.Scripts.Preview.CopyCommand.Execute(null);
        Assert.Equal(page.Scripts.Preview.Content, host.Host.Clipboard.Text);
    });

    [Fact]
    public void AnInvalidSettingReplacesTheFilesByItsReason() => UiThread.Run(async () =>
    {
        var preset = new Preset();
        preset.Deployment.Wds.ImageGroup = "a/b";
        using var host = new WdsHost(preset);
        var preview = host.WdsPage.Scripts.Preview;
        await preview.RefreshAsync();
        Assert.Empty(preview.Files);
        Assert.NotNull(preview.Error);
    });

    [Fact]
    public void ExportWritesTheScriptsWithTheirNewPaths() => UiThread.Run(async () =>
    {
        using var host = new WdsHost(ClientPreset(SecretValue.PromptAtBuild()), isWindows: false);
        host.Dialogs.FoldersToOpen.Enqueue(@"E:\L'export");
        host.Dialogs.SecretAnswers.Enqueue("Secret-Saisi-1");
        await host.WdsPage.Scripts.ExportCommand.ExecuteAsync(null);
        Assert.DoesNotContain(host.Dialogs.Messages, m => m.Kind == "error");
        var script = host.Files.Files[$@"E:\L'export\{DeploymentLayout.WdsClientUnattendScriptFileName}"];
        Assert.DoesNotContain(Folder, script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(host.Files.Files, f => f.Key.StartsWith(@"E:\L'export\", StringComparison.Ordinal) && f.Value.Contains("<Password>Secret-Saisi-1</Password>", StringComparison.Ordinal));
        Assert.DoesNotContain(host.Files.Files.Keys, f => f.StartsWith(Folder, StringComparison.OrdinalIgnoreCase));
        Assert.Contains("fichiers écrits", host.WdsPage.Scripts.Result, StringComparison.Ordinal);
    });

    [Fact]
    public void RefusingThePasswordCancelsWithoutAnyFile() => UiThread.Run(async () =>
    {
        using var host = new WdsHost(ClientPreset(SecretValue.PromptAtBuild()));
        await host.WdsPage.Scripts.GenerateCommand.ExecuteAsync(null);
        Assert.DoesNotContain(host.Files.Files.Keys, f => f.StartsWith(Folder, StringComparison.OrdinalIgnoreCase));
        Assert.Null(host.WdsPage.Scripts.Result);
    });

    [Fact]
    public void ImportingRunsTheScriptsOnTheChosenImage() => UiThread.Run(async () =>
    {
        using var host = new WdsHost();
        var runs = RecordScripts(host);
        var scripts = host.WdsPage.Scripts;
        scripts.ImageFile.Text = @"D:\Images\poste.wim";
        scripts.ImageIndex.Text = "3";
        await scripts.ImportCommand.ExecuteAsync(null);
        Assert.DoesNotContain(host.Dialogs.Messages, m => m.Kind == "error");
        var run = Assert.Single(runs, r => r.Contains(DeploymentLayout.WdsInstallImageScriptFileName, StringComparison.Ordinal));
        Assert.Contains(@"-ImagePath 'D:\Images\poste.wim' -SourceIndex 3", run, StringComparison.Ordinal);
        Assert.DoesNotContain("-Force", run, StringComparison.Ordinal);
        Assert.StartsWith("Import terminé.", scripts.Result, StringComparison.Ordinal);
    });

    [Fact]
    public void ImportingNeedsAnImageAndAConfirmation() => UiThread.Run(async () =>
    {
        using var host = new WdsHost();
        await host.WdsPage.Scripts.ImportCommand.ExecuteAsync(null);
        Assert.Contains(host.Dialogs.Messages, m => m.Kind == "error" && m.Message.Contains("introuvable", StringComparison.Ordinal));

        host.Files.AddFile(WdsHost.BuiltImage);
        host.Dialogs.ConfirmAnswer = false;
        await host.WdsPage.Scripts.ImportCommand.ExecuteAsync(null);
        Assert.Empty(host.Processes.Requests);
    });

    [Fact]
    public void WindowsIsNeededToRunButNotToExport() => UiThread.Run(async () =>
    {
        using var host = new WdsHost(isWindows: false);
        await host.WdsPage.Scripts.GenerateCommand.ExecuteAsync(null);
        Assert.Contains(host.Dialogs.Messages, m => m.Kind == "error" && m.Message.Contains("Windows", StringComparison.Ordinal));
        Assert.True(host.WdsPage.Scripts.ExportCommand.CanExecute(null));
    });

    [Fact]
    public void TheHandsFreeOverrideIsOnlyInTheCopiedCommand() => UiThread.Run(async () =>
    {
        var preset = ClientPreset(SecretValue.FromPlain("x"));
        using var host = new WdsHost(preset);
        var runs = RecordScripts(host);
        var scripts = host.WdsPage.Scripts;
        await scripts.Preview.RefreshAsync();
        scripts.Preview.Selected = scripts.Preview.Files.Single(f => f.FileName == DeploymentLayout.WdsClientUnattendScriptFileName);
        scripts.CopyCommandCommand.Execute(null);
        Assert.Equal($"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{Folder}\\{DeploymentLayout.WdsClientUnattendScriptFileName}\" -Force", host.Host.Clipboard.Text);

        await scripts.RunSelectedCommand.ExecuteAsync(null);
        Assert.Contains(DeploymentLayout.WdsClientUnattendScriptFileName, Assert.Single(runs), StringComparison.Ordinal);
        Assert.DoesNotContain(" -Force", runs[0], StringComparison.Ordinal);

        scripts.Preview.Selected = scripts.Preview.Files.First(f => !f.Name.EndsWith(".ps1", StringComparison.Ordinal));
        Assert.False(scripts.RunSelectedCommand.CanExecute(null));
        Assert.False(scripts.CopyCommandCommand.CanExecute(null));
    });

    /// <summary>Scripts temporaires lancés : leur texte est lu pendant l'exécution, avant leur suppression.</summary>
    private static List<string> RecordScripts(WdsHost host)
    {
        var scripts = new List<string>();
        host.Processes.When(
            r => r.Arguments.Contains(" -File ", StringComparison.Ordinal),
            r =>
            {
                scripts.Add(host.Files.ReadAllText(r.Arguments.Split('"')[1]));
                return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero);
            });
        return scripts;
    }

    private static Preset ClientPreset(SecretValue password)
    {
        var preset = new Preset();
        var wds = preset.Deployment.Wds;
        (wds.ConfigureClientUnattend, wds.ClientDomain, wds.ClientUsername, wds.ClientPassword) = (true, "contoso.local", "client", password);
        wds.AllowHandsFreeOverride = true;
        return preset;
    }
}
