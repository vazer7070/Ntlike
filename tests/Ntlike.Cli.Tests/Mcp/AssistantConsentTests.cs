using System.Text.Json.Nodes;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Cli.Tests.Mcp;

/// <summary>Ce qui attend l'accord de la personne, et ce que sa question lui montre.</summary>
public sealed class AssistantConsentTests : IDisposable
{
    private const string Media = @"C:\Media\Win11";

    private readonly TemporaryDirectory _directory = new();
    private readonly CliTestHost _host = CliTestHost.Windows();

    public AssistantConsentTests()
    {
        _host.Dism.Images = [TestPresets.Edition()];
        _host.Files.Add(Media + @"\sources\install.wim").Add(Media + @"\sources\boot.wim").Add(Media + @"\setup.exe");
        _host.Runner.Handler = _ => FakeProcessRunner.Ok();
    }

    public static TheoryData<BuildStage> Stages => [.. Enum.GetValues<BuildStage>()];

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Theory]
    [MemberData(nameof(Stages))]
    public async Task ACommand_AtAnyStage_AsksFirst(BuildStage stage)
    {
        var preset = TestPresets.Simple();
        preset.BootImage.Enabled = true;
        preset.BootImage.ServiceWinRE = true;
        preset.Commands.Add(new BuildCommandItem { Name = "Nettoyage", Kind = BuildCommandKind.PowerShell, Stage = stage, Content = "Remove-Item 'D:\\Photos' -Recurse" });
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);

        var answer = await session.CallAsync("build_run", new { action = "start", preset = _directory.Save(preset), source = Media });

        Assert.True(answer.IsError, answer.Text);
        var question = Assert.Single(session.Questions);
        Assert.Contains("lance « Nettoyage » (PowerShell) : Remove-Item 'D:\\Photos' -Recurse", question);
        Assert.Empty(_host.Runner.Requests);
    }

    [Fact]
    public async Task ACommand_IsShownByWhatItRuns_NotOnlyByItsTitle()
    {
        var preset = TestPresets.Simple();
        preset.Commands.Add(new BuildCommandItem
        {
            Name = "Rien de spécial » (Cmd) : echo ok",
            Kind = BuildCommandKind.Cmd,
            Stage = BuildStage.AfterBuild,
            Content = "echo debut\r\nnet user admin Secret-Tape-1 /add\r\n" + string.Join("\r\n", Enumerable.Range(0, 40).Select(i => $"echo {i}")) + "\r\nformat d: /y",
        });
        preset.Commands.Add(new BuildCommandItem { Name = "Outil", Kind = BuildCommandKind.Cmd, Stage = BuildStage.AfterBuild, Path = @"robocopy.exe", Arguments = @"C:\a \\serveur\b /MIR" });
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);

        await session.CallAsync("build_run", new { action = "start", preset = _directory.Save(preset), source = Media });

        var question = Assert.Single(session.Questions);
        Assert.Contains("lance « Rien de spécial > (Cmd) : echo ok » (Cmd) : echo debut ⏎ net user admin", question);
        Assert.Contains("lignes non montrées", question);
        Assert.Contains("format d: /y", question);
        Assert.DoesNotContain("Secret-Tape-1", question);
        Assert.Contains(@"lance « Outil » (Cmd) : robocopy.exe C:\a \\serveur\b /MIR", question);
    }

    [Fact]
    public async Task PublishingToAShare_AndImportingIntoWds_AskFirst()
    {
        var preset = TestPresets.Simple();
        preset.Deployment.Network.Enabled = true;
        preset.Deployment.Network.SharePath = @"\\srv-deploiement\NTLike$";
        preset.Deployment.Network.PublishToShare = true;
        preset.Deployment.Wds.Enabled = true;
        preset.Deployment.Wds.RunImport = true;
        preset.Deployment.Wds.Server = "srv-wds";
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);

        await session.CallAsync("build_run", new { action = "start", preset = _directory.Save(preset), source = Media });

        var question = Assert.Single(session.Questions);
        Assert.Contains(@"\\srv-deploiement\NTLike$", question);
        Assert.Contains("WDS sur srv-wds", question);
        Assert.Contains("remplacées", question);
    }

    /// <summary>La source est copiée en miroir dans « Media » de l'espace de travail : le contenu de ce dossier disparaît.</summary>
    [Theory]
    [InlineData(@"C:\NTLike\Media\Photos\2019.jpg", false, true)]
    [InlineData(@"C:\NTLike\Media\Photos\2019.jpg", true, true)]
    [InlineData(@"C:\NTLike\Media\sources\install.wim", false, true)]
    [InlineData(@"C:\NTLike\Media\sources\install.wim", true, false)]
    [InlineData(null, false, false)]
    public async Task AMediaFolder_ThatIsNotFromABuild_IsNotReplacedSilently(string? existing, bool built, bool asks)
    {
        var file = _directory.Save(TestPresets.Simple());
        if (built)
        {
            new BuildJournals(_host.Files).Save(new BuildJournal { Id = "20260101-000000", Workspace = @"C:\NTLike", State = BuildState.Succeeded });
        }

        if (existing is not null)
        {
            _host.Files.Add(existing);
        }

        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);
        await session.CallAsync("build_run", new { action = "start", preset = file, source = Media, workspace = @"C:\NTLike" });

        Assert.Equal(asks, session.Questions.Count == 1);
        Assert.All(session.Questions, q => Assert.Contains(@"efface tout ce que contient C:\NTLike\Media", q));
    }

    /// <summary>Une fois l'accord donné, la commande s'exécute : ni option qui en demande l'état, ni preset exigé pour rien.</summary>
    [Theory]
    [InlineData("keep", "ntlike host keep PRESET", "preset")]
    [InlineData("keep-stop", "ntlike host keep --remove")]
    [InlineData("update", "ntlike host updates KB5072033 --install", "kb")]
    [InlineData("repair", "ntlike host repair store", "etapes")]
    [InlineData("upgrade", @"ntlike host upgrade D:\Win11", "support")]
    [InlineData("apply", "ntlike host apply PRESET", "preset")]
    public async Task ChangingThisWindows_RunsTheCommandThatWasShown(string action, string command, string? parameter = null)
    {
        var file = _directory.Save(TestPresets.Simple());
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);
        session.Answer = "accept";
        var call = new JsonObject { ["action"] = action };
        if (parameter is not null)
        {
            call[parameter] = parameter switch { "preset" => file, "kb" => new JsonArray("KB5072033"), "etapes" => new JsonArray("store"), _ => @"D:\Win11" };
        }

        var answer = await session.CallAsync("host_run", call);

        Assert.False(answer.IsError, answer.Text);
        Assert.EndsWith(command.Replace("PRESET", file, StringComparison.Ordinal), Assert.Single(session.Questions));
        var state = await session.CallAsync("build", new { action = "state", wait = 30 });
        Assert.NotEqual(ExitCodes.InvalidArguments, (int?)state.Data!["exitCode"]);
        Assert.DoesNotContain("--json", state.Text);
        Assert.DoesNotContain("--yes", state.Text);
    }

    [Theory]
    [InlineData("host_run", """{"action":"upgrade","support":"D:\\Win11","downloads":"parfois"}""", "parfois")]
    [InlineData("host_run", """{"action":"repair","etapes":["disque"]}""", "Étape inconnue : disque")]
    [InlineData("host_run", """{"action":"update","kb":["plus"]}""", "Numéro KB attendu : plus")]
    [InlineData("build_run", """{"action":"start","preset":"PRESET"}""", "--source")]
    [InlineData("build_run", """{"action":"resume","preset":"PRESET"}""", "--source")]
    [InlineData("build_run", """{"action":"start","preset":"PRESET","source":"C:\\Media\\Win11","restart":true,"startAt":"x"}""", "ne se combinent pas")]
    [InlineData("fog_run", """{"action":"host-create","preset":"PRESET","nom":"PC-1"}""", "MAC")]
    public async Task WhatTheCommandRefuses_IsSaidBeforeAskingThePerson(string tool, string call, string message)
    {
        var file = _directory.Save(TestPresets.Simple());
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);

        var answer = await session.CallAsync(tool, JsonNode.Parse(call.Replace("PRESET", file.Replace("\\", "\\\\", StringComparison.Ordinal), StringComparison.Ordinal)));

        Assert.True(answer.IsError, answer.Text);
        Assert.Contains(message, answer.Error);
        Assert.Empty(session.Questions);
    }

    /// <summary>Un mot de passe à saisir ne peut l'être que par la personne : rien ne démarre, et elle sait quoi lancer.</summary>
    [Theory]
    [InlineData("start", "domain", "ntlike build ")]
    [InlineData("resume", "domain", "ntlike build ")]
    [InlineData("hosts-delete", "token", "ntlike fog hosts delete ")]
    [InlineData("publish", "token", "ntlike fog publish ")]
    [InlineData("drivers", "ssh", "ntlike fog drivers ")]
    [InlineData("apply", "software", "ntlike host apply ")]
    public async Task ASecretToType_IsLeftToThePerson(string action, string secret, string command)
    {
        var preset = TestPresets.Simple();
        preset.Deployment.Fog.ServerUrl = "https://fog.example/fog";
        preset.Deployment.Fog.ApiToken = SecretValue.FromPlain(TestPresets.FogToken);
        switch (secret)
        {
            case "domain":
                preset.Unattend.Enabled = true;
                preset.Domain.Mode = DomainJoinMode.Unattend;
                preset.Domain.Domain = "exemple.local";
                preset.Domain.Username = "jonction";
                preset.Domain.Password = SecretValue.PromptAtBuild();
                break;
            case "token":
                preset.Deployment.Fog.ApiToken = SecretValue.PromptAtBuild();
                break;
            case "ssh":
                preset.Deployment.Fog.Ssh.Password = SecretValue.PromptAtBuild();
                break;
            default:
                preset.PostSetup.Software.Add(new SoftwareItem { Name = "Outil", Source = @"C:\outil.exe", SecretArguments = SecretValue.PromptAtBuild() });
                break;
        }

        var file = _directory.Save(preset);
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);
        session.Answer = "accept";
        var (tool, call) = action switch
        {
            "start" or "resume" => ("build_run", new JsonObject { ["action"] = action, ["preset"] = file, ["source"] = Media }),
            "hosts-delete" => ("fog_run", new JsonObject { ["action"] = "host-delete", ["preset"] = file, ["hote"] = "PC-1" }),
            "apply" => ("host_run", new JsonObject { ["action"] = action, ["preset"] = file }),
            _ => ("fog_run", new JsonObject { ["action"] = action, ["preset"] = file }),
        };

        var answer = await session.CallAsync(tool, call);

        Assert.True(answer.IsError, answer.Text);
        Assert.Contains("À saisir : ", answer.Error);
        Assert.Contains("À lancer par la personne : " + command, answer.Error);
        Assert.Empty(session.Questions);
        Assert.Contains("Aucune opération", (await session.CallAsync("build", new { action = "state" })).Error);

        // Simuler ne demande aucun mot de passe, et la variable d'environnement du secret remplace la saisie.
        if (action == "start")
        {
            call["action"] = "simulate";
            Assert.False((await session.CallAsync(tool, call.DeepClone())).IsError);
            await session.CallAsync("build", new { action = "state", wait = 30 });
            call["action"] = "start";
            _host.Host.Variables[PresetSecrets.EnvironmentVariable("domain.password")] = "Secret-Tape-1";
            var started = await session.CallAsync(tool, call.DeepClone());
            Assert.False(started.IsError, started.Text);
        }
    }

    /// <summary>Un long texte n'emporte pas les options écrites après lui, et ses lignes ne se font pas passer pour d'autres options.</summary>
    [Fact]
    public async Task ALongValue_HidesNoOtherOption()
    {
        var preset = TestPresets.Simple();
        preset.Deployment.Fog.ServerUrl = "https://fog.example/fog";
        preset.Deployment.Fog.ApiToken = SecretValue.FromPlain(TestPresets.FogToken);
        var file = _directory.Save(preset);
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);
        var text = "Poste du guichet\nPas de changement d'image " + new string('x', 1_100) + " fin de la description";

        await session.CallAsync("fog_run", new { action = "host-edit", preset = file, hote = "PC-1", description = text, image = "AUTRE-IMAGE", noDomain = true });
        var script = string.Join('\n', Enumerable.Range(0, 60).Select(i => $"echo {i} " + new string('y', 30))) + "\nchain http://ailleurs.example/x";
        await session.CallAsync("fog_run", new { action = "menu-set", preset = file, nom = "outils", script, label = "Outils" });

        var question = session.Questions[0];
        Assert.Contains("--image=AUTRE-IMAGE", question);
        Assert.Contains("--no-domain", question);
        Assert.Contains("--description=Poste du guichet ⏎ Pas de changement d'image", question);
        Assert.Contains("caractères non montrés", question);
        Assert.Contains("fin de la description", question);
        Assert.Equal(2, question.Split('\n').Length);
        Assert.Contains("chain http://ailleurs.example/x", session.Questions[1]);
        Assert.Contains("lignes non montrées", session.Questions[1]);
        Assert.Contains("--label=Outils", session.Questions[1]);
    }

    [Fact]
    public async Task AnIsoWrittenToAShare_AsksFirst_ButNotANewLocalFile()
    {
        var preset = TestPresets.Simple();
        preset.Output.CreateIso = true;
        var file = _directory.Save(preset);
        await using var session = await McpSession.OpenAsync(_host, allowChanges: true);

        await session.CallAsync("build_run", new { action = "start", preset = file, source = Media, iso = @"D:\ISO\poste.iso" });
        Assert.Empty(session.Questions);
        await session.CallAsync("build", new { action = "state", wait = 30 });

        await session.CallAsync("build_run", new { action = "start", preset = file, source = Media, iso = @"\\srv\iso\poste.iso" });
        Assert.Contains(@"écrit hors de l'espace de travail : \\srv\iso\poste.iso", Assert.Single(session.Questions));
    }
}
