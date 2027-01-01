using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.App.Services;
using Ntlike.App.Services.Finish;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Compose;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Tests.ViewModels.Finish;

/// <summary>Page « Appliquer » : construction interrompue, constructions terminées, rapports.</summary>
public class ApplyBuildsTests
{
    [Fact]
    public void Interrupted_build_is_offered_and_resumed_where_it_stopped() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await BuildAsync(host);
        Assert.False(page.HasInterrupted);
        Interrupt(host);

        await page.RefreshCommand.ExecuteAsync(null);

        Assert.True(page.HasInterrupted);
        Assert.StartsWith("Construction interrompue le ", page.InterruptedText, StringComparison.Ordinal);
        Assert.Empty(page.Builds);
        host.Runner.Commands.Clear();
        host.Dialogs.Messages.Clear();

        await page.ResumeBuildCommand.ExecuteAsync(null);

        Assert.True(page.Run?.Result?.Success, string.Join('\n', host.Dialogs.Messages) + page.Run?.Error);
        Assert.True(host.Dialogs.Messages.Count == 0, string.Join('\n', host.Dialogs.Messages));
        Assert.Equal(RunStepStatus.Skipped, page.Run!.Steps[0].Status);
        await WaitAsync(() => !page.HasInterrupted && page.Builds.Count == 1);
        Assert.Equal((PlanRunState.Succeeded, true), (page.Builds[0].State, page.Builds[0].Report is not null));
    });

    [Theory]
    [InlineData(BuildState.Failed)]
    [InlineData(BuildState.Cancelled)]
    public void A_build_that_failed_before_the_application_was_closed_can_be_resumed(BuildState state) => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await BuildAsync(host);
        await WaitAsync(() => page.Builds is [{ CanResume: false }]);
        Interrupt(host, state);
        await page.RefreshCommand.ExecuteAsync(null);

        // Rien n'est resté monté : ni bandeau, ni question avant une nouvelle construction.
        Assert.False(page.HasInterrupted);
        var row = Assert.Single(page.Builds);
        Assert.True(row.CanResume);
        host.Dialogs.Messages.Clear();

        await page.ResumeRowCommand.ExecuteAsync(row);

        Assert.True(page.Run?.Result?.Success, string.Join('\n', host.Dialogs.Messages) + page.Run?.Error);
        Assert.Empty(host.Dialogs.Messages);
        Assert.Equal(RunStepStatus.Skipped, page.Run!.Steps[0].Status);
        await WaitAsync(() => page.Builds is [{ State: PlanRunState.Succeeded, CanResume: false }]);
    });

    /// <summary>La construction d'une composition reprend par elle : refaite du preset seul, elle publierait une image sans mises à jour ni essai.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_stopped_composition_is_resumed_by_itself(bool kept) => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await BuildAsync(host);
        Interrupt(host, BuildState.Failed, "Parc");
        if (kept)
        {
            host.Host.Compositions.Add(new Composition { Name = "Parc", Languages = ["fr-FR"] });
        }

        await page.RefreshCommand.ExecuteAsync(null);
        var row = Assert.Single(page.Builds);
        Assert.True(row.CanResume);
        host.Dialogs.Messages.Clear();
        host.Runner.Commands.Clear();

        await page.ResumeRowCommand.ExecuteAsync(row);

        Assert.Equal(kept ? ["construire Parc"] : [], host.Host.Compositions.Requests);
        Assert.Empty(host.Runner.Commands);
        Assert.Equal(kept ? 0 : 1, host.Dialogs.Messages.Count(m => m.Message.Contains("« Parc »", StringComparison.Ordinal) && m.Message.Contains("Image à jour", StringComparison.Ordinal)));
    });

    /// <summary>
    /// Le journal d'une version d'avant ne nomme pas sa composition : celle qui attend cette construction la reprend. Une composition qui en
    /// attend une autre ne prend pas une construction ordinaire.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_journal_that_does_not_name_its_composition_goes_back_to_the_one_that_waits_for_it(bool waited) => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await BuildAsync(host);
        await WaitAsync(() => page.Builds is [{ CanResume: false }]);
        Interrupt(host, BuildState.Failed);
        var id = (string)JsonNode.Parse(host.Files.Files[host.Files.Files.Keys.Single(f => f.EndsWith(@"\journal.json", StringComparison.OrdinalIgnoreCase))])!["id"]!;
        host.Host.Compositions.Add(new Composition { Name = "Autre", Languages = ["fr-FR"] }, new CompositionState { Pending = new PendingComposition("20200101-000000", "e", "b", []) });
        host.Host.Compositions.Add(new Composition { Name = "Parc", Languages = ["fr-FR"] }, new CompositionState { Pending = waited ? new PendingComposition(id, "e", "b", []) : null });
        await page.RefreshCommand.ExecuteAsync(null);
        var row = Assert.Single(page.Builds);
        Assert.True(row.CanResume);
        host.Dialogs.Messages.Clear();
        host.Runner.Commands.Clear();

        await page.ResumeRowCommand.ExecuteAsync(row);

        Assert.Equal(waited ? ["construire Parc"] : [], host.Host.Compositions.Requests);
        Assert.Equal(waited, host.Runner.Commands.Count == 0);
        Assert.True(waited || page.Run?.Result?.Success == true, string.Join('\n', host.Dialogs.Messages) + page.Run?.Error);
    });

    [Fact]
    public void A_new_build_starts_without_a_question_after_a_failed_one() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await BuildAsync(host);
        Interrupt(host, BuildState.Failed);
        await page.RefreshCommand.ExecuteAsync(null);
        host.Dialogs.Messages.Clear();

        await page.ApplyCommand.ExecuteAsync(null);

        Assert.True(page.Run?.Result?.Success, page.Run?.Error);
        Assert.DoesNotContain(host.Dialogs.Messages, m => m.Message.Contains("L'abandonner", StringComparison.Ordinal));
        await WaitAsync(() => page.Builds.Count == 2);
        Assert.All(page.Builds, b => Assert.False(b.CanResume));
    });

    [Fact]
    public void Resume_says_what_changed_before_doing_it_again() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await BuildAsync(host);
        Interrupt(host);
        host.Session.Preset.Components.RemoveAppx.Add("Microsoft.ZuneMusic*");
        await page.RefreshCommand.ExecuteAsync(null);
        var runs = page.History.Count;
        host.Dialogs.Messages.Clear();
        host.Dialogs.ConfirmAnswer = false;

        await page.ResumeBuildCommand.ExecuteAsync(null);

        var (kind, _, message) = Assert.Single(host.Dialogs.Messages);
        Assert.Equal("confirm", kind);
        Assert.StartsWith("Reprendre à l'étape ", message, StringComparison.Ordinal);
        Assert.Contains("• ", message, StringComparison.Ordinal);
        Assert.Equal(runs, page.History.Count);
        Assert.True(page.HasInterrupted);
    });

    [Fact]
    public void A_new_build_abandons_the_interrupted_one_after_a_question() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await BuildAsync(host);
        Interrupt(host);
        host.Dialogs.Messages.Clear();
        host.Dialogs.ConfirmAnswer = false;
        var run = page.Run;

        await page.ApplyCommand.ExecuteAsync(null);

        Assert.Same(run, page.Run);
        Assert.Contains("Construction interrompue le", Assert.Single(host.Dialogs.Messages).Message, StringComparison.Ordinal);

        host.Dialogs.ConfirmAnswer = true;
        await page.ApplyCommand.ExecuteAsync(null);

        Assert.True(page.Run!.Result!.Success);
        await WaitAsync(() => page.Builds.Count == 2);
        Assert.Equal([BuildState.Succeeded, BuildState.Abandoned], page.Builds.Select(b => b.Journal!.State));
    });

    /// <summary>Deux relectures se croisent : la plus ancienne, qui finit la dernière, ne remet pas l'état qu'elle avait lu.</summary>
    [Fact]
    public void An_older_reading_that_ends_last_does_not_bring_its_state_back() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await BuildAsync(host);
        await WaitAsync(() => page.Builds is [{ Journal: not null, CanResume: false }]);

        // La première relecture a lu les constructions ; elle est retenue pendant qu'elle lit les essais.
        using var reached = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var held = 0;
        host.Files.OnEnumerate = (folder, pattern) =>
        {
            if (pattern == BuildReportWriter.JsonName && folder.EndsWith(@"\Essais", StringComparison.OrdinalIgnoreCase) && Interlocked.Exchange(ref held, 1) == 0)
            {
                reached.Set();
                release.Wait(TimeSpan.FromSeconds(30));
            }
        };
        var older = page.OnActivatedAsync();
        Assert.True(await Task.Run(() => reached.Wait(TimeSpan.FromSeconds(30))));
        await WaitAsync(() => !page.IsChecking);

        // Entre-temps la construction a échoué ; une seconde relecture le montre.
        Interrupt(host, BuildState.Failed);
        await page.RefreshCommand.ExecuteAsync(null);
        Assert.True(Assert.Single(page.Builds).CanResume);

        release.Set();
        await older;
        Assert.True(Assert.Single(page.Builds).CanResume);
    });

    [Fact]
    public void Abandon_unmounts_and_leaves_the_build_in_the_list() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await BuildAsync(host);
        Interrupt(host);
        await page.RefreshCommand.ExecuteAsync(null);

        await page.AbandonBuildCommand.ExecuteAsync(null);

        Assert.False(page.HasInterrupted);
        Assert.Equal("Abandonnée", Assert.Single(page.Builds).StateText);
        Assert.DoesNotContain(host.Dialogs.Messages, m => m.Kind == "error");
    });

    [Fact]
    public void Result_shows_figures_and_opens_its_report() => UiThread.Run(async () =>
    {
        using var host = Ready();
        host.Dism.Appx.Add(new AppxPackageInfo { DisplayName = "Microsoft.BingNews", PackageName = "Microsoft.BingNews_1_x64" });
        var page = await BuildAsync(host);

        await WaitAsync(() => page.ResultFigures is not null && page.Builds.Count == 1);
        // L'application, demandée au retrait, est toujours là : DISM n'est ici qu'une doublure.
        Assert.Contains("1 revenu", page.ResultFigures, StringComparison.Ordinal);
        page.OpenReportCommand.Execute(page.Run!.Result!.ReportFile);
        Assert.EndsWith(".html", Assert.Single(host.Shell.Opened), StringComparison.Ordinal);

        // Une simulation n'a ni journal ni rapport, mais reste dans la liste de la session.
        await page.SimulateCommand.ExecuteAsync(null);
        await WaitAsync(() => page.Builds.Count == 2);
        Assert.Null(page.ResultFigures);
        Assert.Null(page.Builds.Single(b => b.Journal is null).Report);

        await page.DeleteBuildCommand.ExecuteAsync(page.Builds.Single(b => b.Journal is not null));
        Assert.Null(Assert.Single(page.Builds).Journal);
        Assert.DoesNotContain(host.Files.Files.Keys, f => f.Contains(@"\Constructions\", StringComparison.Ordinal));
    });

    [Fact]
    public void Starting_at_a_step_keeps_the_journal_of_the_build() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var plan = (await BuildAsync(host)).Run!.Plan;
        var service = host.Get<BuildService>();
        var before = service.Journals.Read(plan.Layout.Root, plan.Identity!.Id)!;

        var result = await service.ExecuteAsync(plan, new ExecutionOptions { StartAtStepId = plan.Steps[^1].Id });

        Assert.True(result.Success, result.Error);
        var after = service.Journals.Read(plan.Layout.Root, plan.Identity.Id)!;
        Assert.Equal(before.Steps.Select(s => (s.State, s.Report.Count)), after.Steps.Select(s => (s.State, s.Report.Count)));
        Assert.Single(after.Resumed);
    });

    /// <summary>La source a été remplacée depuis : continuer quand même, ou revenir à la première étape qui l'a lue.</summary>
    [Fact]
    public void Starting_at_a_chosen_step_says_that_the_source_was_replaced() => UiThread.Run(async () =>
    {
        const string source = @"D:\ISO\Win11.iso";
        using var host = Ready();
        host.Files.Stamps[source] = new FileStamp(10, DateTimeOffset.UnixEpoch);
        var page = await BuildAsync(host);
        var run = page.Run!;
        host.Files.Stamps[source] = new FileStamp(12, DateTimeOffset.UnixEpoch.AddDays(1));
        var export = run.Steps.First(s => s.Step.Phase == PlanPhase.Export);
        page.SelectedRunStep = export;
        host.Runner.Commands.Clear();
        host.Dialogs.Messages.Clear();
        host.Dialogs.ConfirmAnswer = false;

        await page.ResumeCommand.ExecuteAsync(null);

        var (kind, _, message) = Assert.Single(host.Dialogs.Messages);
        Assert.Equal("confirm", kind);
        Assert.StartsWith($"Reprendre à l'étape {export.Number} sur {run.Steps.Count} : ", message, StringComparison.Ordinal);
        Assert.Contains($"La source a changé : {source}", message, StringComparison.Ordinal);
        Assert.Same(run, page.Run);
        Assert.Empty(host.Runner.Commands);
        Assert.NotSame(export, page.SelectedRunStep);
        Assert.Contains($"Déjà lu à l'étape {page.SelectedRunStep!.Number} : ", message, StringComparison.Ordinal);

        // Oui : la construction continue, et son journal garde le fichier qui a servi.
        page.SelectedRunStep = export;
        host.Dialogs.ConfirmAnswer = true;
        await page.ResumeCommand.ExecuteAsync(null);
        Assert.True(page.Run!.Result!.Success, page.Run.Error);
        Assert.Equal(10, Source().Bytes);

        // Refaite depuis la première étape qui l'a lue : aucune question.
        host.Dialogs.Messages.Clear();
        page.SelectedRunStep = page.Run.Steps.First(s => message.Contains($"Déjà lu à l'étape {s.Number} : ", StringComparison.Ordinal));
        await page.ResumeCommand.ExecuteAsync(null);
        Assert.Empty(host.Dialogs.Messages);
        Assert.Equal(12, Source().Bytes);

        JournalFile Source() => host.Get<BuildService>().Journals.Read(run.Plan.Layout.Root, run.Plan.Identity!.Id)!.Sources.Single();
    });

    [Fact]
    public void Build_options_are_written_in_the_preset() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = host.Get<ApplyViewModel>();
        await page.OnActivatedAsync();
        Assert.Equal((true, true, true, ResumePointKind.None), (page.WritesReport, page.TakesInventory, page.SignsImage, page.ResumePoint));
        Assert.False(host.Session.IsDirty);

        (page.WritesReport, page.TakesInventory, page.SignsImage, page.ResumePoint) = (false, false, false, ResumePointKind.Copy);

        var build = host.Session.Preset.Build;
        Assert.Equal((false, false, false, ResumePointKind.Copy), (build.Report, build.Inventory, build.ImageIdentity, build.ResumePoint));
        Assert.True(host.Session.IsDirty);

        host.Session.LoadPreset(new Preset { Name = "Autre" }, null);
        Assert.Equal((true, ResumePointKind.None), (page.WritesReport, page.ResumePoint));
    });

    [Fact]
    public void Figures_count_what_the_report_says()
    {
        var report = new BuildReport
        {
            Id = "x",
            Images = [new ReportImage("Windows 11 Pro") { BytesBefore = 16L << 30, BytesAfter = 12L << 30 }],
            Sections =
            [
                new ReportSection("components", "Composants", [new("components", ReportStatus.Removed, "A"), new("components", ReportStatus.Removed, "B"), new("components", ReportStatus.Returned, "C")]),
                new ReportSection("drivers", "Pilotes", [new("drivers", ReportStatus.Added, "D")]),
            ],
        };

        var text = ApplyViewModel.Figures(report);

        Assert.Contains("16 Go → 12 Go", text, StringComparison.Ordinal);
        Assert.EndsWith("2 retirés, 1 ajouté, 1 revenu", text, StringComparison.Ordinal);
        Assert.Null(ApplyViewModel.Figures(new BuildReport { Id = "vide" }));
    }

    private static FinishHost Ready()
    {
        var host = new FinishHost();
        var preset = new Preset { Name = "Poste standard" };
        preset.Components.RemoveAppx.Add("Microsoft.BingNews*");
        host.Session.LoadPreset(preset, null);
        host.OpenSource(@"D:\ISO\Win11.iso", 2);
        return host;
    }

    private static async Task<ApplyViewModel> BuildAsync(FinishHost host)
    {
        var page = host.Get<ApplyViewModel>();
        await page.OnActivatedAsync();
        await page.ApplyCommand.ExecuteAsync(null);
        Assert.True(page.Run?.Result?.Success, string.Join('\n', host.Dialogs.Messages) + page.Run?.Error);
        return page;
    }

    /// <summary>Rend au journal l'état que laisse un programme tué avant de monter l'image.</summary>
    private static void Interrupt(FinishHost host, BuildState state = BuildState.Running, string? composition = null)
    {
        var path = host.Files.Files.Keys.Single(f => f.EndsWith(@"\journal.json", StringComparison.OrdinalIgnoreCase));
        var journal = JsonNode.Parse(host.Files.Files[path])!;
        journal["composition"] = composition;
        journal["state"] = JsonNamingPolicy.CamelCase.ConvertName(state.ToString());
        journal["processId"] = int.MaxValue;
        foreach (var step in journal["steps"]!.AsArray().SkipWhile(s => !((string)s!["id"]!).Contains(":mount:", StringComparison.Ordinal)))
        {
            step!["state"] = "pending";
        }

        // Copiée par une étape finie.
        var image = WinPath.Combine(new WorkspaceLayout((string)journal["workspace"]!).MediaDirectory, "sources", "install.wim");
        host.Files.AddFile(image, "x");
        host.Dism.Images[image] = [new WimImageInfo { Index = 2, Name = "Windows 11 Professionnel" }];

        host.Files.Files[path] = journal.ToJsonString();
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
