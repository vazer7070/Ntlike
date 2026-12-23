using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Linux.Scripts;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;

namespace Ntlike.App.Tests.ViewModels.Linux;

/// <summary>Page « Scripts » d'une image Linux.</summary>
public sealed class LinuxScriptsViewModelTests
{
    [Fact]
    public void Every_moment_has_a_label_in_order() =>
        Assert.Equal(Enum.GetValues<LinuxScriptMoment>(), LinuxScriptItemViewModel.AllMoments.Select(m => m.Value));

    [Fact]
    public void Every_property_is_written() => UiThread.Run(async () =>
    {
        using var bench = new LinuxPageBench();
        var page = await bench.OpenAsync<LinuxScriptsViewModel>();
        page.NewScriptCommand.Execute(null);
        var item = (LinuxScriptItemViewModel)page.List.Selected!;
        item.NameField.Text = "Pare-feu";
        item.Content.Text = "#!/usr/bin/env python3\r\nprint(1)\r\n";
        item.Arguments.Text = "--jeton {secret}";
        item.SuccessExitCodes.Text = "0, 3";
        item.Timeout.Text = "5";
        item.Moment = LinuxScriptMoment.FirstBoot;
        item.RestartAfter = RestartBehavior.Always;
        item.NeedsNetwork = true;
        item.ContinueOnError = true;
        item.Enabled = false;
        item.Conditions.Models.Text = "Latitude*";
        item.SecretArguments.Mode = SecretMode.Protected;
        item.SecretArguments.Password = "secret";

        var script = Assert.Single(bench.Linux.Scripts.Items);
        page.EditDelay = TimeSpan.Zero;
        item.Enabled = true;
        item.Content.Text = string.Empty;
        await page.Checking;
        Assert.NotNull(item.Content.Issue);
        item.Content.Text = "#!/usr/bin/env python3\r\nprint(1)\r\n";
        item.Enabled = false;
        Assert.Equal("#!/usr/bin/env python3\nprint(1)\n", script.Content);
        Assert.Equal("python3", item.Summary);
        Assert.Equal(["Latitude*"], script.Conditions!.Models);
        Assert.Equal(
            ("Pare-feu", "--jeton {secret}", 5, LinuxScriptMoment.FirstBoot, RestartBehavior.Always, true, true, false),
            (script.Name, script.Arguments, script.TimeoutMinutes, script.Moment, script.RestartAfter, script.NeedsNetwork, script.ContinueOnError, script.Enabled));
        Assert.Equal([0, 3], script.SuccessExitCodes);
        Assert.NotNull(script.SecretArguments);
        Assert.DoesNotContain("\"secret\"", NtlikeJson.Serialize(bench.Session.Preset), StringComparison.Ordinal);
        Assert.True(bench.TakeDirty());

        item.UseFile = true;
        item.File.Text = @"D:\regles.sh";
        Assert.Equal((@"D:\regles.sh", null), (script.Path, script.Content));
        Assert.Equal("Fichier, regles.sh", item.Summary);
    });

    [Fact]
    public void Files_are_added_checked_and_embedded() => UiThread.Run(async () =>
    {
        using var bench = new LinuxPageBench();
        bench.Inputs.AddText(@"C:\Presets\a.sh", "#!/bin/sh\nexit 0\n");
        var page = await bench.OpenAsync<LinuxScriptsViewModel>();
        page.EditDelay = TimeSpan.Zero;
        page.AddFiles([@"C:\Presets\a.sh", @"D:\absent.sh"]);
        Assert.Equal([("a", @"{preset}\a.sh"), ("absent", @"D:\absent.sh")], bench.Linux.Scripts.Items.Select(s => (s.Name, s.Path)));
        await page.Checking;
        Assert.Null(page.List.Items[0].Attention);
        Assert.Equal("Fichier introuvable.", page.List.Items[1].Attention?.Message);

        ((LinuxScriptItemViewModel)page.List.Items[0]).EmbedCommand.Execute(null);
        Assert.Equal(("#!/bin/sh\nexit 0\n", null), (bench.Linux.Scripts.Items[0].Content, bench.Linux.Scripts.Items[0].Path));
        ((LinuxScriptItemViewModel)page.List.Items[1]).EmbedCommand.Execute(null);
        Assert.Contains(bench.Host.Dialogs.Messages, m => m.Kind == "error" && m.Message == "Fichier introuvable : absent.sh");
    });

    [Fact]
    public void Scripts_follow_their_moment_and_reload() => UiThread.Run(async () =>
    {
        using var bench = new LinuxPageBench();
        bench.Linux.Scripts.Items.AddRange([new() { Name = "fin", Content = "x", Moment = LinuxScriptMoment.FirstLogin }, new() { Name = "début", Content = "x", Moment = LinuxScriptMoment.ImageStart }]);
        var page = await bench.OpenAsync<LinuxScriptsViewModel>();
        page.EditDelay = TimeSpan.Zero;
        Assert.Equal(["début", "fin"], page.List.Items.Select(i => i.Name));

        page.List.Selected = page.List.Items[0];
        page.List.MoveDownCommand.Execute(null);
        Assert.Equal(["début", "fin"], bench.Linux.Scripts.Items.Select(s => s.Name));
        Assert.All(bench.Linux.Scripts.Items, s => Assert.Equal(LinuxScriptMoment.FirstLogin, s.Moment));

        page.List.DuplicateCommand.Execute(null);
        Assert.Equal(3, bench.Linux.Scripts.Items.Count);
        ((LinuxScriptItemViewModel)page.List.Items[2]).Timeout.Text = "-1";
        Assert.NotNull(page.List.Items[2].Attention);

        bench.Session.LoadPreset(new Preset { System = PresetSystem.Linux }, null);
        Assert.Empty(page.List.Items);
    });
}
