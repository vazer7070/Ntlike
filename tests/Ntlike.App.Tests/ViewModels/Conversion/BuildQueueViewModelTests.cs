using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Conversion;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Linux;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Finish;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Conversion;
using Ntlike.Core.Conversion;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Conversion;

/// <summary>Liste des constructions : vrais plans et vrai moteur, processus et fichiers des images simulés.</summary>
public sealed class BuildQueueViewModelTests : IDisposable
{
    private const string Wim = @"D:\Images\install.wim";

    private readonly string _folder = Directory.CreateTempSubdirectory("ntlike-liste-").FullName;
    private readonly SleepCounter _sleep = new();
    private readonly FinishHost _host;

    public BuildQueueViewModelTests()
    {
        _host = new FinishHost(services =>
        {
            services.AddSingleton<ISleepBlocker>(_sleep);
            services.AddSingleton<LinuxImageRead>((_, _, _) => LinuxSamples.UbuntuServer());
            services.AddSingleton(ConversionFiles.Read);
        });
        _host.Files.AddFile(Wim, "x");
    }

    private BuildQueue Queue => _host.Get<BuildQueue>();

    public void Dispose()
    {
        _host.Dispose();
        TestFolder.Delete(_folder);
    }

    [Fact]
    public void Add_SavesThePreset_AndKeepsTheEditionsByName() => UiThread.Run(() =>
    {
        var list = _host.Get<BuildQueueViewModel>();
        Assert.False(list.AddCommand.CanExecute(null));
        var preset = Path.Combine(_folder, "poste.ntlike.json");
        _host.OpenSource(Wim, 2);
        _host.Session.Preset.Name = "Poste";
        _host.Session.MarkDirty();
        _host.Dialogs.FilesToSave.Enqueue(preset);
        Assert.True(list.AddCommand.CanExecute(null));

        list.AddCommand.Execute(null);

        var row = Assert.Single(list.Rows);
        Assert.Equal(("Poste", "En attente", "install.wim — Windows 11 Professionnel"), (row.Name, row.StateText, row.SourceText));
        Assert.True(File.Exists(preset));
        Assert.Equal((preset, Wim), (row.Item.Preset, row.Item.Source));
        Assert.EndsWith(@"\Liste\Poste", row.Item.Workspace, StringComparison.Ordinal);
        Assert.Same(row, list.Selected);

        // Une seconde construction du même preset a son propre dossier.
        list.AddCommand.Execute(null);
        Assert.Equal(2, list.Rows.Select(r => r.Item.Workspace).Distinct().Count());
        list.MoveUpCommand.Execute(null);
        Assert.Equal(["2", "1"], list.Rows.Select(r => r.Id));
        list.RemoveCommand.Execute(null);
        Assert.Equal("1", Assert.Single(list.Rows).Id);
        return Task.CompletedTask;
    });

    [Fact]
    public void Add_WithoutSaving_AddsNothing() => UiThread.Run(() =>
    {
        _host.OpenSource(Wim, 2);
        _host.Get<BuildQueueViewModel>().AddCommand.Execute(null);
        Assert.Empty(Queue.Load());
        return Task.CompletedTask;
    });

    [Fact]
    public void Run_DoesThemAll_OneAfterTheOther_EvenAfterAFailure() => UiThread.Run(async () =>
    {
        Add("Un", "Windows 11 Famille");
        Add("Absente", "Windows 11 Inconnu");
        Add("Deux", "Windows 11 Professionnel");
        var list = Open();

        await list.RunCommand.ExecuteAsync(null);

        Assert.Equal([BuildQueueState.Succeeded, BuildQueueState.Failed, BuildQueueState.Succeeded], list.Rows.Select(r => r.State));
        Assert.Contains("Windows 11 Inconnu", list.Rows[1].ResultText);
        Assert.Equal((false, 1, 0), (list.IsRunning, _sleep.Begun, _sleep.Held));
        Assert.All([list.Rows[0], list.Rows[2]], r => Assert.NotNull(r.Log));
        Assert.NotEqual(list.Rows[0].Log, list.Rows[2].Log);
        Assert.False(list.RunCommand.CanExecute(null));

        // Chacune dans son dossier.
        Assert.Contains(_host.Runner.Commands, c => c.Contains(@"\Liste\Un\", StringComparison.Ordinal) || c.Contains("Liste", StringComparison.Ordinal));

        list.Selected = list.Rows[1];
        list.RetryCommand.Execute(null);
        Assert.Equal("En attente", list.Rows[1].StateText);
        Assert.True(list.RunCommand.CanExecute(null));
    });

    [Fact]
    public void StopOnError_LeavesTheOthersWaiting() => UiThread.Run(async () =>
    {
        Add("Absente", "Windows 11 Inconnu");
        Add("Deux", "Windows 11 Professionnel");
        var list = Open();
        list.StopOnError = true;

        await list.RunCommand.ExecuteAsync(null);

        Assert.Equal([BuildQueueState.Failed, BuildQueueState.Waiting], list.Rows.Select(r => r.State));
    });

    [Fact]
    public void Stop_CancelsTheCurrentOne_AndKeepsTheRest() => UiThread.Run(async () =>
    {
        Add("Un", "Windows 11 Famille");
        Add("Deux", "Windows 11 Professionnel");
        var list = Open();
        var gate = _host.Runner.Hold(string.Empty);

        var running = list.RunCommand.ExecuteAsync(null);
        await gate.Reached;
        Assert.True(list.IsRunning);
        Assert.Equal([BuildQueueState.Running, BuildQueueState.Waiting], list.Rows.Select(r => r.State));
        Assert.Equal(1, _sleep.Held);
        list.StopCommand.Execute(null);
        gate.Release();
        await running;

        Assert.Equal([BuildQueueState.Cancelled, BuildQueueState.Waiting], list.Rows.Select(r => r.State));
        Assert.Equal(0, _sleep.Held);
    });

    [Fact]
    public void Secrets_AreAskedOnceAtTheStart() => UiThread.Run(async () =>
    {
        Add("Un", "Windows 11 Famille", WithSecret);
        Add("Deux", "Windows 11 Professionnel");
        var list = Open();

        // Rien n'est construit si la personne renonce.
        await list.RunCommand.ExecuteAsync(null);
        Assert.All(list.Rows, r => Assert.Equal(BuildQueueState.Waiting, r.State));

        _host.Dialogs.SecretAnswers.Enqueue("motdepasse");
        await list.RunCommand.ExecuteAsync(null);
        Assert.All(list.Rows, r => Assert.Equal(BuildQueueState.Succeeded, r.State));
        Assert.DoesNotContain("motdepasse", File.ReadAllText(Queue.Path));
    });

    [Fact]
    public void AnotherProgramRunningTheList_IsSaid() => UiThread.Run(async () =>
    {
        Add("Un", "Windows 11 Famille");
        var list = Open();
        using (Queue.TryRun())
        {
            await list.RunCommand.ExecuteAsync(null);
        }

        Assert.Contains("autre programme", _host.Dialogs.Messages[^1].Message);
        Assert.Equal(BuildQueueState.Waiting, list.Rows[0].State);
    });

    [Fact]
    public void BuildOfAKilledProgram_CanBeDoneAgain() => UiThread.Run(() =>
    {
        Add("Un", "Windows 11 Famille");
        Queue.Update("1", i => i.State = BuildQueueState.Running);

        // Tant qu'un autre programme exécute la liste, la construction est bien en cours.
        var running = Queue.TryRun();
        Queue.Update("1", i => i.State = BuildQueueState.Running);
        var list = Open();
        Assert.Equal("En cours", Assert.Single(list.Rows).StateText);
        running!.Dispose();

        list.Reload();

        Assert.Equal("Annulée", Assert.Single(list.Rows).StateText);
        list.Selected = list.Rows[0];
        Assert.True(list.RemoveCommand.CanExecute(null));
        list.RetryCommand.Execute(null);
        Assert.Equal(BuildQueueState.Waiting, Queue.Load()[0].State);
        return Task.CompletedTask;
    });

    [Fact]
    public void FileWrittenTwice_IsAskedBefore() => UiThread.Run(async () =>
    {
        Add("Un", "Windows 11 Famille", p => p.Output.VirtualDisk.Path = @"D:\VM\poste.vhdx");
        Add("Deux", "Windows 11 Professionnel", p => p.Output.VirtualDisk.Path = @"D:\VM\poste.vhdx");
        var list = Open();
        _host.Dialogs.ConfirmAnswer = false;

        await list.RunCommand.ExecuteAsync(null);

        Assert.Contains(@"D:\VM\poste.vhdx (écrit 2 fois)", Assert.Single(_host.Dialogs.Messages).Message);
        Assert.All(list.Rows, r => Assert.Equal(BuildQueueState.Waiting, r.State));
    });

    [Fact]
    public void FilesOfALinuxImage_AreAskedBefore() => UiThread.Run(async () =>
    {
        foreach (var name in new[] { "Un", "Deux" })
        {
            Add(name, string.Empty, p =>
            {
                p.System = PresetSystem.Linux;
                p.Linux.Output.Iso.Path = $@"D:\ISO\{name}.iso";
            });
        }

        _host.Files.AddFile(@"D:\ISO\Deux.iso", "x");
        var list = Open();
        _host.Dialogs.ConfirmAnswer = false;

        await list.RunCommand.ExecuteAsync(null);

        Assert.EndsWith("\n" + @"D:\ISO\Deux.iso", Assert.Single(_host.Dialogs.Messages).Message, StringComparison.Ordinal);
        Assert.All(list.Rows, r => Assert.Equal(BuildQueueState.Waiting, r.State));
    });

    [Fact]
    public void ChosenVariantsOfALinuxImage_AreTheOnlyOnesModified() => UiThread.Run(async () =>
    {
        foreach (var (name, variant) in new[] { ("Toutes", null), ("Une", "2"), ("Absente", "bureau") })
        {
            Add(name, string.Empty, p =>
            {
                p.System = PresetSystem.Linux;
                p.Linux.Identity.HostName = "poste";
            });
            Queue.Update(Queue.Load()[^1].Id, i => i.Variants.AddRange(variant is null ? [] : [variant]));
        }

        var plans = new List<BuildPlan>();
        var runs = _host.Get<PlanRunService>();
        runs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlanRunService.Current) && runs.Current is { } run)
            {
                plans.Add(run.Plan);
            }
        };
        var list = Open();

        await list.RunCommand.ExecuteAsync(null);

        var names = LinuxSamples.UbuntuServer().Variants.Select(v => v.Name ?? v.Id).ToList();
        Assert.Equal([names, [names[1]]], plans.Select(p => p.Steps.Select(s => s.TargetLabel).OfType<string>().Distinct().Intersect(names).ToList()));
        Assert.Equal((BuildQueueState.Failed, "Variante absente de install.wim : bureau."), (list.Rows[2].State, list.Rows[2].Item.Error));
    });

    [Fact]
    public void UnreadableList_IsSaid_AndKept() => UiThread.Run(() =>
    {
        File.WriteAllText(Queue.Path, "{");
        var list = Open();
        Assert.NotNull(list.Error);
        Assert.Equal("{", File.ReadAllText(Queue.Path));
        return Task.CompletedTask;
    });

    private static void WithSecret(Preset preset)
    {
        preset.Unattend.Enabled = true;
        preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "atelier", Password = SecretValue.PromptAtBuild("Mot de passe") });
    }

    private BuildQueueViewModel Open()
    {
        var list = _host.Get<BuildQueueViewModel>();
        list.Reload();
        return list;
    }

    private void Add(string name, string edition, Action<Preset>? change = null)
    {
        var preset = new Preset { Name = name };
        change?.Invoke(preset);
        if (preset.Output.VirtualDisk.Path is { Length: > 0 })
        {
            preset.Output.VirtualDisk.Enabled = true;
        }

        var file = Path.Combine(_folder, name + ".ntlike.json");
        PresetSerializer.SaveFile(file, preset);
        var item = new BuildQueueItem { Preset = file, Name = name, Source = Wim };
        item.Editions.Add(new BuildQueueEdition(1, edition));
        Queue.Add(item, _host.Workspace);
    }

    private sealed class SleepCounter : ISleepBlocker
    {
        public int Begun { get; private set; }

        public int Held { get; private set; }

        public IDisposable Begin()
        {
            Begun++;
            Held++;
            return new End(this);
        }

        private sealed class End(SleepCounter counter) : IDisposable
        {
            public void Dispose() => counter.Held--;
        }
    }
}
