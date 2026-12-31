using Ntlike.App.Messages;
using Ntlike.App.Services.Finish;
using Ntlike.App.Tests.ViewModels.Finish;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Execution;
using Ntlike.Core.Installed;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.ViewModels.Installed;

public sealed class InstalledViewModelTests : IDisposable
{
    private readonly FinishHost _host = new();

    private InstalledViewModel Page => _host.Get<InstalledViewModel>();

    public void Dispose() => _host.Dispose();

    private static Preset CreatePreset()
    {
        var preset = new Preset { Name = "Poste" };
        preset.Components.RemoveAppx.Add("Clipchamp.Clipchamp");
        return preset;
    }

    private async Task OpenAsync()
    {
        _host.Session.LoadPreset(CreatePreset(), null);
        await Page.OnActivatedAsync();
        await Page.OpenCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task Activation_ReadsNoWindows()
    {
        await Page.OnActivatedAsync();

        Assert.Equal([InstalledViewModel.ThisComputer, @"E:\"], Page.Targets);
        Assert.Empty(_host.Host.Installed.Calls);
        Assert.False(Page.IsOpen);
        Assert.False(Page.Preset.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public async Task Open_ShowsTheWindowsInEveryPage_AndCloses()
    {
        await OpenAsync();

        var mounted = _host.Session.Mounted!;
        Assert.Equal(DismImageRef.Online, mounted.ImageRef);
        Assert.True(mounted.ReadOnly);
        Assert.Equal("Windows installé", mounted.StatusText);
        Assert.Equal("PC-COMPTA-12", mounted.DisplayName);
        Assert.Equal(@"Windows 11 Professionnel 25H2 (26200.6584) · fr-FR · x64 · C:\", Page.Description);

        await Page.CloseCommand.ExecuteAsync(null);
        Assert.Null(_host.Session.Mounted);
        Assert.DoesNotContain(_host.Dism.Calls, c => c.StartsWith("Unmount", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VirtualDisk_IsDetachedOnClose()
    {
        await Page.OnActivatedAsync();
        _host.Dialogs.FilesToOpen.Enqueue(@"D:\VM\poste.vhdx");
        Page.ChooseDiskCommand.Execute(null);
        await Page.OpenCommand.ExecuteAsync(null);

        Assert.Equal(DismImageRef.Offline(@"F:\"), _host.Session.Mounted!.ImageRef);
        Assert.False(Page.Preset.CanUseUsers);
        await Page.CloseCommand.ExecuteAsync(null);
        Assert.Equal([@"open D:\VM\poste.vhdx", @"close D:\VM\poste.vhdx"], _host.Host.Installed.Calls);
    }

    /// <summary>Le disque n'est ouvert en écriture que le temps de l'exécution ; ses points de contrôle sont annoncés avant.</summary>
    [Fact]
    public async Task VirtualDisk_IsWritableOnlyWhileAPlanRuns()
    {
        var computer = _host.Host.Installed;
        computer.Children = ["poste_1.avhdx", "poste_2.avhdx"];
        await Page.OnActivatedAsync();
        Page.Target = @"D:\VM\poste.vhdx";
        await Page.OpenCommand.ExecuteAsync(null);
        computer.Calls.Clear();

        await Page.Repair.SimulateCommand.ExecuteAsync(null);
        Assert.Empty(computer.Calls);
        await Page.Repair.RepairCommand.ExecuteAsync(null);
        Assert.Equal([@"write D:\VM\poste.vhdx", @"read D:\VM\poste.vhdx"], computer.Calls);
        Assert.EndsWith("\nModifier poste.vhdx rend inutilisable : poste_1.avhdx et 1 autre(s).", _host.Dialogs.Messages[^1].Message, StringComparison.Ordinal);
        Assert.NotNull(_host.Session.Mounted);

        // Le disque pris entre-temps : rien n'est lancé.
        computer.Error = new InstalledHostException("Disque utilisé.");
        var runs = _host.Runner.Commands.Count;
        await Page.Repair.RepairCommand.ExecuteAsync(null);
        Assert.Equal(("error", "Disque utilisé.", runs), (_host.Dialogs.Messages[^1].Kind, _host.Dialogs.Messages[^1].Message, _host.Runner.Commands.Count));
        Assert.Null(_host.Session.Mounted);
    }

    [Fact]
    public async Task Compare_ShowsDifferencesBySection_AndSavesThem()
    {
        _host.Host.Installed.Comparison = new InstalledComparison
        {
            Computer = new ComparedComputer { Name = "PC-COMPTA-12" },
            Differences = [new InstalledDifference { Section = "components", Kind = DifferenceKind.Present, Name = "Clipchamp" }],
            Notes = ["Outil"],
        };
        await OpenAsync();
        Page.Preset.Users = true;
        await Page.Preset.CompareCommand.ExecuteAsync(null);

        Assert.Contains("compare users", _host.Host.Installed.Calls);
        Assert.Equal("PC-COMPTA-12 : 1 différence", Page.Preset.Verdict);
        Assert.Equal("Clipchamp", Assert.Single(Assert.Single(Page.Preset.Groups).Items).Name);

        var file = Path.Combine(Path.GetTempPath(), "ntlike-comparaison-" + Guid.NewGuid().ToString("N") + ".html");
        _host.Dialogs.FilesToSave.Enqueue(file);
        Page.Preset.SaveCommand.Execute(null);
        Assert.Contains("Clipchamp", File.ReadAllText(file), StringComparison.Ordinal);
        File.Delete(file);
    }

    [Fact]
    public async Task Apply_AsksForThisComputer_ThenRunsThePlan()
    {
        await OpenAsync();
        _host.Dialogs.ConfirmAnswer = false;
        await Page.Preset.ApplyCommand.ExecuteAsync(null);
        Assert.Null(Page.Context.Run);
        Assert.Contains(_host.Dialogs.Messages, m => m.Kind == "confirm" && m.Message.StartsWith("Modifier PC-COMPTA-12 ?", StringComparison.Ordinal));

        _host.Dialogs.ConfirmAnswer = true;
        await Page.Preset.ApplyCommand.ExecuteAsync(null);
        var run = Page.Context.Run!;
        Assert.True(run.State is PlanRunState.Succeeded or PlanRunState.SucceededWithWarnings, run.Error);
        Assert.Contains(run.Steps, s => s.Title.Length > 0);
    }

    [Fact]
    public async Task Apply_NamesBothEditions_BeforeAChangeWithoutReturn()
    {
        await OpenAsync();
        _host.Session.Preset.Settings.Edition = "Education";
        _host.Dialogs.ConfirmAnswer = false;
        await Page.Preset.ApplyCommand.ExecuteAsync(null);

        Assert.EndsWith("\nPC-COMPTA-12 passe de Windows 11 Professionnel à Windows 11 Éducation : Windows redémarre seul dans les deux heures.", _host.Dialogs.Messages[^1].Message, StringComparison.Ordinal);
        Assert.Null(Page.Context.Run);
    }

    [Fact]
    public async Task Simulate_AsksNothing()
    {
        await OpenAsync();
        await Page.Preset.SimulateCommand.ExecuteAsync(null);

        Assert.True(Page.Context.Run!.IsSimulation);
        Assert.Empty(_host.Dialogs.Messages);
        Assert.Empty(_host.Runner.Commands);
    }

    [Fact]
    public async Task Error_IsShown()
    {
        _host.Host.Installed.Error = new InstalledHostException("Pas de Windows sur ce disque.", "x.vhdx");
        await OpenAsync();

        Assert.Contains(_host.Dialogs.Messages, m => m is ("error", _, "Pas de Windows sur ce disque.\nx.vhdx"));
        Assert.False(Page.IsOpen);
    }

    [Fact]
    public async Task Repair_ChecksOneByOne_ThenAsksWithTheConsequences()
    {
        await OpenAsync();
        var computer = _host.Host.Installed;
        computer.Repairs[RepairKind.Store] = new RepairResult { Kind = RepairKind.Store, State = RepairState.Damaged, Text = "Réparable", Details = ["un", "deux"] };
        foreach (var row in Page.Repair.Rows)
        {
            row.IsSelected = row.Kind is RepairKind.Store or RepairKind.Boot;
        }

        await Page.Repair.CheckCommand.ExecuteAsync(null);
        Assert.Equal(["inspect store", "inspect boot"], computer.Calls.Skip(1));
        Assert.Equal(("Réparable", "un\ndeux", true), (Page.Repair.Rows[0].Text, Page.Repair.Rows[0].Details, Page.Repair.Rows[0].NeedsRepair));

        await Page.Repair.RepairCommand.ExecuteAsync(null);
        Assert.Contains(_host.Dialogs.Messages, m => m.Message == "Modifier PC-COMPTA-12 ?\nMagasin de composants, Fichiers de démarrage\nCe Windows devient celui qui démarre par défaut.");
        Assert.Equal(PlanRunState.Succeeded, Page.Context.Run!.State);
        Assert.Null(Page.Repair.Rows[0].Result);

        foreach (var row in Page.Repair.Rows)
        {
            row.IsSelected = false;
        }

        Assert.False(Page.Repair.CheckCommand.CanExecute(null));
    }

    [Fact]
    public async Task Repair_OfAnotherWindows_LeavesWhatNeedsAStartedOne()
    {
        await Page.OnActivatedAsync();
        Page.Target = @"E:\";
        await Page.OpenCommand.ExecuteAsync(null);

        Assert.Equal([RepairKind.Apps, RepairKind.Recovery, RepairKind.Wmi], Page.Repair.Rows.Where(r => !r.IsAvailable).Select(r => r.Kind));
        Assert.False(Page.Upgrade.ReadResultCommand.CanExecute(null));
        Assert.False(Page.Updates.SearchCommand.CanExecute(null));
        Assert.True(Page.Updates.InstallPresetCommand.CanExecute(null));
    }

    [Fact]
    public async Task Upgrade_WritesThePreset_ChecksFirst_ThenRuns()
    {
        await OpenAsync();
        Assert.False(Page.Upgrade.UpgradeCommand.CanExecute(null));
        Page.Upgrade.Media = @"\\nas\win11 ";
        Page.Upgrade.Downloads = UpgradeDownloads.NoDrivers;
        Page.Upgrade.PublishSnapin = true;
        var options = _host.Session.Preset.Deployment.Upgrade;
        Assert.Equal((@"\\nas\win11", UpgradeDownloads.NoDrivers, true, true), (options.Media, options.Downloads, options.Enabled, _host.Session.IsDirty));

        await Page.Upgrade.UpgradeCommand.ExecuteAsync(null);
        Assert.Equal(@"check \\nas\win11", _host.Host.Installed.Calls[^1]);
        Assert.Contains(_host.Dialogs.Messages, m => m.Message.StartsWith("Modifier PC-COMPTA-12 ?\n26200.6584 vers Windows 11 Professionnel 26200.7462.", StringComparison.Ordinal));
        Assert.Contains(_host.Runner.Commands, c => c.Contains("-Action Upgrade", StringComparison.Ordinal));

        // Un contrôle qui refuse ne lance rien.
        _host.Host.Installed.Upgrade = _host.Host.Installed.Upgrade with { Findings = [new UpgradeFinding { Severity = Core.Validation.IssueSeverity.Error, Text = "Langue différente" }] };
        await Page.Upgrade.ScanCommand.ExecuteAsync(null);
        Assert.EndsWith(" : impossible", Page.Upgrade.CheckText, StringComparison.Ordinal);
        await Page.Upgrade.UpgradeCommand.ExecuteAsync(null);
        Assert.Equal(("error", "Langue différente"), (_host.Dialogs.Messages[^1].Kind, _host.Dialogs.Messages[^1].Message));

        _host.Host.Installed.LastUpgrade = new UpgradeResult { State = UpgradeState.Failed, Text = "Échec 0xC1900208", Advice = "Application incompatible", Details = ["Ancien antivirus"] };
        await Page.Upgrade.ReadResultCommand.ExecuteAsync(null);
        Assert.Equal(("Échec 0xC1900208", "Application incompatible\nAncien antivirus"), (Page.Upgrade.ResultText, Page.Upgrade.ResultDetails));

        var folder = Directory.CreateTempSubdirectory("ntlike-niveau-").FullName;
        try
        {
            var script = Path.Combine(folder, "niveau.ps1");
            _host.Dialogs.FilesToSave.Enqueue(script);
            Page.Upgrade.ApplyToUsers = true;
            Page.Upgrade.ExportScriptCommand.Execute(null);
            Assert.Contains("$NtlApply = 'niveau.preset.ps1'", File.ReadAllText(script), StringComparison.Ordinal);
            Assert.Contains("$NtlUsers = $true", File.ReadAllText(script), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(folder, "niveau.preset.ps1")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        // Un autre preset remplace les champs.
        _host.Session.LoadPreset(CreatePreset(), null);
        Assert.Null(Page.Upgrade.Media);
        Assert.Null(Page.Upgrade.CheckText);
    }

    [Fact]
    public async Task Updates_AreChosen_Installed_AndTheirHistoryShown()
    {
        await OpenAsync();
        var computer = _host.Host.Installed;
        Page.Updates.Time = new DayClock(2026, 6, 1);
        Assert.Null(Page.Updates.SupportText);
        Page.Updates.Time = new DayClock(2030, 1, 2);
        Assert.Equal("Windows 11 25H2 : plus de mises à jour depuis le 12/10/2027.", Page.Updates.SupportText);
        await Page.Updates.SearchCommand.ExecuteAsync(null);
        Assert.True(Page.Updates.IsUpToDate);

        computer.Updates.AddRange([new() { Id = "a", Title = "Cumulative", Kb = 5072033, Size = 1 << 20 }, new() { Id = "b", Title = "Intel - net", Driver = true }]);
        await Page.Updates.SearchCommand.ExecuteAsync(null);
        Assert.Equal([true, false], Page.Updates.Available.Select(u => u.IsSelected));
        await Page.Updates.InstallCommand.ExecuteAsync(null);
        Assert.Contains(_host.Dialogs.Messages, m => m.Message == "Modifier PC-COMPTA-12 ?\n– Cumulative");
        Assert.Empty(Page.Updates.Available);

        computer.History.Add(new() { Title = "Cumulative", State = UpdateHistoryState.Failed, Code = "0x80073712", Meaning = "Magasin de composants endommagé" });
        await Page.Updates.ReadHistoryCommand.ExecuteAsync(null);
        Assert.Equal(("échec 0x80073712 : Magasin de composants endommagé", true), (Page.Updates.History[0].State, Page.Updates.History[0].IsFailure));

        // Sans mise à jour dans le preset, rien n'est lancé.
        await Page.Updates.InstallPresetCommand.ExecuteAsync(null);
        Assert.Contains(_host.Dialogs.Messages, m => m == ("info", "Installer", "Rien à faire sur PC-COMPTA-12."));
    }

    [Fact]
    public async Task RemovalsAgain_AreSetUp_Shown_AndStopped()
    {
        await OpenAsync();
        await Page.Updates.ReadKeepCommand.ExecuteAsync(null);
        Assert.Equal("Aucune tâche", Page.Updates.KeepText);
        Assert.False(Page.Updates.StopKeepingCommand.CanExecute(null));

        _host.Host.Installed.Keep = new KeepState { Registered = true, Preset = "Poste", Removed = 2, Written = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero) };
        await Page.Updates.StartKeepingCommand.ExecuteAsync(null);
        Assert.Equal("« Poste », 2 retraits refaits le 28/12/2026", Page.Updates.KeepText);
        Assert.Contains(_host.Runner.Commands, c => c.Contains("-Action Register", StringComparison.Ordinal));
        await Page.Updates.StopKeepingCommand.ExecuteAsync(null);
        Assert.Contains(_host.Runner.Commands, c => c.Contains("-Action Unregister", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Draft_SaysWhenNothingChanged()
    {
        await OpenAsync();
        _host.Dialogs.FilesToOpen.Enqueue(@"D:\install.wim");
        await Page.Preset.DraftCommand.ExecuteAsync(null);

        // Image absente : l'erreur est expliquée, le preset courant reste.
        Assert.Contains(_host.Dialogs.Messages, m => m.Kind == "error" && m.Message.Contains("install.wim", StringComparison.Ordinal));
        Assert.Equal("Poste", _host.Session.Preset.Name);
    }

    [Fact]
    public void Source_LeadsToThePage()
    {
        var messages = _host.Capture<NavigateToPageNamedRequest>();
        _host.Get<SourceViewModel>().ShowInstalledCommand.Execute(null);
        Assert.Equal(nameof(InstalledViewModel), Assert.Single(messages).PageTypeName);
    }

    private sealed class DayClock(int year, int month, int day) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => new(year, month, day, 12, 0, 0, TimeSpan.Zero);
    }

    [Fact]
    public async Task SecureBoot_IsRead_AndEachStepAsksFirst()
    {
        _host.Host.Installed.SecureBoot = Infrastructure.FakeBootAudits.Computer();
        Assert.False(Page.SecureBoot.ReadCommand.CanExecute(null));
        await OpenAsync();
        await Page.SecureBoot.ReadCommand.ExecuteAsync(null);

        Assert.Equal("actif, 2011 et 2023", Page.SecureBoot.Lines[0].Value);
        Assert.Contains(Page.SecureBoot.Lines, l => l is { Label: "Dernier blocage", IsProblem: true });
        Assert.DoesNotContain(Page.SecureBoot.Lines, l => l.Value.Length == 0);

        _host.Dialogs.ConfirmAnswer = false;
        await Page.SecureBoot.RevokeCommand.ExecuteAsync(null);
        var question = _host.Dialogs.Messages.Last(m => m.Kind == "confirm");
        Assert.Contains("Ne se défait pas", question.Message, StringComparison.Ordinal);
        Assert.Contains("PC-COMPTA-12", question.Message, StringComparison.Ordinal);
        Assert.Null(Page.Context.Run);

        _host.Host.Installed.SecureBoot = null;
        await Page.SecureBoot.ReadCommand.ExecuteAsync(null);
        Assert.True(Page.SecureBoot.IsMissing);
        Assert.Empty(Page.SecureBoot.Lines);
    }

    /// <summary>Une étape en échec a pu changer le micrologiciel : la page montre l'état d'après, pas celui d'avant.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(3010)]
    [InlineData(1)]
    public async Task SecureBoot_IsReadAgain_AfterEveryStepThatRan(int code)
    {
        _host.Host.Installed.SecureBoot = Infrastructure.FakeBootAudits.Computer();
        await OpenAsync();
        _host.Runner.Answer(string.Empty, code);

        await Page.SecureBoot.DeployCommand.ExecuteAsync(null);

        Assert.NotNull(Page.Context.Run);
        Assert.Equal(1, _host.Host.Installed.Calls.Count(c => c == "secureboot"));
        Assert.NotEmpty(Page.SecureBoot.Lines);
    }
}
