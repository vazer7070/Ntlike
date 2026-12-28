using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.ViewModels.PostSetup;

public class PostSetupViewModelTests
{
    [Fact]
    public void ScriptPropertiesAreWritten() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost();
        var page = await host.OpenAsync<PostSetupViewModel>();
        page.NewScriptCommand.Execute(null);
        var item = (ScriptItemViewModel)page.List.Selected!;
        var model = Assert.Single(host.Preset.PostSetup.Scripts);

        item.NameField.Text = "Fond";
        item.Kind = ScriptKind.Cmd;
        item.Content.Text = "echo 1\r\n";
        item.Arguments.Text = "-x";
        item.Timeout.Text = "0";
        item.ContinueOnError = false;
        item.Enabled = false;
        item.ContainsSecret = true;
        item.Phase = PostSetupPhase.FirstLogon;

        Assert.Equivalent(
            new ScriptItem
            {
                Name = "Fond",
                Kind = ScriptKind.Cmd,
                Content = "echo 1\r\n",
                Arguments = "-x",
                TimeoutMinutes = 0,
                ContinueOnError = false,
                Enabled = false,
                ContainsSecret = true,
                Phase = PostSetupPhase.FirstLogon,
            },
            model,
            strict: true);
        Assert.True(host.Session.IsDirty);
    });

    [Fact]
    public void SwitchingBetweenTextAndFileLosesNothing() => UiThread.Run(async () =>
    {
        var model = new ScriptItem { Name = "A", Content = "# texte" };
        using var host = new PostSetupHost(CreatePreset(model));
        var page = await host.OpenAsync<PostSetupViewModel>();
        var item = (ScriptItemViewModel)page.List.Items[0];

        item.UseFile = true;
        Assert.Equal("# texte", model.Content);
        Assert.False(host.Session.IsDirty);

        host.Dialogs.FilesToOpen.Enqueue(@"D:\Presets\a.cmd");
        item.File.ActionCommand!.Execute(null);
        Assert.Null(model.Content);
        Assert.Equal(@"{preset}\a.cmd", model.Path);
        Assert.Equal(ScriptKind.Cmd, model.Kind);

        item.UseText = true;
        Assert.Equal("# texte", model.Content);
        Assert.Null(model.Path);
        item.UseFile = true;
        Assert.Equal(@"{preset}\a.cmd", model.Path);
    });

    [Fact]
    public void FileTextCanBeCopiedIntoThePreset() => UiThread.Run(async () =>
    {
        var model = new ScriptItem { Name = "A", Path = @"{preset}\a.ps1" };
        using var host = new PostSetupHost(CreatePreset(model));
        var page = await host.OpenAsync<PostSetupViewModel>();
        var item = (ScriptItemViewModel)page.List.Items[0];
        Assert.True(item.UseFile);

        item.EmbedCommand.Execute(null);
        Assert.Equal("error", Assert.Single(host.Dialogs.Messages).Kind);
        Assert.NotNull(model.Path);

        host.Inputs.AddText(@"D:\Presets\a.ps1", "Get-Date");
        item.EmbedCommand.Execute(null);
        Assert.Equal("Get-Date", model.Content);
        Assert.Null(model.Path);
        Assert.Equal("Get-Date", item.Content.Text);
        Assert.False(item.UseFile);
    });

    [Fact]
    public void SecretContentIsHiddenUntilAsked() => UiThread.Run(async () =>
    {
        const string Secret = "slmgr /ipk AAAAA";
        using var host = new PostSetupHost(CreatePreset(new ScriptItem { Name = "Clé", Kind = ScriptKind.Cmd, Content = Secret, Arguments = "cle", ContainsSecret = true }));
        var page = await host.OpenAsync<PostSetupViewModel>();
        var item = (ScriptItemViewModel)page.List.Items[0];

        Assert.True(item.IsHidden);
        Assert.False(item.ShowContent);
        Assert.False(item.ShowArguments);
        item.RevealCommand.Execute(null);
        Assert.True(item.ShowContent);

        page.SelectedTab = 2;
        await page.Preview;
        Assert.DoesNotContain(page.Files, f => f.Content.Contains("AAAAA", StringComparison.Ordinal));
        page.SelectedFile = Assert.Single(page.Files, f => f.IsSensitive);
        Assert.Equal(PostSetupGeneratedFile.MaskedContent, page.SelectedFile.Content);
        Assert.False(page.CopyFileCommand.CanExecute(null));
    });

    [Fact]
    public void FilesAreAddedAsScripts() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost();
        host.Inputs.AddText(@"D:\r.reg", "REGEDIT4\r\n");
        var page = await host.OpenAsync<PostSetupViewModel>();

        page.AddFiles([@"D:\Presets\a.bat", @"D:\b.ps1", @"D:\r.reg"]);

        var scripts = host.Preset.PostSetup.Scripts;
        Assert.Equal(["a", "b", "r"], scripts.Select(s => s.Name));
        Assert.Equal([ScriptKind.Cmd, ScriptKind.PowerShell, ScriptKind.Registry], scripts.Select(s => s.Kind));
        Assert.Equal([@"{preset}\a.bat", @"D:\b.ps1", @"D:\r.reg"], scripts.Select(s => s.Path));
        Assert.All(page.List.Items.Cast<ScriptItemViewModel>(), i => Assert.Equal(i.Kind == ScriptKind.Registry, i.IsRegistry && !i.ShowArguments));
    });

    [Fact]
    public void OptionsAreWrittenAndReloaded() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost();
        host.Preset.PostSetup.Software.Add(new SoftwareItem { Name = "VLC", Kind = SoftwareKind.Chocolatey, PackageId = "vlc" });
        var page = await host.OpenAsync<PostSetupViewModel>();
        var options = host.Preset.PostSetup;

        page.Launch = PostSetupLaunch.AfterOobe;
        page.WaitForNetwork = false;
        page.NetworkTimeout.Text = "60";
        page.RebootWhenDone = true;
        page.CleanupAnswerFiles = false;
        page.DeletePayloadWhenDone = false;
        page.WingetUseClientModule = true;
        page.LogDirectory.Text = @"C:\Journaux";
        page.ChocolateyUrl.Text = "http://interne/install.ps1";
        page.MaximumRestarts.Text = "3";
        await page.Check;

        Assert.Equal(PostSetupLaunch.AfterOobe, options.Launch);
        Assert.False(options.WaitForNetwork);
        Assert.Equal(60, options.NetworkTimeoutSeconds);
        Assert.True(options.RebootWhenDone);
        Assert.False(options.CleanupAnswerFiles);
        Assert.False(options.DeletePayloadWhenDone);
        Assert.True(options.WingetUseClientModule);
        Assert.Equal(3, options.MaximumRestarts);
        Assert.Equal(@"C:\Journaux", options.LogDirectory);
        Assert.Equal("http://interne/install.ps1", options.ChocolateyBootstrapUrl);
        Assert.NotNull(page.ChocolateyUrl.Issue);
        Assert.True(host.Session.IsDirty);

        page.NetworkTimeout.Text = "0";
        Assert.Equal(60, options.NetworkTimeoutSeconds);
        Assert.NotNull(page.NetworkTimeout.Issue);

        host.Session.LoadPreset(new Preset(), null);
        Assert.Equal(PostSetupLaunch.Automatic, page.Launch);
        Assert.True(page.WaitForNetwork);
        Assert.Equal("300", page.NetworkTimeout.Text);
        Assert.Null(page.NetworkTimeout.Issue);
    });

    [Fact]
    public void PreviewShowsTheFilesOfTheBuild() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(new ScriptItem { Name = "Marque", Content = "'marqueur-unique'" }));
        var page = await host.OpenAsync<PostSetupViewModel>();
        Assert.Empty(page.Files);

        page.SelectedTab = 2;
        await page.Preview;

        Assert.Null(page.PreviewError);
        Assert.Contains(page.Files, f => f.Name == "SetupComplete.cmd" && f.Path == @"Windows\Setup\Scripts\SetupComplete.cmd");
        page.SelectedFile = page.Files.Single(f => f.Content.Contains("marqueur-unique", StringComparison.Ordinal));
        page.CopyFileCommand.Execute(null);
        Assert.Contains("marqueur-unique", host.Host.Clipboard.Text);

        Assert.Equal(@"Lancement — Automatique (SetupComplete.cmd, FirstBoot\PostOobe, tâche au démarrage)", page.PreviewLaunch);

        page.Launch = PostSetupLaunch.FirstLogon;
        await page.Preview;
        Assert.Equal("Lancement — Première session (tâche au démarrage)", page.PreviewLaunch);
        Assert.DoesNotContain(page.Files, f => f.Name == "SetupComplete.cmd");

        page.List.RemoveCommand.Execute(null);
        await page.Preview;
        Assert.DoesNotContain(page.Files, f => f.Content.Contains("marqueur-unique", StringComparison.Ordinal));
        Assert.Null(page.PreviewLaunch);
    });

    [Fact]
    public void LaunchShowsItsOwnIssue() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(new ScriptItem { Name = "Réglages", Content = "'x'", RestartAfter = RestartBehavior.Always }));
        var page = await host.OpenAsync<PostSetupViewModel>();
        await page.Check;
        Assert.Null(page.LaunchIssue);
        Assert.Equal(["Automatique", "SetupComplete.cmd", "Après l'OOBE", "Avant l'OOBE", "Première session"], page.Launches.Select(l => l.Label));

        page.Launch = PostSetupLaunch.BeforeOobe;
        await page.Check;
        Assert.NotNull(page.LaunchIssue);

        page.Launch = PostSetupLaunch.AfterOobe;
        await page.Check;
        Assert.Null(page.LaunchIssue);
    });

    private static Preset CreatePreset(params ScriptItem[] items)
    {
        var preset = new Preset();
        preset.PostSetup.Scripts.AddRange(items);
        return preset;
    }
}
