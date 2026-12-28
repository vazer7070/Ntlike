using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services.Finish;
using Ntlike.App.Tests.ViewModels.Finish;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.Tests.ViewModels.Linux;

/// <summary>La page « Appliquer » de Windows, avec une image Linux et un système Linux simulé.</summary>
public sealed class LinuxApplyTests
{
    [Fact]
    public void The_plan_is_shown_run_and_exported_without_windows() => UiThread.Run(async () =>
    {
        var linux = new FakeLinuxHost();
        using var host = Open(linux);
        host.Environment.IsWindows = false;
        host.Session.Preset.Linux.Packages.Remove.Add("snapd");
        var page = host.Get<ApplyViewModel>();
        await page.OnActivatedAsync();

        Assert.Equal(
            [(PreconditionStatus.Ok, "ubuntu.iso : Ubuntu 26.04"), (PreconditionStatus.Ok, "Essai")],
            page.PreconditionRows.Take(2).Select(r => (r.Status, r.Text)));
        Assert.Equal([("Paquets", "1 paquet retiré")], page.Summary.Select(l => (l.Page.Title, l.Text)));
        Assert.Equal(
            ["Ouverture du système Linux", "Ouverture de l'image", "Retrait d'un paquet", "Écrire l'identité de la construction", "Derniers retraits", "Système de fichiers", "Contenu du support", "Création de l'ISO", "Contrôle de l'ISO", "Fermeture du système Linux"],
            page.Plan!.Steps.Select(s => s.Title));
        Assert.DoesNotContain(page.IssueGroups, g => g.Severity == Ntlike.Core.Validation.IssueSeverity.Error);

        await page.ApplyCommand.ExecuteAsync(null);

        Assert.True(page.Run!.Result!.Success, string.Join('\n', host.Dialogs.Messages));
        Assert.Equal(["tools", "001-mount-sys-system", "002-packages-remove", "003-build-identity", "004-packages-remove-last", "005-pack-sys-system", "006-media", "007-iso", "008-check"], linux.Scripts);
        Assert.Equal(linux.Opened, linux.Closed);

        host.Dialogs.FilesToSave.Enqueue(Path.Combine(host.Workspace, "construction.sh"));
        await page.ExportScriptCommand.ExecuteAsync(null);
        Assert.StartsWith("#!/bin/bash", await File.ReadAllTextAsync(page.ExportedScript!.Path));
        Assert.StartsWith("essai ", page.ExportedScript.LaunchCommand);
    });

    /// <summary>Un aperçu devient un script qui demande chaque secret, et la page nomme les mêmes.</summary>
    [Fact]
    public void The_exported_script_asks_the_secrets_the_page_names() => UiThread.Run(async () =>
    {
        using var host = Open(new FakeLinuxHost());
        host.Session.Preset.Linux.Identity.Accounts.Add(new() { Name = "alice", Password = SecretValue.PromptAtBuild() });
        host.Session.Preset.Linux.Identity.Accounts.Add(new() { Name = "bruno", Password = SecretValue.PromptAtBuild() });
        var page = host.Get<ApplyViewModel>();
        await page.OnActivatedAsync();

        Assert.Equal(["Mot de passe de « alice »", "Mot de passe de « bruno »"], page.SensitiveFiles.Select(f => f.Path));
        foreach (var name in new[] { "construction.sh", "construction.ps1" })
        {
            host.Dialogs.FilesToSave.Enqueue(Path.Combine(host.Workspace, name));
            await page.ExportScriptCommand.ExecuteAsync(null);

            Assert.EndsWith(name, page.ExportedScript?.Path);
            var script = await File.ReadAllTextAsync(page.ExportedScript!.Path);
            Assert.Contains("Mot de passe de « bruno »", script);
            Assert.DoesNotContain("Secret-non-resolu", script);
        }
    });

    [Fact]
    public void A_missing_host_and_a_wrong_name_open_their_pages() => UiThread.Run(async () =>
    {
        using var host = Open(new FakeLinuxHost { Problem = "WSL 2 n'est pas installé" });
        host.Session.Preset.Linux.Packages.Remove.Add("paquet interdit");
        var page = host.Get<ApplyViewModel>();
        await page.OnActivatedAsync();

        Assert.Contains(page.PreconditionIssues, p => p.Text.Contains("WSL 2 n'est pas installé", StringComparison.Ordinal));
        Assert.False(page.ApplyCommand.CanExecute(null));
        Assert.True(page.SimulateCommand.CanExecute(null));
        var issue = page.IssueGroups.SelectMany(g => g.Issues).Single(i => i.Code == "NTL-LPKG-101");
        Assert.Equal(nameof(LinuxPackagesViewModel), issue.Page!.PageTypeName);
    });

    private static FinishHost Open(ILinuxHost linux)
    {
        var host = new FinishHost(services => services.AddSingleton(linux));
        host.Session.LoadPreset(new Preset { Name = "Ubuntu", System = PresetSystem.Linux }, null);
        host.Session.SourcePath = @"D:\ISO\ubuntu.iso";
        host.Session.LinuxImage = new LinuxImageInfo
        {
            Kind = LinuxImageKind.Casper,
            Family = LinuxFamily.Debian,
            Name = "Ubuntu 26.04",
            Layers = [new LinuxLayer("minimal", 2048, 4096)],
        };
        return host;
    }

    private sealed class FakeLinuxHost : ILinuxHost
    {
        public string Name => "Essai";

        public string? Problem { get; init; }

        public List<string> Scripts { get; } = [];

        public int Opened { get; private set; }

        public int Closed { get; private set; }

        public string ScriptCommand(string path) => "essai " + path;

        public Task<ILinuxSession> OpenAsync(CancellationToken cancellationToken = default)
        {
            Opened++;
            return Task.FromResult<ILinuxSession>(new Session(this));
        }

        private sealed class Session(FakeLinuxHost host) : ILinuxSession
        {
            public Task<int> RunAsync(LinuxScript script, Action<string> output, CancellationToken cancellationToken = default)
            {
                host.Scripts.Add(script.Name);
                return Task.FromResult(0);
            }

            public ValueTask DisposeAsync()
            {
                host.Closed++;
                return ValueTask.CompletedTask;
            }
        }
    }
}
