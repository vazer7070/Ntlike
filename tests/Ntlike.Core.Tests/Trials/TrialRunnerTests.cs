using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Downloads;
using Ntlike.Core.Trials;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Trials;

/// <summary>Déroulement d'un essai avec une fausse machine : fin de l'installation, coupure, réinstallation, maintenance, arrêts et nettoyage.</summary>
public sealed class TrialRunnerTests : IDisposable
{
    private const string Password = "Secret-9876";

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ntlike-essai-");
    private readonly FakeTrialHost _host = new();
    private readonly FakeDiskReader _disk = new();
    private readonly IFileSystem _files = LocalPathFileSystem.ForThisComputer();
    private readonly List<TrialProgress> _progress = [];

    private WorkspaceLayout Layout => new(_folder.FullName);

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public async Task Installation_IsFollowed_Checked_AndErased()
    {
        _host.States = [Off(), Booting(), Guest(g => g with { Setup = true }), Guest(g => g with { PostSetup = true, PostSetupRunning = true }), Over(), Over()];
        var report = await RunAsync(Preset());
        Assert.Equal("Conforme", report.Verdict);
        var result = Assert.Single(report.Results);
        Assert.Equal((true, "dans la machine", "Windows 11 10.0.26200.1"), (result.Machine.StartsWith(TrialMachine.Prefix, StringComparison.Ordinal), result.Reading, result.System));
        Assert.Equal(["create", "start media", "start disk", "job", "remove"], _host.Calls);
        Assert.Equal(["Machine démarrée", "Machine éteinte d'elle-même", "Machine démarrée", "Windows se prépare", "Post-installation", "Installation finie", "Contrôle dans la machine"], result.Moments.Where(m => m.Text.Length > 0).Select(m => m.Text));

        // Le rapport, lisible seul, est rangé avec les essais ; aucun secret n'y est.
        var stored = Assert.Single(new TrialStore(_files).List(Layout));
        Assert.Equal(report.Id, stored.Report.Id);
        var html = _files.ReadAllText(stored.Html);
        Assert.Contains("data:image/jpeg;base64,", html, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, html + stored.Report.ToJson() + string.Concat(_progress.Select(p => p.Text)), StringComparison.Ordinal);
        Assert.Contains(_host.Jobs[0].Secrets.Values, v => v == Password);
        Assert.Contains("Installed.ps1", _host.Jobs[0].Files.Keys);
    }

    [Fact]
    public async Task AnswerFile_IsGivenBesideTheImage_ThenDeleted()
    {
        // L'ISO d'un autre : réponses minimales, compte au hasard.
        var preset = new Preset { Name = "Vide" };
        string? answer = null;
        _host.OnCreate = machine => answer = _files.ReadAllText(machine.AnswerFile!);
        _host.States = [Over(), Over()];
        var plan = Plan(preset);
        Assert.Equal(TrialAnswer.Minimal, plan.Answer);
        Assert.Contains(plan.Additions, a => a.Contains(TrialPlan.Account, StringComparison.Ordinal));
        await RunAsync(plan);
        Assert.Contains(TrialPlan.Account, answer, StringComparison.Ordinal);
        Assert.Equal(TrialPlan.Account, Assert.Single(_host.Accounts).User);
        Assert.False(_files.FileExists(_host.Machine!.AnswerFile!));
    }

    [Fact]
    public async Task PowerCut_HappensOnce_DuringTheFirstStart()
    {
        _host.States = [Guest(g => g with { Setup = true, PostSetup = true }), Guest(g => g with { PostSetup = true, PostSetupRunning = true }), Guest(g => g with { PostSetup = true, PostSetupRunning = true }), Over(), Over()];
        var report = await RunAsync(Preset(TrialScenario.PowerCut));
        Assert.Equal(["create", "start media", "cut", "start disk", "job", "remove"], _host.Calls);
        Assert.Contains(report.Checks, c => c is { Name: "Coupure de courant", State: TrialCheckState.Right });

        // Installation déjà finie : l'essai le dit.
        _host.Reset([Over(), Over()]);
        report = await RunAsync(Preset(TrialScenario.PowerCut));
        Assert.Contains(report.Checks, c => c is { Name: "Coupure de courant", State: TrialCheckState.Review });
    }

    [Fact]
    public async Task Reinstall_StartsOnTheMediaAgain_AndProvesTheNewWindows()
    {
        _host.States = [Over(), Over(), Off(), Over(), Over()];
        _host.InstallDates = new(["2026-12-29T10:00:00Z", "2026-12-29T11:00:00Z", "2026-12-29T11:00:00Z"]);
        var report = await RunAsync(Preset(TrialScenario.Reinstall));
        Assert.Equal(["create", "start media", "job", "cut", "start media", "start disk", "job", "job", "remove"], _host.Calls);
        Assert.Contains(report.Checks, c => c is { Name: "Réinstallation", State: TrialCheckState.Right });

        _host.Reset([Over(), Over(), Over(), Over()]);
        Assert.Contains((await RunAsync(Preset(TrialScenario.Reinstall))).Checks, c => c is { Name: "Réinstallation", State: TrialCheckState.Failed });
    }

    [Fact]
    public async Task TwoDisks_ComparesTheSecondOne()
    {
        _host.States = [Over(), Over()];
        _host.Fingerprints = new(["témoin", "témoin"]);
        Assert.Contains((await RunAsync(Preset(TrialScenario.TwoDisks))).Checks, c => c is { Name: "Second disque intact", State: TrialCheckState.Right });
        Assert.Equal(["create", "fingerprint", "start media", "job", "stop", "fingerprint", "remove"], _host.Calls);

        _host.Reset([Over(), Over()]);
        _host.Fingerprints = new(["témoin", "vide"]);
        Assert.Equal(TrialCheckState.Failed, (await RunAsync(Preset(TrialScenario.TwoDisks))).State);
    }

    [Fact]
    public async Task Maintenance_AddsTheUpdate_Restarts_AndTellsBothVersions()
    {
        var update = Path.Combine(_folder.FullName, "kb.msu");
        File.WriteAllText(update, "x");
        File.WriteAllText(Path.Combine(_folder.FullName, "fod.iso"), "x");
        var preset = Preset(TrialScenario.Maintenance);
        (preset.Trial.Update, preset.Trial.Capability, preset.Trial.CapabilitySource) = (update, "OpenSSH.Server~~~~0.0.1.0", Path.Combine(_folder.FullName, "fod.iso"));
        _host.States = [Over(), Over(), Booting(), Over(), Over()];
        _host.Maintenance = """{"before":"26200.1","after":"26200.1","parts":[{"name":"kb.msu","done":true,"restart":true,"message":"","seconds":700},{"name":"OpenSSH.Server~~~~0.0.1.0","done":false,"restart":false,"message":"0x800f0950","seconds":3}]}""";
        _host.Version = "10.0.26200.900";
        var report = await RunAsync(preset);
        Assert.Contains(report.Checks, c => c is { Name: "kb.msu", State: TrialCheckState.Right, Actual: "installé en 11 min" });
        Assert.Contains(report.Checks, c => c is { State: TrialCheckState.Failed, Actual: "0x800f0950" });
        Assert.Contains(report.Checks, c => c is { Name: "Redémarrage après la maintenance", Actual: "26200.1 devient 26200.900" });
        Assert.Contains("-Update \"kb.msu\"", _host.Jobs[0].Arguments, StringComparison.Ordinal);
        Assert.Equal([update], _host.Jobs[0].Copies);
    }

    [Fact]
    public async Task NobodyCanLogOn_SoTheDiskIsReadOnceTheMachineRests()
    {
        _host.States = [Booting(), new TrialMachineState { Running = true, Heartbeat = true, Answer = TrialGuestAnswer.NoAccount, Cpu = 80, Uptime = 600 }, new TrialMachineState { Running = true, Heartbeat = true, Answer = TrialGuestAnswer.NoAccount, Cpu = 1, Uptime = 900 }];
        var preset = Preset();
        preset.Unattend.LocalAccounts.Clear();
        _disk.Unfinished = 1;
        var plan = Plan(preset);
        Assert.Contains(plan.Issues, i => i.Code == TrialIssues.NoAccount);
        var result = Assert.Single((await RunAsync(plan)).Results);
        Assert.Equal("sur le disque, machine éteinte", result.Reading);
        Assert.Equal(["create", "start media", "stop", "start disk", "stop", "remove"], _host.Calls);
        Assert.Contains("aucun compte", _disk.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MachineThatNobodyEnters_IsNeverSimplyRight()
    {
        // Sans compte : le disque dit ce qu'il peut, le reste est à regarder.
        var resting = new TrialMachineState { Running = true, Heartbeat = true, Answer = TrialGuestAnswer.NoAccount, Cpu = 1, Uptime = 900 };
        var preset = Preset();
        preset.Unattend.LocalAccounts.Clear();
        _host.States = [resting];
        Assert.Equal("Conforme, 1 point à regarder", (await RunAsync(preset)).Verdict);

        // Les comptes du preset sont refusés : ce qu'il demande n'y est pas.
        _host.Reset([resting with { Answer = TrialGuestAnswer.Refused }]);
        var report = await RunAsync(Preset());
        Assert.Equal(TrialCheckState.Failed, report.State);
        Assert.Contains(report.Checks, c => c is { Section: "Comptes", Name: "Ouverture de session", State: TrialCheckState.Failed });

        // Refusés parce que Windows n'avait pas fini, puis acceptés : la machine est contrôlée en marche.
        _host.Reset([.. Enumerable.Repeat(resting with { Answer = TrialGuestAnswer.Refused }, 41), Over()]);
        _disk.Unfinished = 1;
        report = await RunAsync(Preset());
        Assert.Equal(("Conforme", "dans la machine"), (report.Verdict, report.Results[0].Reading));
    }

    [Fact]
    public async Task RequestedScenario_IsAlwaysInTheReport_WithTheRealReason()
    {
        // La première installation se fige : la réinstallation, la coupure et la maintenance n'ont pas eu lieu.
        foreach (var scenario in new[] { TrialScenario.Reinstall, TrialScenario.PowerCut, TrialScenario.Maintenance })
        {
            var preset = Preset(scenario);
            preset.Trial.Update = _folder.FullName + "/kb.msu";
            _host.Reset([Booting()]);
            _host.Screen = _ => "même écran"u8.ToArray();
            var report = await RunAsync(preset);
            Assert.Contains(report.Checks, c => c.Name == TrialText.Name(scenario) && c is { State: TrialCheckState.Failed, Actual: "non faite : l'installation ne s'est pas finie" });

            // Personne n'entre dans la machine : la raison est celle-là, pas « déjà finie ».
            _host.Reset([new TrialMachineState { Running = true, Heartbeat = true, Answer = TrialGuestAnswer.NoAccount, Cpu = 1, Uptime = 900 }]);
            preset.Unattend.LocalAccounts.Clear();
            report = await RunAsync(preset);
            Assert.Contains(report.Checks, c => c.Name == TrialText.Name(scenario) && c is { State: TrialCheckState.Skipped, Actual: "non faite : aucun compte pour entrer dans la machine" });
        }

        // Coupée, puis jamais finie.
        _host.Reset([Guest(g => g with { PostSetup = true, PostSetupRunning = true }), Booting()]);
        Assert.Contains((await RunAsync(Preset(TrialScenario.PowerCut))).Checks, c => c is { Name: "Coupure de courant", State: TrialCheckState.Failed });

        // Écarté par le plan : le rapport garde la raison.
        _host.Reset([Over(), Over()]);
        var plan = Plan(Preset(TrialScenario.Normal, TrialScenario.Maintenance));
        var skipped = (await RunAsync(plan)).Results[^1];
        Assert.Equal((TrialScenario.Maintenance, TrialCheckState.Skipped, plan.Issues.Single(i => i.Code == TrialIssues.Maintenance).Message), (skipped.Scenario, skipped.State, skipped.Checks[0].Actual));
        Assert.Equal(2, new TrialStore(_files).List(Layout).First(t => t.Report.Id == plan.Id).Report.Results.Count);
    }

    [Fact]
    public async Task FailedCreation_IsErased_EvenWhenTheMachineWasToBeKept()
    {
        var preset = Preset();
        preset.Trial.KeepMachine = true;
        _host.States = [Over()];
        _host.OnCreate = _ => throw new TrialHostException("Disque plein");
        Assert.False(Assert.Single((await RunAsync(preset)).Results).Kept);
        Assert.Equal(["create", "remove"], _host.Calls);
    }

    [Theory]
    [InlineData(true, null, TrialGuestAnswer.Unreachable, 600, 900)]
    [InlineData(false, null, TrialGuestAnswer.Unreachable, 1800, 2400)]
    [InlineData(false, 14393, TrialGuestAnswer.Unreachable, 1800, 2400)]
    [InlineData(false, 9600, TrialGuestAnswer.Unreachable, 600, 900)]
    [InlineData(false, 9600, TrialGuestAnswer.Refused, 600, 900)]
    public async Task MachineWithoutPowerShellDirect_IsCheckedOnItsDisk(bool isDisabled, int? build, TrialGuestAnswer answer, int least, int most)
    {
        // Le service vmicvmsession est « sans risque » dans le catalogue : l'image désactivée est correcte, sa machine ne répond jamais.
        var preset = Preset();
        if (isDisabled)
        {
            preset.Services.Changes.Add(new ServiceChange { Name = "vmicvmsession", StartMode = ServiceStartMode.Disabled });
        }

        _host.States = [new TrialMachineState { Running = true, Heartbeat = true, Answer = answer, Cpu = 1, Uptime = 900 }];
        var report = await RunAsync(Plan(preset, build is null ? null : new WimImageInfo { Index = 1, Name = "Windows Server", EditionId = "ServerStandard", InstallationType = "Server", Build = build }));
        Assert.Equal(("Conforme, 1 point à regarder", "sur le disque, machine éteinte"), (report.Verdict, report.Results[0].Reading));
        Assert.InRange(report.Seconds, least, most);
        Assert.Contains("n'ouvre pas de session", _disk.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false, TrialCheckState.Failed)]
    [InlineData(null, false, TrialCheckState.Review)]
    [InlineData(true, false, TrialCheckState.Right)]
    [InlineData(null, true, TrialCheckState.Right)]
    public async Task Linux_ThatDoesNothing_MustProveThatItStarted(bool? started, bool login, TrialCheckState state)
    {
        // Un micrologiciel sans rien à lancer est aussi calme qu'un système installé.
        _host.States = [new TrialMachineState { Running = true, Heartbeat = true, Cpu = 1, Uptime = 900 }];
        _host.Screen = _ => "aucun disque ne démarre"u8.ToArray();
        (_host.Login, _disk.Started) = (login, started);
        var report = await RunAsync(new Preset { Name = "Serveur", System = PresetSystem.Linux });
        Assert.Equal(state, Assert.Single(report.Checks, c => c.Name == "Démarrage").State);
        Assert.Equal(state == TrialCheckState.Failed, report.State == TrialCheckState.Failed);
        Assert.NotNull(report.Results[0].Moments.Single(m => m.Text == "La machine ne fait plus rien").Screen);
    }

    [Fact]
    public async Task FrozenScreen_AndTimeout_StopTheTrial_WithTheReason()
    {
        _host.States = [Booting()];
        _host.Screen = _ => "même écran"u8.ToArray();
        var report = await RunAsync(Preset());
        Assert.Contains(report.Checks, c => c is { Name: "Installation finie", State: TrialCheckState.Failed } && c.Actual.StartsWith("écran inchangé", StringComparison.Ordinal));
        Assert.InRange(report.Seconds, 1800, 2400);
        Assert.Equal("remove", _host.Calls[^1]);

        _host.Reset([Booting()]);
        _host.Screen = null;
        var preset = Preset();
        preset.Trial.TimeoutMinutes = 60;
        report = await RunAsync(preset);
        Assert.Contains(report.Checks, c => c.Actual == "pas finie après 1 h 00");
        Assert.True(report.Results[0].Moments.Count(m => m.Screen is not null) <= 40);

        // Post-installation qui n'avance plus : la machine est contrôlée quand même.
        _host.Reset([Guest(g => g with { PostSetup = true, PostSetupRunning = true })]);
        _host.Screen = _ => "même écran"u8.ToArray();
        report = await RunAsync(Preset());
        Assert.Contains(report.Checks, c => c.Actual == "n'avance plus : post-installation");
        Assert.Contains("job", _host.Calls);
    }

    [Fact]
    public async Task ErrorOfOneScenario_DoesNotStopTheNext_AndEveryMachineIsErased()
    {
        var preset = Preset(TrialScenario.Normal, TrialScenario.PowerCut);
        _host.States = [Over(), Over()];
        _host.OnCreate = machine => _ = machine.Name.EndsWith("-1", StringComparison.Ordinal) ? throw new TrialHostException("Disque plein", "0x80070070") : 0;
        var report = await RunAsync(preset);
        Assert.Contains(report.Results[0].Checks, c => c is { State: TrialCheckState.Failed, Actual: "Disque plein", Detail: "0x80070070" });
        Assert.Contains(report.Results[1].Checks, c => c.Name == "Nom");
        Assert.Equal(2, _host.Calls.Count(c => c == "remove"));
    }

    [Fact]
    public async Task Cancelled_ErasesTheMachine_AndKeepsTheReport()
    {
        using var source = new CancellationTokenSource();
        _host.States = [Booting()];
        _host.OnRead = count =>
        {
            if (count == 3)
            {
                source.Cancel();
            }
        };
        var report = await RunAsync(Plan(Preset(TrialScenario.Normal, TrialScenario.Reinstall)), source.Token);
        Assert.Equal(("Essai arrêté avant la fin", TrialCheckState.Failed, 1), (report.Stopped, report.State, report.Results.Count));
        Assert.Equal("remove", _host.Calls[^1]);
        Assert.NotNull(new TrialStore(_files).Find(report.Id, Layout));
    }

    [Fact]
    public async Task KeptMachine_StaysAndIsNamed_AndAnUnreadyHostStartsNothing()
    {
        var preset = Preset();
        preset.Trial.KeepMachine = true;
        _host.States = [Over(), Over()];
        Assert.True(Assert.Single((await RunAsync(preset)).Results).Kept);
        Assert.Equal("keep", _host.Calls[^1]);

        _host.Reset([]);
        preset.Trial.Switch = "Absent";
        Assert.Contains("Commutateur absent", (await Assert.ThrowsAsync<TrialHostException>(() => RunAsync(preset))).Message, StringComparison.Ordinal);
        _host.Status = new TrialHostStatus { State = TrialHostState.NotEnabled };
        Assert.Contains("n'est pas activé", (await Assert.ThrowsAsync<TrialHostException>(() => RunAsync(preset))).Message, StringComparison.Ordinal);
        Assert.Empty(_host.Calls);
    }

    [Fact]
    public async Task IgnoredChecks_AreShown_WithoutCounting()
    {
        var preset = Preset();
        preset.Trial.IgnoredChecks = ["espace*"];
        _host.States = [Over(), Over()];
        _host.Free = 1L << 30;
        var report = await RunAsync(preset);
        Assert.Equal("Conforme", report.Verdict);
        Assert.Contains(report.Checks, c => c is { Name: "Espace libre", Ignored: true, State: TrialCheckState.Skipped });
    }

    internal static Preset Preset(params TrialScenario[] scenarios) => new()
    {
        Name = "Poste",
        Unattend = new UnattendOptions
        {
            Enabled = true,
            DiskLayout = DiskLayoutKind.UefiGptWithRecovery,
            ComputerNameMode = ComputerNameMode.Fixed,
            ComputerName = "PC-ESSAI",
            LocalAccounts = [new LocalAccount { Name = "admin", Password = SecretValue.FromPlain(Password) }],
        },
        Trial = new TrialOptions { Scenarios = [.. scenarios] },
    };

    private TrialPlan Plan(Preset preset, WimImageInfo? edition = null)
    {
        var image = _folder.FullName + "/image.iso";
        File.WriteAllText(image, "iso");
        return TrialPlanner.Create(new TrialRequest { Image = image, Preset = preset, Layout = Layout, Date = new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero).AddSeconds(_host.Runs++) }, new InMemoryPlanInputs().AddFile(image, 5L << 30).AddFile(_folder.FullName + "/kb.msu", 1).AddFile(_folder.FullName + "/fod.iso", 1).SetEditions(image, edition is null ? [] : [edition]));
    }

    private Task<TrialReport> RunAsync(Preset preset) => RunAsync(Plan(preset));

    private Task<TrialReport> RunAsync(TrialPlan plan, CancellationToken cancellationToken = default)
    {
        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues.Select(i => i.Message)));
        var time = new ManualTime();
        var runner = new TrialRunner(_host, _disk, _files, new TrialStore(_files))
        {
            Time = time,
            Delay = (span, token) =>
            {
                token.ThrowIfCancellationRequested();
                time.Advance(span);
                return Task.CompletedTask;
            },
        };
        return runner.RunAsync(plan, SecretResolver.Basic, null, _progress.Add, cancellationToken);
    }

    private static TrialMachineState Off() => new() { Running = false };

    private static TrialMachineState Booting() => new() { Running = true, Cpu = 0 };

    private static TrialMachineState Guest(Func<TrialGuestState, TrialGuestState> change) =>
        new() { Running = true, Heartbeat = true, Answer = TrialGuestAnswer.Ok, Guest = change(new TrialGuestState { Name = "PC-ESSAI", Uptime = 300 }) };

    private static TrialMachineState Over() => Guest(g => g with { PostSetup = true, PostSetupDone = true });
}

internal sealed class FakeDiskReader : ITrialDiskReader
{
    public int Unfinished { get; set; }

    public bool? Started { get; set; }

    public string Reason { get; private set; } = string.Empty;

    public Task<TrialDiskReading> ReadAsync(TrialPlan plan, string disk, string reason, IPlanInputs? inputs = null, IReadOnlyDictionary<string, string>? searched = null, CancellationToken cancellationToken = default)
    {
        Reason = reason;
        return Task.FromResult(new TrialDiskReading("Windows lu", [new TrialCheck("Image", "Lu", TrialCheckState.Right)]) { IsUnfinished = Unfinished-- > 0, HasStarted = Started });
    }
}
