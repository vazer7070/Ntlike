using System.Text.Json;
using Ntlike.Cli.Commands.Queue;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Conversion;
using Ntlike.Tests.Shared;

namespace Ntlike.Cli.Tests.Commands;

public sealed class QueueCommandTests : IDisposable
{
    private readonly CliTestHost _host = CliTestHost.Windows();
    private readonly TemporaryDirectory _directory = new();
    private readonly string _wim;
    private readonly string _good;
    private readonly string _wrong;

    public QueueCommandTests()
    {
        _host.Width = 300;
        _host.Dism.Images = [TestPresets.Edition(1)];
        _host.Runner.Handler = _ => FakeProcessRunner.Ok();
        _wim = _directory.File("install.wim");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Conversion", "install.wim"), _wim);
        _host.Files.Add(_wim);
        _good = _directory.Save(TestPresets.Simple());
        _wrong = _directory.Save(TestPresets.Invalid(), "erreur.ntlike.json");
    }

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    private void Add(string preset, params string[] options)
    {
        var result = _host.Run(["queue", "add", preset, "--source", _wim, "--workspace", _directory.File("ws"), .. options]);
        Assert.Equal((ExitCodes.Success, string.Empty), (result.ExitCode, result.Errors));
    }

    [Fact]
    public void Add_keeps_the_name_of_the_editions()
    {
        Add(_good, "-i", "2", "--iso", @"{output}\poste.iso");
        Add(_good);

        var items = JsonDocument.Parse(_host.Run("queue", "list", "--json").Output).RootElement;
        Assert.Equal(["Windows 11 Professionnel", ""], items.EnumerateArray().Select(i => i.GetProperty("editions").GetString()));
        Assert.Equal("waiting", items[0].GetProperty("state").GetString());
        Assert.Equal(2, items.EnumerateArray().Select(i => i.GetProperty("workspace").GetString()).Distinct().Count());
        Assert.Contains("Toutes", _host.Run("queue", "list").Output);

        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("queue", "add", _good, "--source", _wim, "-i", "9").ExitCode);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("queue", "remove", "9").ExitCode);
        Assert.Contains("1 construction(s)", _host.Run("queue", "remove", "1").Output);
        Assert.Contains("1 construction(s)", _host.Run("queue", "remove", "--all").Output);
        Assert.Contains("Aucune construction en attente", _host.Run("queue", "run", "--yes").Output);
    }

    [Fact]
    public void An_edition_of_a_translated_image_is_found_by_the_name_the_window_gave_it()
    {
        File.WriteAllBytes(_wim, TestWim.CreateTranslated(("Windows 11 Home", "Windows 11 Famille", "Core"), ("Windows 11 Pro", "Windows 11 Professionnel", "Professional")));
        Add(_good, "-i", "2");
        Assert.Equal("Windows 11 Professionnel", _host.Queue.Load()[0].EditionsText);

        // La fenêtre lit l'image par DISM ; l'identifiant manque quand les détails n'ont pas été lus.
        _host.Queue.Update("1", i => { i.Editions.Clear(); i.Editions.Add(new BuildQueueEdition(2, "Windows 11 Professionnel")); });
        Assert.DoesNotContain("Édition absente", _host.Run("queue", "run", "--yes").All);
    }

    [Fact]
    public void List_says_that_a_killed_build_is_cancelled()
    {
        Add(_good);
        _host.Queue.Update("1", i => i.State = BuildQueueState.Running);

        Assert.Contains("Annulée", _host.Run("queue", "list").Output);
        Assert.Contains("cancelled", _host.Run("queue", "list", "--json").Output);
    }

    [Fact]
    public void Run_does_not_stop_on_a_failure_unless_asked()
    {
        Add(_wrong);
        Add(_good);

        var stopped = _host.Run("queue", "run", "--yes", "--stop-on-error");
        Assert.Equal(ExitCodes.ValidationFailed, stopped.ExitCode);
        Assert.Equal([BuildQueueState.Failed, BuildQueueState.Waiting], _host.Queue.Load().Select(i => i.State));
        Assert.Equal("Le plan contient des erreurs.", _host.Queue.Load()[0].Error);

        var again = _host.Run("queue", "run", "1", "2", "--yes");
        var items = _host.Queue.Load();
        Assert.Equal((ExitCodes.ValidationFailed, BuildQueueState.Failed, BuildQueueState.Succeeded), (again.ExitCode, items[0].State, items[1].State));
        Assert.StartsWith(items[1].Workspace, items[1].Log, StringComparison.Ordinal);
        Assert.True(File.Exists(items[1].Log));
        Assert.Null(_host.Queue.Next());
    }

    [Fact]
    public void Run_keeps_the_list_when_nothing_can_be_built()
    {
        Add(_good);
        _host.Host.IsElevated = false;

        var result = _host.Run("queue", "run", "--yes");

        Assert.Equal(ExitCodes.NotElevated, result.ExitCode);
        Assert.Equal(BuildQueueState.Waiting, _host.Queue.Load()[0].State);

        using var elsewhere = _host.Queue.TryRun();
        Assert.Equal(ExitCodes.Busy, _host.Run("queue", "run", "--yes").ExitCode);
    }

    [Fact]
    public void Run_asks_once_and_simulates_without_changing_the_list()
    {
        Add(_good);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("queue", "run").ExitCode);

        var simulated = _host.Run("queue", "run", "--what-if");
        Assert.Equal(ExitCodes.Success, simulated.ExitCode);
        Assert.Contains("Simulation terminée", simulated.Output);

        _host.Interactive = true;
        _host.Input.Add("n");
        Assert.Equal(ExitCodes.Cancelled, _host.Run("queue", "run").ExitCode);
        Assert.Equal(BuildQueueState.Waiting, _host.Queue.Load()[0].State);
    }

    [Fact]
    public void Lost_edition_fails_alone()
    {
        Add(_good, "-i", "2");
        _host.Queue.Update("1", i => i.Editions[0] = new BuildQueueEdition(2, "Windows 11 Éducation"));

        var result = _host.Run("queue", "run", "--yes");

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("Windows 11 Éducation", _host.Queue.Load()[0].Error);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0, 0, 0)]
    [InlineData(7, 0, 7)]
    [InlineData(4, 7, 4, 3)]
    [InlineData(9, 4, 9)]
    [InlineData(130, 3, 130)]
    public void Exit_code_is_the_worst(int expected, params int[] codes) => Assert.Equal(expected, QueueRunCommand.Worst(codes));
}
