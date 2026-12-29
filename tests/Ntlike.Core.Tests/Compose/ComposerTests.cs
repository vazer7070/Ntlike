using Ntlike.Core.Compose;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Security;
using Ntlike.Core.Trials;
using Ntlike.Core.Updates;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Compose;

/// <summary>L'étape entière : support téléchargé et préparé, mises à jour, ISO, puis « Mettre à jour » sur ce que Microsoft publie ensuite.</summary>
public sealed class ComposerTests : IAsyncLifetime
{
    private readonly ComposeWorld _world = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _world.DisposeAsync();

    [Fact]
    public async Task One_request_downloads_updates_and_writes_the_iso()
    {
        var steps = new List<CompositionProgress>();
        var outcome = await _world.BuildAsync(ComposeWorld.Sample(), new ComposeOptions { Progress = new Recorder(steps) });

        AssertBuilt(outcome);
        Assert.Equal(CompositionOutcomeState.Built, outcome.State);
        var edition = Assert.Single(WindowsImageReader.ReadEditions(_world.Kept));
        Assert.Equal(("Professional", 26200, 8037), (edition.EditionId!, edition.Build!.Value, edition.ServicePackBuild!.Value));
        Assert.Contains(FakeWindowsTools.Cumulative(ComposeWorld.Second), await _world.PackagesAsync(_world.Kept));
        Assert.Equal(ComposeWorld.Second, outcome.Kept.Version);
        Assert.Equal(_world.Kept, Core.Execution.LocalPathFileSystem.PathForThisComputer(outcome.Kept.Path!));
        Assert.Null(outcome.Kept.Pending);
        Assert.Equal((UpdateKind.Cumulative, "KB5100001"), Assert.Single(outcome.Kept.Updates) is var u ? (u.Kind, u.Name.Split(' ')[0]) : default);

        // Rien ne reste à côté de l'image, et un seul avancement est donné, sans retour en arrière.
        Assert.Equal([_world.Kept], Directory.GetFileSystemEntries(Path.GetDirectoryName(_world.Kept)!));
        Assert.Equal(steps.Select(s => s.Percent).Order(), steps.Select(s => s.Percent));
        Assert.Equal(100, steps[^1].Percent);
        Assert.Contains(steps, s => s.Title.StartsWith("Téléchargement : Windows 11 25H2", StringComparison.Ordinal));
        Assert.Contains(steps, s => s.Title == "Préparation du support");
    }

    private void AssertBuilt(CompositionOutcome outcome) =>
        Assert.True(outcome.State == CompositionOutcomeState.Built, $"{outcome.Error}\n{outcome.Detail}\n{string.Join('\n', _world.Tools.Commands.TakeLast(6))}");

    private sealed class Recorder(List<CompositionProgress> steps) : IProgress<CompositionProgress>
    {
        public void Report(CompositionProgress value)
        {
            lock (steps)
            {
                steps.Add(value);
            }
        }
    }
}
