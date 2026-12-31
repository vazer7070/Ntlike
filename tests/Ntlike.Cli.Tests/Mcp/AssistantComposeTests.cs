using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Compose;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Trials;
using Ntlike.Tests.Shared;

namespace Ntlike.Cli.Tests.Mcp;

/// <summary>Compositions et essais par un assistant : lire est libre, construire, publier et effacer attendent la personne.</summary>
public sealed class AssistantComposeTests : IDisposable
{
    private const string Build = "26200.8037", Password = "Secret-9876";

    private readonly CliTestHost _host = CliTestHost.Windows();
    private readonly FakeWindowsTools _tools = new();
    private readonly TemporaryDirectory _folder = new();
    private readonly FakeTrialHost _trials = new() { States = [TrialSamples.Over, TrialSamples.Over] };

    public AssistantComposeTests()
    {
        _host.Width = 400;
        var files = LocalPathFileSystem.ForThisComputer();
        _host.Services.AddSingleton<IFileSystem>(files);
        _host.Services.AddSingleton<IProcessRunner>(_tools);
        _host.Services.AddSingleton<IImageInventory>(_tools);
        _host.Services.AddSingleton<IDismServiceFactory>(new Factory(_tools));
        _host.Services.AddSingleton<ITrialHost>(_trials);
        _host.Services.AddSingleton(sp => new TrialRunner(_trials, sp.GetRequiredService<ITrialDiskReader>(), files, sp.GetRequiredService<TrialStore>()) { Delay = (_, _) => Task.CompletedTask });
        FakeWindowsTools.Media(Source, "26200.8000", "Core", "Professional");
        const string name = "windows11.0-kb5100001-x64_0000000000000000000000000000000000000001.msu";
        _host.Updates.Contents[name] = FakeWindowsTools.CumulativeFile(Build);
        _host.Updates.Add(1, $"2026-01 Cumulative Update for Windows 11, version 25H2 for x64-based Systems (KB5100001) ({Build})", "2026-01-09", name);
    }

    private string Source => _folder.File("support");

    private string Workspace => _folder.File("travail");

    private string Image => Path.Combine(Workspace, "Output", "Bureautique.iso");

    public void Dispose()
    {
        _host.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public async Task Compositions_are_read_freely_and_built_with_the_persons_agreement()
    {
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);
        object build = new { action = "build", nom = "Bureautique", workspace = Workspace, ifNewer = true };
        object set = new { action = "set", nom = "Bureautique", source = Source, edition = new[] { "Professional" }, preset = "none", workspace = Workspace };

        // Refusé : rien n'est gardé.
        Assert.Contains("n'a pas donné son accord", (await session.CallAsync("compose_run", set)).Error);
        Assert.Empty((JsonArray)(await session.CallAsync("compose", new { action = "list", workspace = Workspace })).Data!);
        Assert.Contains("introuvable", (await session.CallAsync("compose_run", build)).Error);
        Assert.Contains("Il manque « nom »", (await session.CallAsync("compose_run", new { action = "build", workspace = Workspace })).Error);
        Assert.Contains("mise à jour planifiée", Assert.Single(session.Questions));

        session.Answer = "accept";
        var kept = await session.CallAsync("compose_run", set);
        Assert.False(kept.IsError, kept.Text);
        Assert.Equal("succeeded", await EndAsync(session));
        var asked = session.Questions.Count;
        var look = await session.CallAsync("compose", new { action = "check", nom = "Bureautique", workspace = Workspace });
        Assert.False(look.IsError, look.Text);
        Assert.Equal(("planned", true), ((string?)look.Data!["state"], (bool?)look.Data["needed"]));
        Assert.Contains("KB5100001", look.Text);
        Assert.Empty(_tools.Commands);
        Assert.Equal(asked, session.Questions.Count);

        await session.CallAsync("compose_run", build);
        Assert.Equal("succeeded", await EndAsync(session));
        Assert.Contains("refaire « Bureautique »", session.Questions[^1]);
        Assert.Contains("--if-newer", session.Questions[^1]);
        Assert.True(File.Exists(Image));
        var shown = await session.CallAsync("compose", new { action = "show", nom = "Bureautique", workspace = Workspace });
        Assert.Equal(FakeWindowsTools.Written(Build), (string?)shown.Data!["version"]);

        // La question dit quelle image sera remplacée ; oublier la composition laisse l'image.
        session.Answer = "decline";
        await session.CallAsync("compose_run", build);
        Assert.Contains("remplace ", session.Questions[^1]);
        session.Answer = "accept";
        await session.CallAsync("compose_run", new { action = "delete", nom = "Bureautique", workspace = Workspace });
        Assert.Equal("succeeded", await EndAsync(session));
        Assert.True(File.Exists(Image));
        Assert.Empty(new CompositionStore(Workspace).List());
    }

    [Fact]
    public async Task The_question_says_what_the_preset_runs_and_publishes_and_a_secret_is_typed_by_the_person()
    {
        var preset = TestPresets.Simple();
        preset.Commands.Add(new BuildCommandItem { Name = "Copie", Kind = BuildCommandKind.Cmd, Stage = BuildStage.AfterBuild, Content = "robocopy C:\\a D:\\b /MIR" });
        preset.Deployment.Wds.Enabled = true;
        preset.Deployment.Wds.RunImport = true;
        preset.Deployment.Wds.Server = "srv-wds";
        var file = _folder.Save(preset);
        new CompositionStore(Workspace).Save(new Composition { Name = "Parc", Preset = file, Trial = CompositionTrial.Required });
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true, showNames: true);
        object build = new { action = "build", nom = "Parc", workspace = Workspace, withoutTrial = true };

        await session.CallAsync("compose_run", build);

        var question = Assert.Single(session.Questions);
        Assert.Contains("robocopy C:\\a D:\\b /MIR", question);
        Assert.Contains("WDS sur srv-wds", question);
        Assert.Contains("sans l'essai demandé", question);
        Assert.Empty(_tools.Commands);

        await session.CallAsync("compose_run", new { action = "build", nom = "Parc", workspace = Workspace });
        Assert.Contains("essaie l'image dans une machine virtuelle", session.Questions[^1]);
        Assert.Empty(_tools.Commands);

        preset.Unattend.Enabled = true;
        preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "admin", Password = Core.Security.SecretValue.PromptAtBuild() });
        PresetSerializer.SaveFile(file, preset);
        var typed = await session.CallAsync("compose_run", build);
        Assert.Contains("À lancer par la personne : ntlike compose build Parc", typed.Error);
        Assert.Contains("À lancer par la personne : ntlike trial run", (await session.CallAsync("trial_run", new { action = "run", preset = file, image = Source, workspace = Workspace })).Error);
        Assert.Equal(2, session.Questions.Count);
    }

    /// <summary>Ce qui change entre la question et la réponse n'est pas construit.</summary>
    [Fact]
    public async Task What_was_agreed_is_what_is_built()
    {
        var file = _folder.Save(TestPresets.Simple());
        var store = new CompositionStore(Workspace);
        store.Save(new Composition { Name = "Parc", Source = Source, Preset = file });
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);
        session.Answer = "accept";
        session.Asked = () => store.Save(new Composition { Name = "Parc", Source = Source, Preset = file, Output = _folder.File("ailleurs.iso") });

        var changed = await session.CallAsync("compose_run", new { action = "build", nom = "Parc", workspace = Workspace });

        Assert.Contains("a changé depuis", changed.Error);
        Assert.Empty(_tools.Commands);
    }

    [Fact]
    public async Task Trials_are_read_freely_and_run_or_cleaned_with_the_persons_agreement()
    {
        var file = _folder.File("essai" + PresetSerializer.FileExtension);
        PresetSerializer.SaveFile(file, TrialSamples.Preset(Password));
        var image = _folder.Write("image.iso", "x");
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);

        var ready = await session.CallAsync("trial", new { action = "host", workspace = Workspace });
        Assert.Equal("ready", (string?)ready.Data!["state"]);
        Assert.Equal(0, _trials.Enabled);
        object run = new { action = "run", preset = file, image, workspace = Workspace };
        Assert.True((await session.CallAsync("trial_run", run)).IsError);
        Assert.Contains("ntlike trial run", Assert.Single(session.Questions));
        Assert.Empty(_trials.Calls);

        session.Answer = "accept";
        for (var i = 0; i < 2; i++)
        {
            _trials.Reset([TrialSamples.Over, TrialSamples.Over]);
            await session.CallAsync("trial_run", run);
            Assert.Equal("succeeded", await EndAsync(session));
            _host.Host.Now = _host.Host.Now.AddMinutes(5);
        }

        var asked = session.Questions.Count;
        var list = (JsonArray)(await session.CallAsync("trial", new { action = "list", workspace = Workspace })).Data!;
        Assert.Equal(2, list.Count);
        var show = await session.CallAsync("trial", new { action = "show", workspace = Workspace });
        Assert.False(show.IsError, show.Text);
        Assert.DoesNotContain(Password, show.Text);
        var compare = await session.CallAsync("trial", new { action = "compare", avant = (string?)list[1]!["id"], apres = (string?)list[0]!["id"], workspace = Workspace });
        Assert.False(compare.IsError, compare.Text);
        Assert.Equal(asked, session.Questions.Count);

        session.Answer = "decline";
        Assert.True((await session.CallAsync("trial_run", new { action = "clean", kept = true, workspace = Workspace })).IsError);
        Assert.Contains("ntlike trial clean --kept", session.Questions[^1]);
        session.Answer = "accept";
        await session.CallAsync("trial_run", new { action = "clean", kept = true, workspace = Workspace });
        Assert.Equal("succeeded", await EndAsync(session));
    }

    private static async Task<string?> EndAsync(McpSession session)
    {
        var state = await session.CallAsync("build", new { action = "state", wait = 50 });
        return (string?)state.Data!["state"] is "succeeded" ? "succeeded" : state.Text;
    }

    private sealed class Factory(IDismService dism) : IDismServiceFactory
    {
        public IDismService Create(DismServiceOptions options) => dism;
    }
}
