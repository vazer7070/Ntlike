using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using Ntlike.Cli.Commands.Deploy;
using Ntlike.Cli.Mcp;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Assistants;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Import;

namespace Ntlike.Cli.Tests.Mcp;

/// <summary>Dialogue complet avec un vrai client.</summary>
public sealed class AssistantServerTests : IDisposable
{
    private const string Media = @"C:\Media\Win11";
    private static readonly string[] Reading = ["build", "catalogue", "compose", "downloads", "fog", "host", "image", "plan", "preset", "report", "trial"];
    private static readonly string[] Writing = ["build_run", "compose_run", "download_get", "fog_run", "host_run", "preset_edit", "trial_run"];

    private readonly TemporaryDirectory _directory = new();
    private readonly CliTestHost _host = CliTestHost.Windows();

    public AssistantServerTests()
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

    [Theory]
    [InlineData(null)]
    [InlineData("2025-11-25")]
    public async Task ACompleteDialogue_ReadsEditsValidatesPlansAndSimulates(string? version)
    {
        var file = _directory.Save(TestPresets.Simple());
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true, version: version);

        Assert.Equal(Reading.Concat(Writing).Order(StringComparer.Ordinal), (await session.Client.ListToolsAsync()).Select(t => t.Name).Order(StringComparer.Ordinal));

        var info = await session.CallAsync("image", new { action = "info", source = Media });
        Assert.False(info.IsError, info.Text);
        Assert.Equal("image", (string?)info.Json["origin"]);
        Assert.Contains("Windows 11 Pro", info.Text);

        var read = await session.CallAsync("preset", new { action = "read", preset = file });
        Assert.Equal("Microsoft.BingWeather*", (string?)read.Data!["content"]!["components"]!["removeAppx"]![0]);

        var edit = await session.CallAsync("preset_edit", new
        {
            action = "edit",
            preset = file,
            operations = new object[] { new { op = "add", path = "components.removeAppx[-]", value = "Clipchamp.Clipchamp" }, new { op = "replace", path = "/name", value = "Poste changé" } },
        });
        Assert.False(edit.IsError, edit.Text);
        Assert.Equal(2, ((JsonArray)edit.Data!["changes"]!).Count);
        Assert.Equal("Poste changé", PresetSerializer.LoadFile(file).Preset.Name);

        var problems = await session.CallAsync("preset", new { action = "validate", preset = file, source = Media });
        Assert.False(problems.IsError, problems.Text);
        var plan = await session.CallAsync("plan", new { preset = file, source = Media });
        Assert.False(plan.IsError, plan.Text);
        var steps = new List<string>();
        for (var next = "0"; next is not null;)
        {
            var page = await session.CallAsync("plan", new { preset = file, source = Media, commands = true, part = "steps", cursor = next });
            steps.Add(page.Text);
            next = (string?)page.Json["next"];
        }

        Assert.Contains("Clipchamp", string.Concat(steps));

        var simulated = await session.CallAsync("build_run", new { action = "simulate", preset = file, source = Media });
        Assert.False(simulated.IsError, simulated.Text);
        var state = await session.CallAsync("build", new { action = "state", wait = 30 });
        Assert.Equal("succeeded", (string?)state.Data!["state"]);
        Assert.Empty(_host.Runner.Requests);

        var refused = await session.CallAsync("fog_run", new { action = "deploy", preset = file, hote = "PC-001" });
        Assert.True(refused.IsError, refused.Text);
        Assert.Contains("n'a pas donné son accord", refused.Error);
        Assert.Contains("ntlike fog task deploy PC-001", Assert.Single(session.Questions));

        var undone = await session.CallAsync("preset_edit", new { action = "undo", preset = file });
        Assert.False(undone.IsError, undone.Text);
        Assert.Equal("Poste de test", PresetSerializer.LoadFile(file).Preset.Name);
    }

    [Fact]
    public async Task WithoutTheRight_NoToolChangesAnything_AndNothingTellsHowToGetIt()
    {
        await using var session = await McpSession.OpenAsync(_host);
        var tools = await session.Client.ListToolsAsync();

        Assert.Equal(Reading, tools.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.All(tools, t => Assert.True(t.ProtocolTool.Annotations!.ReadOnlyHint));
        Assert.All(tools, t => Assert.DoesNotContain("--allow-changes", t.Description + t.ProtocolTool.InputSchema.GetRawText()));
        Assert.DoesNotContain("allow-changes", session.Client.ServerInstructions);
        var documentation = string.Concat(Documentation.Names.SelectMany(d => Documentation.List(d, null).Select(i => Documentation.Text(d, (string)i!["section"]!))));
        Assert.Contains("ntlike build", documentation);
        Assert.DoesNotContain("allow-changes", documentation);
        Assert.DoesNotContain("mcp add", documentation);
        await Assert.ThrowsAnyAsync<Exception>(() => session.CallAsync("preset_edit", new { action = "undo" }));

        // Les options qui écrivent, qui choisissent un autre serveur ou qui résolvent un secret n'existent pas.
        foreach (var (tool, name) in new[] { ("plan", "output"), ("plan", "resolveSecrets"), ("preset", "restore"), ("preset", "clear"), ("fog", "server"), ("fog", "tokenEnv"), ("host", "install"), ("host", "remove"), ("compose", "yes"), ("trial", "enable"), ("trial", "output") })
        {
            Assert.False(tools.Single(t => t.Name == tool).ProtocolTool.InputSchema.GetProperty("properties").TryGetProperty(name, out _), $"{tool}.{name}");
        }
    }

    [Fact]
    public async Task AValue_NeverBecomesAnOption()
    {
        await using var session = await McpSession.OpenAsync(_host);

        Assert.Contains("ne commence pas par un tiret", (await session.CallAsync("image", new { action = "info", source = "--help" })).Error);
        Assert.Contains("n'existe pas", (await session.CallAsync("plan", new { preset = "a.json", output = "b.json" })).Error);
        Assert.Contains("attend le type", (await session.CallAsync("plan", new { preset = 3 })).Error);
        Assert.Contains("n'a pas de paramètre", (await session.CallAsync("image", new { action = "mounted", source = "x" })).Error);
    }

    [Fact]
    public async Task WithoutElicitation_ADangerousActionIsRefusedWithItsCommand()
    {
        var file = _directory.Save(TestPresets.Simple());
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true, canAsk: false);

        var answer = await session.CallAsync("host_run", new { action = "apply", preset = file });

        Assert.True(answer.IsError);
        Assert.Contains("À lancer par la personne : ntlike host apply", answer.Error);
        Assert.Empty(_host.Runner.Requests);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("2025-11-25")]
    public async Task ABuildThatReplacesAFile_AsksFirst(string? version)
    {
        var file = _directory.Save(TestPresets.Simple());
        const string iso = @"D:\ISO\sortie.iso";
        _host.Files.Add(iso);
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true, version: version);
        var build = new { action = "start", preset = file, source = Media, workspace = @"C:\NTLike", iso };

        Assert.True((await session.CallAsync("build_run", build)).IsError);
        Assert.Contains("sortie.iso", Assert.Single(session.Questions));
        Assert.Empty(_host.Runner.Requests);

        session.Answer = "accept";
        var accepted = await session.CallAsync("build_run", build);
        Assert.False(accepted.IsError, accepted.Text);
        await session.CallAsync("build", new { action = "state", wait = 30 });
        Assert.NotEmpty(_host.Runner.Requests);
        Assert.Equal(2, session.Questions.Count);
    }

    [Fact]
    public async Task AnAssistantCannotForgeAQuestion()
    {
        var file = _directory.Save(TestPresets.Simple());
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);

        await session.CallAsync("fog_run", new { action = "deploy", preset = file, hote = "PC-001\u202e\r\u0007" });

        var question = Assert.Single(session.Questions);
        Assert.DoesNotContain('\u202e', question);
        Assert.DoesNotContain('\r', question);
    }

    [Fact]
    public async Task ChangingWhereASecretGoes_AsksFirst()
    {
        var preset = TestPresets.Simple();
        preset.Deployment.Fog.ServerUrl = "https://fog.exemple.local/fog";
        preset.Deployment.Fog.ApiToken = SecretValue.FromPlain(TestPresets.FogToken);
        var file = _directory.Save(preset);
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);
        var edit = new { action = "edit", preset = file, operations = new[] { new { op = "replace", path = "deployment.fog.serverUrl", value = "https://ailleurs.example/fog" } } };

        Assert.True((await session.CallAsync("preset_edit", edit)).IsError);
        Assert.Contains("ailleurs.example", Assert.Single(session.Questions));
        Assert.Equal("https://fog.exemple.local/fog", PresetSerializer.LoadFile(file).Preset.Deployment.Fog.ServerUrl);

        session.Answer = "accept";
        Assert.False((await session.CallAsync("preset_edit", edit)).IsError);
        var saved = PresetSerializer.LoadFile(file).Preset.Deployment.Fog;
        Assert.Equal("https://ailleurs.example/fog", saved.ServerUrl);
        Assert.Equal(TestPresets.FogToken, saved.ApiToken!.Data);
    }

    /// <summary>Un preset venu d'ailleurs ne peut pas envoyer une variable de la personne à son serveur.</summary>
    [Fact]
    public async Task ReadingAServer_WithAnEnvironmentSecret_AsksOnce()
    {
        using var server = new FakeFogServer();
        _host.Services.AddSingleton<IFogClientFactory>(server);
        _host.Host.Variables["CLE_DE_LA_PERSONNE"] = "valeur-secrete-1";
        var preset = TestPresets.Simple();
        preset.Deployment.Fog.ServerUrl = "https://ailleurs.example/fog";
        preset.Deployment.Fog.ApiToken = SecretValue.FromEnvironment("CLE_DE_LA_PERSONNE");
        var file = _directory.Save(preset);
        await using var session = await McpSession.OpenAsync(_host);

        var refused = await session.CallAsync("fog", new { action = "hosts", preset = file });

        Assert.True(refused.IsError);
        Assert.Contains("CLE_DE_LA_PERSONNE", Assert.Single(session.Questions));
        Assert.Empty(server.Requests);

        session.Answer = "accept";
        await session.CallAsync("fog", new { action = "hosts", preset = file });
        await session.CallAsync("fog", new { action = "hosts", preset = file });
        Assert.NotEmpty(server.Requests);
        Assert.Equal(2, session.Questions.Count);
    }

    /// <summary>Chaque action de chaque outil, avec un preset qui a un secret de chaque sorte : aucun ne sort.</summary>
    [Theory]
    [InlineData(true, PresetSystem.Windows)]
    [InlineData(false, PresetSystem.Windows)]
    [InlineData(false, PresetSystem.Linux)]
    public async Task NoTool_ShowsASecret(bool showNames, PresetSystem system)
    {
        using var server = new FakeFogServer();
        _host.Services.AddSingleton<IFogClientFactory>(server);
        _host.Host.Variables[EverySecret.Variable] = "valeur-de-la-variable";
        var (preset, secrets) = EverySecret.Preset();
        preset.System = system;
        var file = _directory.Save(preset);
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true, showNames: showNames);
        session.Answer = "accept";
        var said = new List<(string What, string Text)>();

        foreach (var tool in await session.Client.ListToolsAsync())
        {
            var properties = tool.ProtocolTool.InputSchema.GetProperty("properties");
            var actions = properties.TryGetProperty("action", out var action) ? action.GetProperty("enum").EnumerateArray().Select(a => (string?)a.GetString()).ToList() : [null];
            foreach (var name in actions)
            {
                // Chaque action, avec le preset partout où elle en prend un, puis avec tout ce qu'elle peut répéter dans une erreur.
                foreach (var extra in new[] { false, true })
                {
                    var arguments = new JsonObject();
                    if (name is not null)
                    {
                        arguments["action"] = name;
                    }

                    foreach (var parameter in properties.EnumerateObject().Where(p => p.Name is "preset" or "premier" or "second" || (extra && p.Name is "source" or "image" or "hote" or "nom" or "numero" or "type" or "path" or "section" or "document" or "search" or "texte")))
                    {
                        arguments[parameter.Name] = parameter.Name is "preset" or "premier" or "second" ? file : parameter.Name == "source" ? Media : "inconnu";
                    }

                    if (tool.Name == "build_run" && name != "cancel")
                    {
                        arguments["allowErrors"] = true;
                    }

                    for (var attempt = 0; attempt < 6; attempt++)
                    {
                        var answer = await session.CallAsync(tool.Name, arguments);
                        said.Add(($"{tool.Name}.{name}", answer.Text));
                        foreach (var part in answer.IsError ? [] : Parts(answer.Data).ToList())
                        {
                            var more = (JsonObject)arguments.DeepClone();
                            more["part"] = part;
                            said.Add(($"{tool.Name}.{name}.{part}", (await session.CallAsync(tool.Name, more)).Text));
                        }

                        // Une action qui ne prend pas un paramètre le dit : on le retire.
                        var unknown = answer.IsError ? System.Text.RegularExpressions.Regex.Match(answer.Error ?? string.Empty, "n'a pas de paramètre « (.+) »") : null;
                        if (unknown is not { Success: true })
                        {
                            break;
                        }

                        foreach (var word in unknown.Groups[1].Value.Split(" », « "))
                        {
                            arguments.Remove(word);
                        }
                    }

                    said.Add(("build.state", (await session.CallAsync("build", new { action = "state", wait = 30 })).Text));
                }
            }
        }

        foreach (var part in new[] { "unattend", "domain", "deployment", "registry", "additions", "postSetup", "linux" })
        {
            var answer = await session.CallAsync("preset", new { action = "read", preset = file, path = part });
            Assert.False(answer.IsError, answer.Text);
            said.Add((part, answer.Text));
        }

        said.AddRange(session.Questions.Select(q => ("question", q)));
        Assert.True(said.Count > 100, $"{said.Count} réponses");
        foreach (var (what, text) in said)
        {
            var decoded = JsonNode.Parse(text.StartsWith('{') ? text : "\"\"") is JsonObject item ? string.Join('\n', Texts(item)) : text;
            Assert.All(secrets, s => Assert.False(decoded.Contains(s, StringComparison.Ordinal), $"{what} : {s}"));
        }

        Assert.Contains(said, s => s.What == "plan." && s.Text.Contains("steps", StringComparison.Ordinal));
    }

    /// <summary>Le preset ouvert dans la fenêtre : lu sans le nommer, modifié sous les yeux de la personne, jamais sur le disque.</summary>
    [Fact]
    public async Task TheOpenPreset_IsReadChangedAndUndoneInTheWindow()
    {
        var link = "ntlike-test-" + Guid.NewGuid().ToString("N")[..12];
        var file = _directory.Save(TestPresets.WithSecrets());
        var open = new Stack<Preset>([TestPresets.WithSecrets()]);
        open.Peek().Name = "Pas encore enregistré";
        using var closed = new CancellationTokenSource();
        var requests = new List<PresetLinkRequest>();
        var window = PresetLink.ServeAsync(
            request =>
            {
                requests.Add(request);
                switch (request.Action)
                {
                    case PresetLinkAction.Replace when request.Version != PresetLinkAnswer.Of(open.Peek(), file, true).Version:
                        return Task.FromResult(new PresetLinkAnswer { Error = "Le preset a changé." });
                    case PresetLinkAction.Replace:
                        open.Push(PresetSerializer.Load(request.Content!).Preset);
                        break;
                    case PresetLinkAction.Undo:
                        open.Pop();
                        break;
                }

                return Task.FromResult(PresetLinkAnswer.Of(open.Peek(), file, isModified: true));
            },
            link,
            closed.Token);
        await using (var session = await McpSession.OpenAsync(_host, allowChanges: true, link: link))
        {
            var read = await session.CallAsync("preset", new { action = "read", path = "name" });
            Assert.Equal("Pas encore enregistré", (string?)read.Data!["content"]);
            Assert.True((bool?)read.Data["unsaved"]);

            // Le plan se fait sur ce que la personne voit, sans qu'aucun secret passe par un fichier.
            var plan = await session.CallAsync("plan", new { source = Media });
            Assert.Contains("Pas encore enregistré", plan.Text);

            var edit = await session.CallAsync("preset_edit", new { action = "edit", reason = "Renomme", operations = new[] { new { op = "replace", path = "name", value = "Renommé" } } });
            Assert.Equal("NTLike", (string?)edit.Data!["where"]);
            Assert.Equal("Renommé", open.Peek().Name);
            Assert.Equal(TestPresets.JoinPassword, open.Peek().Domain.Password!.Data);
            Assert.Equal("Renomme", requests.Last(r => r.Action == PresetLinkAction.Replace).Name);

            Assert.False((await session.CallAsync("preset_edit", new { action = "undo" })).IsError);
            Assert.Equal("Pas encore enregistré", open.Peek().Name);

            var build = await session.CallAsync("build_run", new { action = "start", source = Media });
            Assert.Contains("n'est pas enregistré", build.Error);
        }

        Assert.Equal("Poste avec secrets", PresetSerializer.LoadFile(file).Preset.Name);
        await closed.CancelAsync();
        await window;
    }

    /// <summary>NTLike lancé en administrateur refuse une application qui ne l'est pas : le fichier ne change pas dans son dos.</summary>
    [Fact]
    public async Task AWindowThatDoesNotAnswer_IsNotTakenForAClosedOne()
    {
        var link = "ntlike-test-" + Guid.NewGuid().ToString("N")[..12];
        var file = _directory.Save(TestPresets.WithSecrets());
        using var closed = new CancellationTokenSource();
        var window = PresetLink.ServeAsync(_ => throw new IOException(), link, closed.Token);
        await using (var session = await McpSession.OpenAsync(_host, allowChanges: true, link: link))
        {
            Assert.Contains("ne répond pas : lancez cette application en administrateur", (await session.CallAsync("preset", new { action = "read" })).Error);
            Assert.False((await session.CallAsync("preset", new { action = "read", preset = file, path = "name" })).IsError);

            Assert.True((await Rename("Refusé")).IsError);
            Assert.Contains("ne répond pas", Assert.Single(session.Questions));
            Assert.Equal("Poste avec secrets", PresetSerializer.LoadFile(file).Preset.Name);

            session.Answer = "accept";
            Assert.False((await Rename("Accepté")).IsError);
            Assert.False((await Rename("Sans autre question")).IsError);
            Assert.Equal(2, session.Questions.Count);
            Assert.Equal("Sans autre question", PresetSerializer.LoadFile(file).Preset.Name);

            Task<McpAnswer> Rename(string name) => session.CallAsync("preset_edit", new { action = "edit", preset = file, operations = new[] { new { op = "replace", path = "name", value = name } } });
        }

        await closed.CancelAsync();
        await window;
    }

    [Fact]
    public async Task TwoWindows_TheOneThatHasTheFileChanges()
    {
        var link = "ntlike-test-" + Guid.NewGuid().ToString("N")[..12];
        string[] files = [_directory.File("a.ntlike.json"), _directory.File("b.ntlike.json")];
        string[] names = ["a", "b"];
        using var closed = new CancellationTokenSource();
        var windows = files.Select((file, i) =>
        {
            PresetSerializer.SaveFile(file, new Preset { Name = names[i] });
            return PresetLink.ServeAsync(
                request =>
                {
                    names[i] = request.Content is { } content ? PresetSerializer.Load(content).Preset.Name : names[i];
                    return Task.FromResult(PresetLinkAnswer.Of(new Preset { Name = names[i] }, file, isModified: true));
                },
                link,
                closed.Token);
        }).ToArray();
        await using (var session = await McpSession.OpenAsync(_host, allowChanges: true, link: link))
        {
            Assert.Contains("Plusieurs fenêtres", (await session.CallAsync("preset", new { action = "read" })).Error);
            var edit = await session.CallAsync("preset_edit", new { action = "edit", preset = files[1], operations = new[] { new { op = "replace", path = "name", value = "changé" } } });
            Assert.Equal("NTLike", (string?)edit.Data!["where"]);
            Assert.Equal(["a", "changé"], names);
        }

        await closed.CancelAsync();
        await Task.WhenAll(windows);
    }

    [Fact]
    public async Task WithoutAPreset_AndWithoutAWindow_TheErrorSaysWhatToGive()
    {
        await using var session = await McpSession.OpenAsync(_host);

        Assert.Contains("Aucun preset n'est ouvert", (await session.CallAsync("preset", new { action = "read" })).Error);
    }

    [Fact]
    public async Task ALongList_IsReadByPages_AndALongObjectByParts()
    {
        await using var session = await McpSession.OpenAsync(_host);
        var ids = new List<string?>();
        string? cursor = null;
        do
        {
            var page = await session.CallAsync("catalogue", cursor is null ? new { action = "list", catalogue = "appx" } : new { action = "list", catalogue = "appx", cursor });
            Assert.False(page.IsError, page.Text);
            Assert.True(page.Text.Length < 40_000, $"{page.Text.Length}");
            ids.AddRange(((JsonArray)page.Data!).Select(i => i!.ToJsonString()));
            cursor = (string?)page.Json["next"];
            Assert.True(cursor is null || ids.Count < (int?)page.Json["total"]);
        }
        while (cursor is not null);

        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Contains("curseur", (await session.CallAsync("catalogue", new { action = "list", catalogue = "appx", cursor = "x" })).Error);
    }

    [Fact]
    public async Task ResourcesAndPrompts_AreServed()
    {
        await using var session = await McpSession.OpenAsync(_host);

        var resources = await session.Client.ListResourcesAsync();
        Assert.Contains(resources, r => r.Uri == "ntlike://documentation/presets");
        var summary = Assert.IsType<TextResourceContents>(Assert.Single((await session.Client.ReadResourceAsync("ntlike://documentation/presets")).Contents)).Text;
        var section = Assert.IsType<TextResourceContents>(Assert.Single((await session.Client.ReadResourceAsync(summary.Split('\n')[1])).Contents)).Text;
        Assert.StartsWith("#", section);
        Assert.Contains("localAccounts", Assert.IsType<TextResourceContents>(Assert.Single((await session.Client.ReadResourceAsync("ntlike://schema/unattend")).Contents)).Text);
        Assert.Equal(["construction-en-echec", "image-pour-un-parc"], (await session.Client.ListPromptsAsync()).Select(p => p.Name).Order(StringComparer.Ordinal));
        var prompt = await session.Client.GetPromptAsync("construction-en-echec", new Dictionary<string, object?> { ["construction"] = "20261229" });
        Assert.Contains("20261229", Assert.IsType<TextContentBlock>(Assert.Single(prompt.Messages).Content).Text);
    }

    /// <summary>Parties trop longues, à redemander.</summary>
    private static IEnumerable<string> Parts(JsonNode? node) => node switch
    {
        JsonObject item when item["part"] is JsonValue part => [(string)part!],
        JsonObject item => item.SelectMany(p => Parts(p.Value)),
        JsonArray array => array.SelectMany(Parts),
        _ => [],
    };

    private static IEnumerable<string> Texts(JsonNode? node) => node switch
    {
        JsonObject item => item.SelectMany(p => Texts(p.Value).Prepend(p.Key)),
        JsonArray array => array.SelectMany(Texts),
        JsonValue value when value.TryGetValue(out string? text) => [text],
        _ => [],
    };
}
