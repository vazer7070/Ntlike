using System.Text.Json.Nodes;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;

namespace Ntlike.Cli.Tests.Commands;

/// <summary>Reprise, abandon et rapports des constructions, par la ligne de commande.</summary>
public sealed class ReportCommandTests : IDisposable
{
    private const string Media = @"D:\Support";

    private readonly CliTestHost _host = CliTestHost.Windows();
    private readonly TemporaryDirectory _directory = new();

    public ReportCommandTests()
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

    [Fact]
    public void An_interrupted_build_must_be_resumed_or_restarted()
    {
        Interrupt("Poste");
        _host.Runner.Requests.Clear();

        var refused = Build("Poste");

        Assert.Equal(ExitCodes.InvalidArguments, refused.ExitCode);
        Assert.Contains("NTL-EXEC-009", refused.Errors);
        Assert.Contains("Construction interrompue le", refused.Errors);
        Assert.Contains("--resume", refused.Errors);
        Assert.Empty(_host.Runner.Requests);

        var restarted = Build("Poste", "--restart");

        Assert.Equal(ExitCodes.Success, restarted.ExitCode);
        Assert.Equal(["succeeded", "abandoned"], States());
        Assert.Equal(ExitCodes.Success, Build("Poste").ExitCode);
    }

    [Fact]
    public void Resume_continues_the_interrupted_build()
    {
        Interrupt("Poste");

        var resumed = Build("Poste", "--resume");

        Assert.Equal(ExitCodes.Success, resumed.ExitCode);
        Assert.Contains("Reprise à l'étape", resumed.Output);
        Assert.Contains("Rapport :", resumed.Output);
        Assert.Equal(["succeeded"], States());

        var nothing = Build("Poste", "--resume");
        Assert.Equal(ExitCodes.InvalidArguments, nothing.ExitCode);
        Assert.Contains("Aucune construction à reprendre", nothing.Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_workspace_may_be_typed_another_way(bool hasOldIdentifier)
    {
        Interrupt("Poste");
        if (hasOldIdentifier)
        {
            // Écrit par une version qui distinguait les majuscules.
            var file = JournalFile();
            var journal = Journal();
            var id = (string)journal["id"]!;
            journal["id"] = id[..^6] + "ABCDEF";
            _host.Files.Files.Keys.Where(f => f.Contains(id, StringComparison.Ordinal)).ToList().ForEach(f => _host.Files.Files.Remove(f));
            _host.Files.Files[file.Replace(id, id[..^6] + "ABCDEF", StringComparison.Ordinal)] = journal.ToJsonString();
        }

        var before = (string)Journal()["id"]!;

        var resumed = Build("Poste", "--resume", "--workspace", @"c:\ntlike");

        Assert.Equal(ExitCodes.Success, resumed.ExitCode);
        if (!hasOldIdentifier)
        {
            // L'identifiant changé ici à la main est aussi dans l'étape qui l'écrit dans l'image.
            Assert.DoesNotContain("Étape modifiée", resumed.Output + resumed.Errors, StringComparison.Ordinal);
        }

        Assert.Equal(["succeeded"], States());
        Assert.Equal(before, (string)List()[0]!["id"]!);
    }

    [Fact]
    public void Starting_at_a_step_continues_the_report_of_the_same_build()
    {
        Assert.Equal(ExitCodes.Success, Build("Poste").ExitCode);
        var before = Report();
        var steps = before["steps"]!.AsArray();
        var media = Journal()["steps"]!.AsArray().Select(s => (string)s!["id"]!).Last();

        var again = Build("Poste", "--start-at", media);

        Assert.Equal(ExitCodes.Success, again.ExitCode);
        Assert.Single(List());
        var after = Report();
        Assert.Equal((string)before["id"]!, (string)after["id"]!);
        Assert.Equal(steps.Select(s => (string)s!["state"]!), after["steps"]!.AsArray().Select(s => (string)s!["state"]!));
        Assert.Equal(before["sections"]!.ToJsonString(), after["sections"]!.ToJsonString());
        Assert.Equal(1, (int)after["resumed"]!);

        // Un autre preset n'a rien à voir avec elle.
        Assert.Equal(ExitCodes.Success, Build("Serveur", "--start-at", media).ExitCode);
        Assert.Equal(2, List().Count);

        JsonNode Report() => JsonNode.Parse(_host.Run("report", "show", "--json").Output)!;
    }

    /// <summary>Le support a été remplacé depuis : rien n'est fait, et la commande dit ce qui reste possible.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Starting_at_a_step_refuses_a_source_replaced_since(bool canResume)
    {
        var (old, other) = (new FileStamp(10, DateTimeOffset.UnixEpoch, 3), new FileStamp(12, DateTimeOffset.UnixEpoch.AddDays(1), 3));
        _host.Files.Stamps[Media] = old;
        _host.Runner.Handler = r => canResume && r.Arguments.Contains("/Unmount-Image", StringComparison.Ordinal) ? new ProcessResult(5, "Error: 5", string.Empty, TimeSpan.Zero) : FakeProcessRunner.Ok();
        Assert.Equal(canResume ? ExitCodes.ExecutionFailed : ExitCodes.Success, Build("Poste").ExitCode);
        _host.Runner.Handler = _ => FakeProcessRunner.Ok();
        var steps = Journal()["steps"]!.AsArray().Select(s => (string)s!["id"]!).ToList();
        var mount = steps.First(s => s.Contains(":mount:", StringComparison.Ordinal));
        _host.Files.Stamps[Media] = other;
        _host.Runner.Requests.Clear();

        var refused = Build("Poste", "--start-at", mount);

        Assert.Equal(ExitCodes.InvalidArguments, refused.ExitCode);
        Assert.Contains($"La source a changé : {Media}", refused.Errors);
        Assert.Contains("--restart", refused.Errors);
        Assert.Equal(canResume, refused.Errors.Contains("--resume", StringComparison.Ordinal));
        Assert.Empty(_host.Runner.Requests);

        // Depuis la première étape, ou avec le même fichier, rien ne change.
        Assert.Equal(ExitCodes.Success, Build("Poste", "--start-at", steps[0]).ExitCode);
        Assert.Equal(ExitCodes.Success, Build("Poste", "--start-at", mount).ExitCode);
    }

    [Fact]
    public void Resume_does_not_finish_the_build_of_another_preset()
    {
        Interrupt("Poste");
        _host.Runner.Requests.Clear();

        var result = Build("Serveur", "--resume");

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("« Poste »", result.Errors);
        Assert.Empty(_host.Runner.Requests);
    }

    [Theory]
    [InlineData("--resume", "--restart")]
    [InlineData("--resume", "--what-if")]
    [InlineData("--restart", "--start-at=install#6:unmount:009")]
    public void Choices_that_contradict_each_other_are_refused(string first, string second)
    {
        var result = Build("Poste", first, second);

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("ne se combinent pas", result.Errors);
    }

    [Fact]
    public void Cleanup_abandons_the_interrupted_build()
    {
        Interrupt("Poste");

        var result = _host.Run("image", "cleanup");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Construction interrompue le", result.Output);
        Assert.Contains("Construction abandonnée", result.Output);
        Assert.Contains("Cleanup", _host.Dism.Calls);
        Assert.Equal(["abandoned"], States());
        Assert.Equal(ExitCodes.Success, Build("Poste").ExitCode);
    }

    [Fact]
    public void Builds_are_listed_shown_compared_and_deleted()
    {
        Assert.Contains("Aucune construction", _host.Run("report", "list").Output);
        Assert.Equal(ExitCodes.Success, Build("Poste").ExitCode);
        Assert.Equal(ExitCodes.Success, Build("Serveur").ExitCode);

        var ids = List().Select(b => (string)b!["id"]!).ToList();
        var text = _host.Run("report", "list");
        Assert.All(ids, id => Assert.Contains(id, text.Output));

        var shown = _host.Run("report", "show");
        Assert.Contains("Serveur", shown.Output);
        Assert.Contains("Réussie", shown.Output);
        var json = JsonNode.Parse(_host.Run("report", "show", ids[1], "--json").Output)!;
        Assert.Equal((1, "Poste", ids[1]), ((int)json["format"]!, (string)json["preset"]!, (string)json["id"]!));

        var page = _directory.File("differences.html");
        Assert.Equal(ExitCodes.Success, _host.Run("report", "compare", ids[0], ids[1], "-o", page).ExitCode);
        Assert.StartsWith("<!DOCTYPE html>", File.ReadAllText(page));
        Assert.Contains("Aucune différence", _host.Run("report", "compare", ids[0], ids[0]).Output);

        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("report", "delete", ids[1]).ExitCode);
        Assert.Equal(ExitCodes.Success, _host.Run("report", "delete", ids[1], "--yes").ExitCode);
        Assert.Equal([ids[0]], List().Select(b => (string)b!["id"]!));
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("report", "show", ids[1]).ExitCode);
    }

    [Fact]
    public void The_journal_of_an_interrupted_build_is_not_deleted()
    {
        Interrupt("Poste");

        var result = _host.Run("report", "delete", (string)List()[0]!["id"]!, "--yes");

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("ntlike image cleanup", result.Errors);
        Assert.Single(List());
        Assert.Contains("Interrompue (", _host.Run("report", "list").Output);
    }

    /// <summary>Construit, puis rend au journal l'état que laisse un programme tué juste avant de fermer l'image.</summary>
    private void Interrupt(string preset)
    {
        Assert.Equal(ExitCodes.Success, Build(preset).ExitCode);
        var path = JournalFile();
        var journal = Journal();
        journal["state"] = "running";
        journal["processId"] = int.MaxValue;
        var steps = journal["steps"]!.AsArray();
        foreach (var step in steps.SkipWhile(s => !((string)s!["id"]!).Contains(":mount:", StringComparison.Ordinal)))
        {
            step!["state"] = "pending";
        }

        _host.Files.Files[path] = journal.ToJsonString();
    }

    private string JournalFile() => _host.Files.Files.Keys.Single(f => f.EndsWith(@"\journal.json", StringComparison.OrdinalIgnoreCase));

    private JsonNode Journal() => JsonNode.Parse(_host.Files.Files[JournalFile()])!;

    private JsonArray List() => JsonNode.Parse(_host.Run("report", "list", "--json").Output)!.AsArray();

    private IEnumerable<string> States() => List().Select(b => (string)b!["state"]!);

    private CliResult Build(string name, params string[] options)
    {
        var preset = TestPresets.Simple();
        preset.Name = name;
        _host.Host.Now += TimeSpan.FromMinutes(1);
        return _host.Run(["build", _directory.Save(preset, name + ".ntlike.json"), "--source", Media, "--index", "6", "--log", _directory.File("build.log"), "--yes", .. options]);
    }
}
