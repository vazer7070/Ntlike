using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.History;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Trials;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Finish;

/// <summary>Page « Essai » : réglages du preset, essai avec une fausse machine, résultats, comparaison, nettoyage.</summary>
public sealed class TrialViewModelTests : IDisposable
{
    private const string Password = "Secret-9876";

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ntlike-page-essai-");
    private readonly FakeShell _shell = new();
    private readonly TestHost _host;

    public TrialViewModelTests()
    {
        _host = new TestHost(services =>
        {
            services.AddSingleton<IFileSystem>(LocalPathFileSystem.ForThisComputer());
            services.AddSingleton<IShellService>(_shell);
        });
        _host.Session.Settings.WorkspaceRoot = Path.Combine(_folder.FullName, "travail");
        _host.Session.LoadPreset(TrialSamples.Preset(Password), null);
        _host.Trials.States = [TrialSamples.Over, TrialSamples.Over];
    }

    private string Image
    {
        get
        {
            // Écrite une seule fois : sous Windows, la page qui la lit empêche de la récrire.
            var path = Path.Combine(_folder.FullName, "image.iso");
            if (!File.Exists(path))
            {
                File.WriteAllText(path, "x");
            }

            return path;
        }
    }

    public void Dispose()
    {
        _host.Dispose();
        _folder.Delete(recursive: true);
    }

    [Fact]
    public async Task Settings_AreWrittenInThePreset_AndReloaded()
    {
        var page = await OpenAsync();
        Assert.Equal((NavGroup.Finish, true), (page.Group, page.Order > _host.Get<ApplyViewModel>().Order));
        Assert.False(_host.Session.IsDirty);
        (page.MemoryMb, page.Processors, page.DiskSizeGb, page.TimeoutMinutes, page.Tpm, page.KeepMachine, page.SecureBoot) = (8192, 4, 120, 90, false, true, TrialSecureBoot.Off);
        page.Switch = " Labo ";
        Assert.Equal(" Labo ", page.Switch);
        page.Scenarios.Single(s => s.Scenario == TrialScenario.Maintenance).IsChecked = true;
        Assert.True(page.HasMaintenance);
        (page.Update, page.Capability) = (@"D:\kb.msu", "OpenSSH.Server~~~~0.0.1.0");
        page.IgnoredChecks.AddRange(["Pilotes*"]);

        var trial = _host.Session.Preset.Trial;
        Assert.Equal((8192, 4, 120, 90, false, true, TrialSecureBoot.Off, "Labo"), (trial.MemoryMb, trial.Processors, trial.DiskSizeGb, trial.TimeoutMinutes, trial.Tpm, trial.KeepMachine, trial.SecureBoot, trial.Switch));
        Assert.Equal([TrialScenario.Normal, TrialScenario.Maintenance], trial.Scenarios);
        Assert.Equal((@"D:\kb.msu", "OpenSSH.Server~~~~0.0.1.0", "Pilotes*"), (trial.Update, trial.Capability, Assert.Single(trial.IgnoredChecks)));
        Assert.True(_host.Session.IsDirty);

        // Plus rien de coché vaut l'installation normale, que le preset n'écrit pas.
        foreach (var scenario in page.Scenarios)
        {
            scenario.IsChecked = false;
        }

        Assert.Empty(trial.Scenarios);
        Assert.True(page.Scenarios.Single(s => s.Scenario == TrialScenario.Normal).IsChecked);
        page.Switch = " ";
        Assert.Null(trial.Switch);

        _host.Session.LoadPreset(new Preset(), null);
        Assert.Equal((4096, true, false, 0), (page.MemoryMb, page.Tpm, page.HasMaintenance, page.IgnoredChecks.Count));
    }

    [Fact]
    public async Task Trial_RunsAndShowsItsResult_WithoutAnySecret()
    {
        var page = await OpenAsync();
        Assert.False(page.RunCommand.CanExecute(null));
        page.Image = Image;
        Assert.True(page.RunCommand.CanExecute(null));
        await page.RunCommand.ExecuteAsync(null);

        Assert.Empty(_host.Dialogs.Messages);
        Assert.Contains("create", _host.Trials.Calls);
        Assert.Contains("remove", _host.Trials.Calls);
        Assert.False(page.IsTrying);
        Assert.NotNull(page.Screen);
        Assert.Contains(page.Moments, m => m.Text == "Machine démarrée");
        var row = Assert.Single(page.Results);
        Assert.Equal((TrialViewModel.ResultsTab, row, row.Verdict), (page.SelectedTab, page.SelectedResult, page.ResultText));
        Assert.NotEmpty(page.Checks);

        page.OpenReportCommand.Execute(row);
        Assert.EndsWith(".html", Assert.Single(_shell.Opened), StringComparison.Ordinal);
        var exported = Path.Combine(_folder.FullName, "essai.html");
        _host.Dialogs.FilesToSave.Enqueue(exported);
        page.ExportReportCommand.Execute(row);
        var shown = File.ReadAllText(exported) + string.Concat(page.Moments.Select(m => m.Text)) + string.Concat(_host.Get<ActivityLog>().Entries.Select(e => e.Message));
        Assert.DoesNotContain(Password, shown, StringComparison.Ordinal);

        await page.DeleteResultCommand.ExecuteAsync(row);
        Assert.Empty(page.Results);
        Assert.False(page.HasResult);
    }

    [Fact]
    public async Task AskedPassword_IsAskedBeforeTheMachineExists()
    {
        _host.Session.Preset.Unattend.LocalAccounts[0].Password = SecretValue.PromptAtBuild("Mot de passe de admin");
        _host.Dialogs.SecretAnswers.Enqueue("Saisi-1234");
        _host.Trials.OnCreate = _ => Assert.Empty(_host.Dialogs.SecretAnswers);
        var page = await OpenAsync();
        page.Image = Image;
        await page.RunCommand.ExecuteAsync(null);
        Assert.Contains("create", _host.Trials.Calls);
        Assert.Equal("Saisi-1234", _host.Trials.Accounts[0].Password);
    }

    [Fact]
    public async Task MissingHyperV_IsSaid_AndEnabledOnlyAfterAQuestion()
    {
        _host.Trials.Status = new TrialHostStatus { State = TrialHostState.NotEnabled, Edition = "Windows 11 Pro" };
        var page = await OpenAsync();
        page.Image = Image;
        Assert.Equal((true, false), (page.CanEnable, page.RunCommand.CanExecute(null)));
        Assert.Contains("pas activé", page.HostProblem, StringComparison.Ordinal);

        _host.Dialogs.ConfirmAnswer = false;
        await page.EnableHostCommand.ExecuteAsync(null);
        Assert.Equal(0, _host.Trials.Enabled);
        _host.Dialogs.ConfirmAnswer = true;
        _host.Trials.OnEnable = () => _host.Trials.Status = new TrialHostStatus { State = TrialHostState.RestartRequired };
        await page.EnableHostCommand.ExecuteAsync(null);
        Assert.Equal(1, _host.Trials.Enabled);
        Assert.Contains("redémarrage", page.HostProblem, StringComparison.Ordinal);
        Assert.False(page.CanEnable);
    }

    [Fact]
    public async Task Problems_OfTheTrial_AreShownBeforeItStarts()
    {
        _host.Session.Preset.Unattend.LocalAccounts.Clear();
        var page = await OpenAsync();
        page.Image = Image;
        await WaitAsync(() => page.Issues.Any(i => i.Code == TrialIssues.NoAccount));
        page.StartsFromNetwork = true;
        await WaitAsync(() => page.Issues.Any(i => i.Code == TrialIssues.Network));
        Assert.False(page.HasImage);

        // Une erreur s'affiche ; aucune machine n'est créée.
        await page.RunCommand.ExecuteAsync(null);
        Assert.Contains("commutateur", Assert.Single(_host.Dialogs.Messages).Message, StringComparison.Ordinal);
        Assert.Empty(_host.Trials.Calls);
    }

    [Fact]
    public async Task Cancelling_StopsTheMachine_AndClosingAsksFirst()
    {
        var page = await OpenAsync();
        page.Image = Image;
        var lifetime = _host.Get<AppLifetime>();
        Assert.True(lifetime.CanClose());
        _host.Trials.States = [new TrialMachineState { Running = true, Cpu = 50 }];
        _host.Trials.OnRead = read =>
        {
            if (read == 3)
            {
                _host.Dialogs.ConfirmAnswer = false;
                Assert.False(lifetime.CanClose());
                _host.Dialogs.ConfirmAnswer = true;
                Assert.True(lifetime.CanClose());
            }
        };
        await page.RunCommand.ExecuteAsync(null);
        Assert.Equal("Essai arrêté avant la fin", Assert.Single(page.Results).Verdict);
        Assert.Contains("remove", _host.Trials.Calls);
        Assert.Empty(await lifetime.ShutdownAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task TwoTrials_AreCompared_AndMachinesAreErased()
    {
        var service = _host.Get<TrialService>();
        var store = _host.Get<TrialStore>();
        store.Save(TrialSamples.Report("20261227-214000-AAAAAA", TrialSamples.Start.AddDays(-1)), service.Layout);
        store.Save(TrialSamples.Report("20261228-214000-BBBBBB", TrialSamples.Start, isBetter: true), service.Layout);
        _host.Trials.Leftovers.Add(new TrialLeftover { Name = TrialMachine.Prefix + "A-1", Kept = true, Bytes = 21L << 30 });
        var page = await OpenAsync();

        Assert.Equal("20261228-214000-BBBBBB", page.SelectedResult?.Report.Id);
        Assert.Equal(TrialCheckState.Review, page.Checks[0].State);
        page.ComparedTo = Assert.Single(page.Others);
        Assert.Equal((true, "1 mieux"), (page.IsComparing, page.ResultText));
        var change = Assert.Single(page.Checks);
        Assert.Equal(("Suite bureautique 2027", "Échec : Absent", "Conforme : 16.0.19725"), (change.Name, change.Before, change.After));
        page.ClearComparisonCommand.Execute(null);
        Assert.False(page.IsComparing);

        var machine = Assert.Single(page.Machines);
        Assert.StartsWith("Gardée · 21", machine.Text, StringComparison.Ordinal);
        await page.RemoveMachineCommand.ExecuteAsync(machine);
        Assert.Empty(page.Machines);
    }

    [Fact]
    public async Task ImageOfABuild_IsProposed_AndItsTrialIsShownWithTheBuild()
    {
        var root = _host.Get<TrialService>().Layout.Root;
        var journal = new BuildJournal { Id = "20261228-200000-CCCCCC", Workspace = root, Preset = "Poste comptabilité", State = BuildState.Succeeded, Updated = TrialSamples.Start };
        journal.Outputs.Add(new JournalOutput("ISO", Image, 1));
        new BuildJournals(_host.Get<IFileSystem>()).Save(journal);
        var page = await OpenAsync();
        Assert.Equal(Image, page.Image);

        var builds = _host.Get<ApplyViewModel>();
        await builds.OnActivatedAsync();
        await WaitAsync(() => builds.Builds is [{ ImageToTry: not null }]);
        var opened = new List<string>();
        _host.Messenger.Register<List<string>, NavigateToPageNamedRequest>(opened, static (list, message) => list.Add(message.PageTypeName));
        builds.TryImageCommand.Execute(builds.Builds[0].ImageToTry);
        Assert.Equal([nameof(TrialViewModel)], opened);

        await page.OnActivatedAsync();
        await page.RunCommand.ExecuteAsync(null);
        Assert.Equal(journal.Id, page.Results[0].Report.Image.BuildId);
        await WaitAsync(() => builds.Builds is [{ Trial: not null, ImageToTry: null }]);
        Assert.StartsWith("Essai : ", builds.Builds[0].TrialText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UndoAndRedo_KeepTheChosenImage_AndAnotherPresetForgetsIt()
    {
        var undo = _host.Get<UndoService>();
        var page = await OpenAsync();
        page.Image = Image;
        page.MemoryMb = 8192;
        undo.Undo();
        Assert.Equal(4096, page.MemoryMb);
        await page.OnActivatedAsync();
        Assert.Equal(Image, page.Image);
        undo.Redo();
        await page.OnActivatedAsync();
        Assert.Equal((Image, 8192), (page.Image, page.MemoryMb));

        _host.Session.LoadPreset(new Preset { Name = "Autre" }, null);
        await page.OnActivatedAsync();
        Assert.Empty(page.Image);
    }

    [Fact]
    public async Task Edition_IsChosenForAnIsoWithoutAnswers()
    {
        var iso = new TestIso("ESSAI").File("sources/install.wim", TestWim.Create(("Windows 11 Famille", "Core", "fr-FR", 1), ("Windows 11 Professionnel", "Professional", "fr-FR", 1))).Save(Path.Combine(_folder.FullName, "origine.iso"));
        _host.Session.Preset.Unattend.Enabled = false;
        var page = await OpenAsync();
        page.Image = iso;
        await WaitAsync(() => page.HasEdition);
        Assert.Equal(["Windows 11 Famille", "Windows 11 Professionnel"], page.Editions.Select(e => e.Label));
        Assert.Equal(1, page.Edition);
        Assert.Contains(page.Issues, i => i.Code == TrialIssues.Edition);
        page.Edition = 0;
        Assert.Equal(1, page.Edition);
        page.Edition = 2;
        await WaitAsync(() => !page.Issues.Any(i => i.Code == TrialIssues.Edition));

        // Une autre image a ses propres éditions ; avec les réponses du preset, l'essai ne choisit pas.
        page.Image = Image;
        await WaitAsync(() => !page.HasEdition);
        Assert.Equal(1, page.Edition);
        _host.Session.Preset.Unattend.Enabled = true;
        page.Image = iso;
        // L'espace libre est celui de l'ordinateur qui fait le test : un disque presque plein ajoute son avertissement.
        await WaitAsync(() => page.Issues.All(i => i.Code == TrialIssues.Space));
        Assert.False(page.HasEdition);
    }

    private async Task<TrialViewModel> OpenAsync()
    {
        var page = _host.Get<TrialViewModel>();
        await page.OnActivatedAsync();
        return page;
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 1000 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }
}
