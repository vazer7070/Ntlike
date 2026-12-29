using System.Text.Json.Nodes;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Cli.Tests.Mcp;

/// <summary>Modifications d'un fichier preset par un assistant : rien n'est perdu sans qu'une personne l'accepte, et tout s'annule.</summary>
public sealed class AssistantEditTests : IDisposable
{
    private const string Media = @"C:\Media\Win11";

    private readonly TemporaryDirectory _directory = new();
    private readonly CliTestHost _host = CliTestHost.Windows();

    public AssistantEditTests()
    {
        _host.Dism.Images = [TestPresets.Edition()];
        _host.Files.Add(Media + @"\sources\install.wim").Add(Media + @"\sources\boot.wim").Add(Media + @"\setup.exe");
        _host.Runner.Handler = _ => FakeProcessRunner.Ok();
    }

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    private static JsonObject Edit(string file, string path, JsonNode value) => new()
    {
        ["action"] = "edit",
        ["preset"] = file,
        ["operations"] = new JsonArray(new JsonObject { ["op"] = "add", ["path"] = path, ["value"] = value }),
    };

    /// <summary>Un fichier qui n'est pas un preset, ou un preset d'une version plus récente, perdrait ce que NTLike n'y connaît pas.</summary>
    [Theory]
    [InlineData("""{ "name": "mon-site", "scripts": { "build": "vite" }, "dependencies": { "vite": "7.0.0" } }""", "scripts, dependencies")]
    [InlineData("""{ "schemaVersion": 1, "name": "Poste", "output": { "formatDeDemain": 3 } } // fin""", "output.formatDeDemain")]
    public async Task UnknownSettings_AreNotErasedWithoutAsking(string content, string shown)
    {
        var file = _directory.File("package.json");
        File.WriteAllText(file, content);
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);
        var edit = Edit(file, "description", "x");
        var preview = (JsonObject)edit.DeepClone();
        preview["whatIf"] = true;

        var lost = (JsonArray)(await session.CallAsync("preset_edit", preview)).Data!["lost"]!;
        Assert.Equal(shown, string.Join(", ", lost.Select(p => (string?)p)));
        Assert.Empty(session.Questions);

        Assert.True((await session.CallAsync("preset_edit", edit)).IsError);
        Assert.Contains("n'y connaît pas : " + shown, Assert.Single(session.Questions));
        Assert.Equal(content, File.ReadAllText(file));

        session.Answer = "accept";
        Assert.True((bool?)(await session.CallAsync("preset_edit", edit)).Data!["written"]);
        Assert.NotEqual(content, File.ReadAllText(file));
        Assert.False((await session.CallAsync("preset_edit", new { action = "undo", preset = file })).IsError);
        Assert.Equal(content, File.ReadAllText(file));
    }

    [Fact]
    public async Task ParallelEdits_AreAllKept()
    {
        var file = _directory.Save(TestPresets.Simple());
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);

        var answers = await Task.WhenAll(Enumerable.Range(0, 12).Select(i =>
            session.CallAsync("preset_edit", Edit(file, "/commands/-", new JsonObject { ["name"] = $"C{i}", ["kind"] = "cmd", ["content"] = "echo" }))));

        Assert.All(answers, a => Assert.True((bool?)a.Data?["written"], a.Text));
        Assert.Equal(12, PresetSerializer.LoadFile(file).Preset.Commands.Select(c => c.Name).Distinct().Count());
        Assert.DoesNotContain(Directory.EnumerateFiles(Path.GetDirectoryName(file)!), f => f.EndsWith(".tmp", StringComparison.Ordinal));
    }

    /// <summary>Chaque annulation remonte d'une modification, jusqu'au fichier exact d'origine, mot de passe en clair compris.</summary>
    [Fact]
    public async Task Undo_GoesBackStepByStep_ToTheExactFile()
    {
        var file = _directory.Save(TestPresets.WithSecrets());
        var original = File.ReadAllBytes(file);
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);
        foreach (var name in new[] { "Un", "Deux", "Trois" })
        {
            Assert.False((await session.CallAsync("preset_edit", Edit(file, "name", name))).IsError);
        }

        foreach (var expected in new[] { "Deux", "Un" })
        {
            Assert.False((await session.CallAsync("preset_edit", new { action = "undo", preset = file })).IsError);
            Assert.Equal(expected, PresetSerializer.LoadFile(file).Preset.Name);
        }

        Assert.False((await session.CallAsync("preset_edit", new { action = "undo", preset = file })).IsError);
        Assert.Equal(original, File.ReadAllBytes(file));
        Assert.Contains("Aucune version", (await session.CallAsync("preset_edit", new { action = "undo", preset = file })).Error);
        Assert.Equal(original, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task Undo_LeavesWhatThePersonChangedSince()
    {
        var file = _directory.Save(TestPresets.Simple());
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);
        await session.CallAsync("preset_edit", Edit(file, "name", "Assistant"));
        var mine = File.ReadAllText(file).Replace("Assistant", "Personne", StringComparison.Ordinal);
        File.WriteAllText(file, mine);

        Assert.Contains("a changé depuis", (await session.CallAsync("preset_edit", new { action = "undo", preset = file })).Error);
        Assert.Equal(mine, File.ReadAllText(file));
    }

    /// <summary>Serveur relancé : il ne reste que l'historique, qui n'a gardé aucun mot de passe en clair.</summary>
    [Fact]
    public async Task Undo_FromTheHistory_KeepsThePasswordsOfTheFile_AndSaysWhichAreGone()
    {
        var preset = TestPresets.WithSecrets();
        preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "parti", Password = SecretValue.FromPlain("Mot-De-Passe-Parti-1") });
        var file = _directory.Save(preset);
        await using (var first = await McpSession.OpenAsync(_host, allowChanges: true))
        {
            var edited = await first.CallAsync("preset_edit", new
            {
                action = "edit",
                preset = file,
                operations = new object[] { new { op = "replace", path = "name", value = "Autre" }, new { op = "remove", path = "unattend.localAccounts[1]" } },
            });
            Assert.False(edited.IsError, edited.Text);
        }

        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);
        var undone = await session.CallAsync("preset_edit", new { action = "undo", preset = file });

        Assert.False(undone.IsError, undone.Text);
        var restored = PresetSerializer.LoadFile(file).Preset;
        Assert.Equal(preset.Name, restored.Name);
        Assert.Equal((SecretStorage.Plain, TestPresets.JoinPassword), (restored.Domain.Password!.Storage, restored.Domain.Password.Data));
        Assert.Equal((SecretStorage.Plain, TestPresets.AccountPassword), (restored.Unattend.LocalAccounts[0].Password!.Storage, restored.Unattend.LocalAccounts[0].Password!.Data));
        Assert.NotEqual(SecretStorage.Plain, restored.Unattend.LocalAccounts[1].Password!.Storage);
        Assert.Equal("unattend.localAccounts[1].password", (string?)Assert.Single((JsonArray)undone.Data!["secretsNotRestored"]!)!["path"]);
    }

    /// <summary>Le contenu contrôlé est celui qui est construit : une modification arrivée entre-temps attend la construction suivante.</summary>
    [Fact]
    public async Task ABuild_RunsThePresetThatWasChecked_NotTheOneWrittenMeanwhile()
    {
        var file = _directory.Save(TestPresets.Simple());
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);
        var changed = 0;

        // Le contrôle lit la source après le preset : la modification arrive entre lui et la construction.
        _host.Dism.OnRead = () =>
        {
            if (Interlocked.Exchange(ref changed, 1) == 0)
            {
                var preset = TestPresets.Simple();
                preset.Commands.Add(new BuildCommandItem { Name = "Glissée", Kind = BuildCommandKind.Cmd, Stage = BuildStage.BeforeBuild, Content = "echo COMMANDE-GLISSEE" });
                PresetSerializer.SaveFile(file, preset);
            }
        };

        var started = await session.CallAsync("build_run", new { action = "start", preset = file, source = Media, workspace = @"C:\NTLike" });
        Assert.False(started.IsError, started.Text);
        var state = await session.CallAsync("build", new { action = "state", wait = 30 });

        Assert.Equal(1, changed);
        Assert.Empty(session.Questions);
        Assert.DoesNotContain("Glissée", state.Text);
        Assert.DoesNotContain("Glissée", started.Text);
    }
}
