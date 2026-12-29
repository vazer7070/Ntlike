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
