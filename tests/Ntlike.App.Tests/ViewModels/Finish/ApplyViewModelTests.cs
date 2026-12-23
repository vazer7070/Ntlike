using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.Tests.ViewModels.Source;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Finish;

/// <summary>Page « Appliquer » avec les vrais planificateurs et le vrai moteur ; seuls les processus et les fichiers sont simulés.</summary>
public class ApplyViewModelTests
{
    private const string Secret = "Azerty-1234!";

    [Fact]
    public void Page_HasItsPlaceInTheNavigation()
    {
        using var host = new FinishHost();
        var page = host.Get<ApplyViewModel>();

        Assert.Equal(("Appliquer", NavGroup.Finish, 40), (page.Title, page.Group, page.Order));
        Assert.Equal(ApplyViewModel.CheckTab, page.SelectedTab);
        Assert.False(host.Session.IsDirty);
    }

    // ------------------------------------------------------------------------------------------------------ Vérification

    [Fact]
    public void WithoutSource_ThePresetIsStillValidated() => UiThread.Run(async () =>
    {
        using var host = new FinishHost();
        host.Session.Preset.Services.Changes.Add(new ServiceChange { Name = " " });
        var page = await OpenAsync(host);

        Assert.Equal((ApplyReadiness.Incomplete, "Aucune source"), (page.Readiness, page.Headline));
        var source = page.PreconditionRows[0];
        Assert.Equal((PreconditionStatus.Missing, "Ouvrir Source"), (source.Status, source.ActionText));
        Assert.Contains(page.IssueGroups, g => g.Severity == IssueSeverity.Error && g.Issues.Any(i => i.Page == IssuePages.Services));
        Assert.False(page.HasPlan);
        Assert.False(page.ApplyCommand.CanExecute(null));
        Assert.False(page.SimulateCommand.CanExecute(null));
        Assert.False(page.ExportScriptCommand.CanExecute(null));
        Assert.False(page.SavePlanCommand.CanExecute(null));

        var opened = host.Capture<NavigateToPageNamedRequest>();
        await page.ResolvePreconditionCommand.ExecuteAsync(source);
        Assert.Equal("SourceViewModel", Assert.Single(opened).PageTypeName);
    });

    [Fact]
    public void ReadyPlan_IsDescribedStepByStep() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await OpenAsync(host);

        Assert.NotNull(page.Plan);
        Assert.True(BuildService.IsPreview(page.Plan));
        Assert.Equal(page.IssueGroups.Any(g => g.Severity == IssueSeverity.Warning) ? ApplyReadiness.Attention : ApplyReadiness.Ready, page.Readiness);
        Assert.StartsWith($"{page.Plan.Steps.Count} étapes, dont ", page.HeadlineDetails, StringComparison.Ordinal);
        Assert.True(page.ApplyCommand.CanExecute(null));
        Assert.True(page.SimulateCommand.CanExecute(null));

        Assert.Equal(page.Plan.Steps.Count + 1, page.PlanRows.Count);
        Assert.Same(page.PlanRows[0], page.SelectedPlanRow);
        Assert.Equal(BuildService.Render(page.Plan, includeCommands: false), page.PlanText);

        var apps = page.PlanRows.Single(r => r.Title.StartsWith("Suppression des applications", StringComparison.Ordinal));
        page.SelectedPlanRow = apps;
        Assert.StartsWith($"{apps.Number}. {apps.Title}", page.PlanText, StringComparison.Ordinal);
        Assert.DoesNotContain($"\n{apps.Number + 1}. ", page.PlanText, StringComparison.Ordinal);

        // Avec les commandes : même étape, texte plus long.
        var brief = page.PlanText;
        page.ShowCommands = true;
        await WaitAsync(() => page.PlanText != brief);
        Assert.Equal(apps.Number, page.SelectedPlanRow!.Number);
        Assert.True(page.PlanText.Length > brief.Length);

        page.CopyPlanTextCommand.Execute(null);
        Assert.Equal(page.PlanText, host.Host.Clipboard.Text);
    });

    [Fact]
    public void Issues_AreGroupedBySeverity_AndOpenTheirPage() => UiThread.Run(async () =>
    {
        using var host = Ready();
        host.Session.Preset.Output.Compression = CompressionKind.Recovery;
        host.Session.Preset.Output.SplitImage = true;
        var page = await OpenAsync(host);

        Assert.Equal(ApplyReadiness.Blocked, page.Readiness);
        Assert.Contains("erreur", page.Headline, StringComparison.Ordinal);
        Assert.True(page.HasProblems);
        Assert.Equal(page.IssueGroups.OrderByDescending(g => g.Severity), page.IssueGroups);
        var errors = page.IssueGroups[0];
        Assert.Equal((IssueSeverity.Error, true), (errors.Severity, errors.IsExpanded));
        Assert.All(page.IssueGroups.Where(g => g.Severity == IssueSeverity.Info), g => Assert.False(g.IsExpanded));

        // Un plan avec des erreurs reste simulable, exécutable et exportable.
        Assert.True(page.ApplyCommand.CanExecute(null));
        Assert.True(page.SimulateCommand.CanExecute(null));
        Assert.True(page.HasPlan);
        Assert.True(page.ExportScriptCommand.CanExecute(null));

        var issue = errors.Issues.First(i => i.Page == IssuePages.Output);
        Assert.StartsWith("NTL-", issue.Code, StringComparison.Ordinal);
        Assert.Equal("Ouvrir Sortie", issue.PageAction);
        var opened = host.Capture<NavigateToPageNamedRequest>();
        page.GoToCommand.Execute(issue.Page!.PageTypeName);
        Assert.Equal("OutputViewModel", Assert.Single(opened).PageTypeName);

        // Corriger puis revenir : la vérification est refaite.
        page.OnDeactivated();
        host.Session.Preset.Output.SplitImage = false;
        await page.OnActivatedAsync();
        Assert.True(page.ApplyCommand.CanExecute(null));
    });

    [Theory]
    [InlineData(true, false, "administrateur")]
    [InlineData(false, false, "Windows")]
    public void MissingPrecondition_AllowsTheSimulationOnly(bool isWindows, bool isElevated, string reason) => UiThread.Run(async () =>
    {
        using var host = Ready();
        host.Environment.IsWindows = isWindows;
        host.Environment.IsElevated = isElevated;
        var page = await OpenAsync(host);

        Assert.Equal(ApplyReadiness.Incomplete, page.Readiness);
        Assert.Equal("Exécution impossible", page.Headline);
        Assert.Contains(reason, Assert.Single(page.PreconditionIssues).Text, StringComparison.Ordinal);
        Assert.False(page.ApplyCommand.CanExecute(null));
        Assert.True(page.SimulateCommand.CanExecute(null));
    });

    [Fact]
    public void HostChangedSinceTheCheck_IsNoticedBeforeRunning() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await OpenAsync(host);
        host.Environment.IsElevated = false;

        await page.ApplyCommand.ExecuteAsync(null);

        Assert.Null(page.Run);
        Assert.Contains(host.Dialogs.Messages, m => m.Kind == "warning" && m.Message.Contains("administrateur", StringComparison.Ordinal));
        Assert.False(page.ApplyCommand.CanExecute(null));
    });

    [Fact]
    public void AFileThatDisappears_AsksBeforeRunning() => UiThread.Run(async () =>
    {
        var inputs = new SwitchInputs();
        using var host = Ready(services => services.AddSingleton<IPlanInputs>(inputs));
        var page = await OpenAsync(host);
        inputs.AreFilesPresent = false;
        host.Dialogs.ConfirmAnswer = false;

        await page.ApplyCommand.ExecuteAsync(null);

        Assert.Null(page.Run);
        var question = Assert.Single(host.Dialogs.Messages);
        Assert.Equal("confirm", question.Kind);
        Assert.StartsWith("Appliquer « Poste standard » malgré ", question.Message, StringComparison.Ordinal);
        Assert.Contains("introuvable", question.Message, StringComparison.Ordinal);
        Assert.Equal((ApplyReadiness.Blocked, ApplyViewModel.CheckTab), (page.Readiness, page.SelectedTab));
    });

    [Fact]
    public void APlanWithErrors_RunsAfterOneConfirmation() => UiThread.Run(async () =>
    {
        using var host = Ready();
        host.Session.Preset.Output.Compression = CompressionKind.Recovery;
        host.Session.Preset.Output.SplitImage = true;
        var page = await OpenAsync(host);
        Assert.Equal(ApplyReadiness.Blocked, page.Readiness);

        await page.SimulateCommand.ExecuteAsync(null);
        Assert.Empty(host.Dialogs.Messages);
        Assert.True(page.Run!.State is PlanRunState.Succeeded or PlanRunState.SucceededWithWarnings, page.Run.Error);

        await WaitAsync(() => page.ApplyCommand.CanExecute(null));
        await page.ApplyCommand.ExecuteAsync(null);

        Assert.Equal("confirm", Assert.Single(host.Dialogs.Messages).Kind);
        Assert.True(page.Run!.Options.AllowPlanWithErrors);
        Assert.Contains(host.Runner.Commands, c => c.Contains("/Mount-Image", StringComparison.Ordinal));
    });

    [Fact]
    public void MissingRights_OfferToRestart() => UiThread.Run(async () =>
    {
        var tools = new FakeToolStatusProvider();
        using var host = Ready(services => services.AddSingleton<IToolStatusProvider>(tools));
        host.Environment.IsElevated = false;
        host.Session.IsDirty = false;
        var page = await OpenAsync(host);
        var row = Assert.Single(page.PreconditionIssues);
        Assert.Equal("Relancer en administrateur", row.ActionText);

        await page.ResolvePreconditionCommand.ExecuteAsync(row);

        Assert.Equal(1, tools.Restarts);
    });

    [Fact]
    public void IssueDetail_IsKeptForTheTooltip() => UiThread.Run(async () =>
    {
        using var host = Ready();
        host.Session.Preset.Output.SplitImage = true;
        host.Session.Preset.Output.Compression = CompressionKind.Recovery;
        var page = await OpenAsync(host);

        var expected = page.Plan!.Issues.Select(i => (i.Code, i.Detail)).ToHashSet();
        Assert.All(page.IssueGroups.SelectMany(g => g.Issues), i => Assert.Contains((i.Code, i.Detail), expected));
    });

    [Fact]
    public void PresetReplaced_RefreshesTheVisiblePage_AndForgetsTheOldPlanOtherwise() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await OpenAsync(host);
        Assert.Contains(page.Summary, l => l.Page == IssuePages.Components);

        host.Session.LoadPreset(new Preset { Name = "Autre" }, null);
        await WaitAsync(() => !page.IsChecking && page.Plan is { PresetName: "Autre" });
        Assert.DoesNotContain(page.Summary, l => l.Page == IssuePages.Components);

        page.OnDeactivated();
        host.Session.LoadPreset(new Preset { Name = "Encore un autre" }, null);
        Assert.Null(page.Plan);
        Assert.Empty(page.PlanRows);
        Assert.False(page.ApplyCommand.CanExecute(null));
    });

    [Fact]
    public void LeavingThePage_StopsTheCheck() => UiThread.Run(async () =>
    {
        var inputs = new SwitchInputs { Gate = new ManualResetEventSlim() };
        using var host = Ready(services => services.AddSingleton<IPlanInputs>(inputs));
        var page = host.Get<ApplyViewModel>();
        var check = page.OnActivatedAsync();
        Assert.True(page.IsChecking);
        Assert.Equal("Vérification…", page.Headline);
        Assert.False(page.ApplyCommand.CanExecute(null));

        page.OnDeactivated();
        inputs.Gate.Set();
        await check;

        Assert.False(page.IsChecking);
        Assert.Null(page.Plan);
        Assert.Empty(host.Dialogs.Messages);
    });

    [Fact]
    public void ANewerCheck_ReplacesTheOneInProgress() => UiThread.Run(async () =>
    {
        var inputs = new SwitchInputs { Gate = new ManualResetEventSlim() };
        using var host = Ready(services => services.AddSingleton<IPlanInputs>(inputs));
        var page = host.Get<ApplyViewModel>();
        var first = page.OnActivatedAsync();
        host.Session.Preset.Name = "Plus récent";
        var second = page.RefreshCommand.ExecuteAsync(null);
        inputs.Gate.Set();
        await Task.WhenAll(first, second);

        Assert.False(page.IsChecking);
        Assert.Equal("Plus récent", page.Plan?.PresetName);
    });

    [Fact]
    public void PlanThatCannotBeBuilt_ShowsTheReason() => UiThread.Run(async () =>
    {
        var inputs = new SwitchInputs();
        using var host = Ready(services => services.AddSingleton<IPlanInputs>(inputs));
        inputs.Failure = new IOException("Le partage réseau ne répond pas.");
        var page = await OpenAsync(host);

        Assert.Equal((ApplyReadiness.Blocked, "Le plan n'a pas pu être construit"), (page.Readiness, page.Headline));
        Assert.Contains("partage réseau", page.HeadlineDetails, StringComparison.Ordinal);
        Assert.False(page.SimulateCommand.CanExecute(null));
        Assert.Single(host.Get<ActivityLog>().Entries, e => e.Level == LogLevel.Error);

        inputs.Failure = null;
        await page.RefreshCommand.ExecuteAsync(null);
        Assert.True(page.SimulateCommand.CanExecute(null));
    });

    // --------------------------------------------------------------------------------------------------------- Exécution

    [Fact]
    public void Simulation_ChangesNothing() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await OpenAsync(host);

        await page.SimulateCommand.ExecuteAsync(null);

        Assert.Empty(host.Runner.Commands);
        Assert.Empty(host.Files.Files);
        Assert.Empty(host.Dialogs.Messages);
        Assert.Equal(ApplyViewModel.RunTab, page.SelectedTab);
        Assert.Equal((true, PlanRunState.Succeeded, null), (page.Run!.IsSimulation, page.Run.State, page.Run.LogFile));
        Assert.True(page.HasResult);
        Assert.Null(page.ResultWarning);
        Assert.Empty(page.Artifacts);
        Assert.Null(page.ResumeText);
        Assert.Single(page.History);

        // La vérification est refaite après chaque exécution.
        await WaitAsync(() => page.ApplyCommand.CanExecute(null));
    });

    [Fact]
    public void Apply_RunsThePlanWithoutQuestion_WhenNothingIsLost() => UiThread.Run(async () =>
    {
        using var host = Ready();
        host.Session.Preset.Output.CreateIso = true;
        var page = await OpenAsync(host);
        host.Files.AddFile(host.Workspace + @"\Media\sources\install.wim");

        await page.ApplyCommand.ExecuteAsync(null);

        Assert.Empty(host.Dialogs.Messages);
        var run = page.Run!;
        Assert.True(run.State is PlanRunState.Succeeded or PlanRunState.SucceededWithWarnings, run.Error);
        Assert.False(BuildService.IsPreview(run.Plan));
        Assert.Contains(host.Runner.Commands, c => c.Contains("/Mount-Image", StringComparison.Ordinal));
        Assert.StartsWith(new WorkspaceLayout(host.Workspace).LogDirectory, run.LogFile, StringComparison.Ordinal);
        Assert.Equal(ApplyViewModel.RunTab, page.SelectedTab);
        Assert.False(host.Get<BusyService>().IsBusy);

        // Fichiers produits : l'ISO n'existe pas, le moteur est simulé.
        Assert.Equal([("Image d'installation", true), ("ISO", false)], page.Artifacts.Select(a => (a.Label, a.Exists)));
        Assert.Equal("ISO introuvable", page.Artifacts[1].StatusText);
        page.ShowArtifactCommand.Execute(page.Artifacts[0]);
        page.OpenLogCommand.Execute(run.LogFile);
        page.OpenOutputDirectoryCommand.Execute(null);
        Assert.Equal([@"fichier " + page.Artifacts[0].Path, "ouvrir " + run.LogFile], host.Shell.Opened.Take(2));
        page.CopyOutputCommand.Execute(null);
        Assert.Contains("Étape 1/", host.Host.Clipboard.Text, StringComparison.Ordinal);
    });

    [Fact]
    public void Apply_AsksBeforeReplacingAFile() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var output = host.Session.Preset.Output;
        output.CreateIso = true;
        output.VirtualDisk.Enabled = true;
        output.VirtualDisk.Path = "essai";
        var page = await OpenAsync(host);
        host.Files.AddFile(host.Workspace + @"\Output\Poste standard.iso");
        host.Files.AddFile(host.Workspace + @"\Output\essai.vhdx");
        host.Dialogs.ConfirmAnswer = false;

        await page.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(
            "Appliquer « Poste standard » ?\n« Poste standard.iso » sera remplacé.\n« essai.vhdx » sera remplacé.",
            Assert.Single(host.Dialogs.Messages).Message);
        Assert.Null(page.Run);
        Assert.Empty(host.Runner.Commands);
        Assert.True(page.ApplyCommand.CanExecute(null));
    });

    [Fact]
    public void Failure_OffersToResumeTheSamePlan() => UiThread.Run(async () =>
    {
        using var host = Ready();
        host.Runner.Answer("/Mount-Image", 5, "Error: 5", "Access is denied.");
        var page = await OpenAsync(host);
        await page.ApplyCommand.ExecuteAsync(null);

        var failed = page.Run!;
        Assert.Equal(PlanRunState.Failed, failed.State);
        Assert.NotNull(failed.Error);
        Assert.Equal(failed.CurrentStep, failed.ResumeStep);
        Assert.Equal($"Reprendre à l'étape {failed.ResumeStep!.Number}", page.ResumeText);
        Assert.Empty(page.Artifacts);

        host.Runner.ClearAnswers();
        host.Runner.Commands.Clear();
        host.Dialogs.Messages.Clear();
        await page.ResumeCommand.ExecuteAsync(null);

        Assert.Empty(host.Dialogs.Messages);
        Assert.NotSame(failed, page.Run);
        Assert.Same(failed.Plan, page.Run!.Plan);
        Assert.Equal(RunStepStatus.Skipped, page.Run.Steps[0].Status);
        Assert.Contains("/Mount-Image", host.Runner.Commands.First(c => c.Contains("-Image", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.True(page.Run.State is PlanRunState.Succeeded or PlanRunState.SucceededWithWarnings, page.Run.Error);
        Assert.False(page.ResumeCommand.CanExecute(null));
        Assert.NotEmpty(page.Artifacts);
        Assert.Equal(2, page.History.Count);
    });

    [Fact]
    public void Resume_StartsAtTheChosenStep() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await OpenAsync(host);
        await page.ApplyCommand.ExecuteAsync(null);
        var run = page.Run!;
        Assert.Null(page.ResumeText);

        // Étape faite dans l'image montée : il faut repartir du montage.
        var mount = run.Steps.First(s => s.Step.OpensScope is not null);
        page.SelectedRunStep = run.Steps[mount.Number];
        Assert.Equal($"Reprendre à l'étape {mount.Number}", page.ResumeText);

        var export = run.Steps.First(s => s.Step.Phase == PlanPhase.Export);
        page.SelectedRunStep = export;
        Assert.Equal($"Reprendre à l'étape {export.Number}", page.ResumeText);
        host.Runner.Commands.Clear();
        await page.ResumeCommand.ExecuteAsync(null);

        Assert.All(page.Run!.Steps.Take(export.Number - 1), s => Assert.Equal(RunStepStatus.Skipped, s.Status));
        Assert.DoesNotContain(host.Runner.Commands, c => c.Contains("/Mount-Image", StringComparison.Ordinal));
        Assert.Contains(host.Runner.Commands, c => c.Contains("/Export-Image", StringComparison.Ordinal));
    });

    [Fact]
    public void ContinueOnError_RunsTheOtherSteps() => UiThread.Run(async () =>
    {
        using var host = Ready();
        host.Runner.Answer("/Remove-ProvisionedAppxPackage", 5);
        host.Runner.Answer("/Cleanup-Mountpoints", 0);
        host.Session.Preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes" });
        host.Runner.Answer("/Add-Driver", 1726);
        var page = await OpenAsync(host);
        page.ContinueOnError = true;

        await page.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(PlanRunState.CompletedWithErrors, page.Run!.State);
        Assert.Contains("en échec", page.ResultText, StringComparison.Ordinal);
        Assert.NotEmpty(page.Artifacts);
    });

    [Fact]
    public void Cancel_IsConfirmed() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var mount = host.Runner.Hold("/Mount-Image");
        var export = host.Runner.Hold("/Export-Image");
        var page = await OpenAsync(host);
        Assert.False(page.CancelRunCommand.CanExecute(null));

        var run = page.ApplyCommand.ExecuteAsync(null);
        await mount.Reached;
        Assert.True(page.IsRunning);
        Assert.False(page.ApplyCommand.CanExecute(null));
        Assert.False(page.SimulateCommand.CanExecute(null));
        Assert.False(page.ExportScriptCommand.CanExecute(null));

        mount.Release();
        await export.Reached;
        await WaitAsync(() => page.CancelRunCommand.CanExecute(null));
        host.Dialogs.ConfirmAnswer = false;
        page.CancelRunCommand.Execute(null);
        Assert.False(page.Run!.IsCancelling);

        host.Dialogs.ConfirmAnswer = true;
        page.CancelRunCommand.Execute(null);
        await run;

        Assert.True(export.WasKilled);
        Assert.Equal(PlanRunState.Cancelled, page.Run.State);
        Assert.True(page.ResumeCommand.CanExecute(null));
        Assert.False(page.CancelRunCommand.CanExecute(null));
    });

    [Fact]
    public void Run_SurvivesLeavingThePage_AndGuardsTheClosing() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var export = host.Runner.Hold("/Export-Image");
        var page = await OpenAsync(host);
        var run = page.ApplyCommand.ExecuteAsync(null);
        await export.Reached;
        await WaitAsync(() => page.Run!.CanCancel);
        page.OnDeactivated();

        host.Dialogs.ConfirmAnswer = false;
        Assert.False(host.Get<AppLifetime>().CanClose());
        Assert.True(page.IsRunning);

        export.Release();
        await run;
        Assert.True(page.HasResult);
        Assert.True(host.Get<AppLifetime>().CanClose());
        await page.OnActivatedAsync();
        Assert.True(page.ApplyCommand.CanExecute(null));
    });

    [Fact]
    public void RunStartedFromAnotherPage_IsShown() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await OpenAsync(host);
        var iso = host.Workspace + @"\Output\support.iso";
        host.Files.AddFile(iso);

        await host.Get<PlanRunService>().RunAsync(SamplePlans.Edition(host.Workspace), new PlanRunOptions { Artifacts = [new RunArtifact("ISO", iso)] });

        Assert.Equal(ApplyViewModel.RunTab, page.SelectedTab);
        Assert.Equal((iso, true), (page.Artifacts[0].Path, page.Artifacts[0].Exists));
    });

    // ------------------------------------------------------------------------------------------------ Mots de passe saisis

    [Fact]
    public void PromptedSecret_IsAskedAtLaunchOnly_AndNeverShown() => UiThread.Run(async () =>
    {
        using var host = Ready();
        AddAccount(host, SecretStorage.Prompt);
        var page = await OpenAsync(host);
        Assert.NotNull(page.Plan);
        Assert.False(page.HasPromptedSecrets);

        // Saisie annulée : rien n'est lancé, et ce n'est pas une erreur.
        await page.ApplyCommand.ExecuteAsync(null);
        Assert.Null(page.Run);
        Assert.Empty(host.Dialogs.Messages);
        Assert.Contains(host.Get<ActivityLog>().Entries, e => e.Level == LogLevel.Info && e.Message.Contains("Saisie annulée", StringComparison.Ordinal));

        host.Dialogs.SecretAnswers.Enqueue(Secret);
        await page.ApplyCommand.ExecuteAsync(null);
        Assert.True(page.Run!.State is PlanRunState.Succeeded or PlanRunState.SucceededWithWarnings, page.Run.Error);
        Assert.True(page.HasPromptedSecrets);
        Assert.DoesNotContain(page.Run.Output, l => l.Text.Contains(Secret, StringComparison.Ordinal));
        Assert.DoesNotContain(Secret, File.ReadAllText(page.Run.LogFile!), StringComparison.Ordinal);
        Assert.DoesNotContain(host.Get<ActivityLog>().Entries, e => e.Message.Contains(Secret, StringComparison.Ordinal));

        page.ForgetPromptedSecretsCommand.Execute(null);
        Assert.False(page.HasPromptedSecrets);
        await page.ApplyCommand.ExecuteAsync(null);
        Assert.Single(page.History);
    });

    // ----------------------------------------------------------------------------------------------------- Images montées

    [Fact]
    public void MountedImage_IsUnmountedFromTheChecks() => UiThread.Run(async () =>
    {
        using var host = Ready();
        Mount(host, host.Workspace + @"\Mount\Install", readOnly: false);
        var page = await OpenAsync(host);
        var row = page.PreconditionRows.Single(r => r.Title == "Image montée");
        Assert.Equal((PreconditionStatus.Missing, "Démonter"), (row.Status, row.ActionText));
        Assert.True(page.ApplyCommand.CanExecute(null));

        // Montée en écriture : les modifications seraient perdues, il faut l'accord de l'utilisateur.
        host.Dialogs.ConfirmAnswer = false;
        await page.ApplyCommand.ExecuteAsync(null);
        Assert.Null(page.Run);
        await page.ResolvePreconditionCommand.ExecuteAsync(row);
        Assert.NotNull(host.Session.Mounted);

        host.Dialogs.ConfirmAnswer = true;
        await page.ResolvePreconditionCommand.ExecuteAsync(row);
        Assert.Contains($@"Unmount {host.Workspace}\Mount\Install commit=False", host.Dism.Calls);
        Assert.Null(host.Session.Mounted);
        Assert.DoesNotContain(page.PreconditionRows, r => r.Title == "Image montée");
        Assert.True(page.ApplyCommand.CanExecute(null));
    });

    [Fact]
    public void ReadOnlyImage_IsUnmountedByTheRun() => UiThread.Run(async () =>
    {
        using var host = Ready();
        Mount(host, host.Workspace + @"\Mount\Install", readOnly: true);
        var page = await OpenAsync(host);
        Assert.Empty(page.PreconditionIssues);

        await page.ApplyCommand.ExecuteAsync(null);

        Assert.Empty(host.Dialogs.Messages);
        Assert.Null(host.Session.Mounted);
        Assert.NotNull(page.Run);
    });

    [Fact]
    public void UnmountFailure_IsExplained() => UiThread.Run(async () =>
    {
        using var host = Ready();
        Mount(host, host.Workspace + @"\Mount\Install", readOnly: true);
        var page = await OpenAsync(host);
        host.Dism.FailNext = new DismException("Démontage impossible", unchecked((int)0xC1420117), "0xc1420117", string.Empty);

        await page.ResolvePreconditionCommand.ExecuteAsync(page.PreconditionRows.Single(r => r.Title == "Image montée"));

        Assert.NotNull(host.Session.Mounted);
        var error = Assert.Single(host.Dialogs.Messages);
        Assert.Equal("error", error.Kind);
        Assert.Contains("Démontage impossible", error.Message, StringComparison.Ordinal);
        Assert.False(host.Get<BusyService>().IsBusy);
        Assert.True(page.SimulateCommand.CanExecute(null));
    });

    [Fact]
    public void LeftoverMounts_AreUnmountedInTheRightOrder() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var layout = new WorkspaceLayout(host.Workspace);
        var install = layout.MountDirectoryFor(ImageTargetKind.Install);
        host.Dism.Mounted.Add(new MountedImageInfo { MountDir = install, ImageFile = @"D:\install.wim", Index = 2, ReadWrite = true, Status = "Ok" });
        host.Dism.Mounted.Add(new MountedImageInfo
        {
            MountDir = layout.MountDirectoryFor(ImageTargetKind.WinRE),
            ImageFile = install + @"\Windows\System32\Recovery\Winre.wim",
            Index = 1,
            ReadWrite = true,
            Status = "Ok",
        });
        host.Dism.Mounted.Add(new MountedImageInfo { MountDir = @"D:\Autre", ImageFile = @"D:\autre.wim", Index = 1, Status = "Ok" });
        var page = await OpenAsync(host);

        host.Dialogs.ConfirmAnswer = false;
        await page.ApplyCommand.ExecuteAsync(null);
        Assert.Null(page.Run);
        Assert.Equal(3, host.Dism.Mounted.Count);

        host.Dialogs.ConfirmAnswer = true;
        await page.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(
            [$"Unmount {layout.MountDirectoryFor(ImageTargetKind.WinRE)} commit=False", $"Unmount {install} commit=False"],
            host.Dism.Calls.Where(c => c.StartsWith("Unmount", StringComparison.Ordinal)));
        Assert.Equal([@"D:\Autre"], host.Dism.Mounted.Select(m => m.MountDir));
        Assert.NotNull(page.Run);
    });

    [Fact]
    public void UnreadableMountList_DoesNotBlockTheRun() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await OpenAsync(host);
        host.Dism.FailNext = new DismException("Accès refusé", 5, "5", string.Empty);

        await page.ApplyCommand.ExecuteAsync(null);

        Assert.NotNull(page.Run);
        Assert.Contains(host.Get<ActivityLog>().Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("Accès refusé", StringComparison.Ordinal));
    });

    // ----------------------------------------------------------------------------------------------- Dossier de support

    [Fact]
    public void MediaFolder_CanBeModifiedInPlace() => UiThread.Run(async () =>
    {
        using var host = Ready(source: @"D:\Win11");
        var page = await OpenAsync(host);
        Assert.True(page.CanModifyMediaInPlace);
        Assert.False(page.ModifyMediaInPlace);
        var copied = page.Plan!;
        Assert.Contains(copied.Steps, s => s.Title.StartsWith("Copie du support", StringComparison.Ordinal));

        page.ModifyMediaInPlace = true;
        await WaitAsync(() => !page.IsChecking && !ReferenceEquals(copied, page.Plan));
        Assert.DoesNotContain(page.Plan!.Steps, s => s.Title.StartsWith("Copie du support", StringComparison.Ordinal));

        await page.ApplyCommand.ExecuteAsync(null);
        Assert.Contains("modifiée sur place", host.Dialogs.Messages.Single(m => m.Kind == "confirm").Message, StringComparison.Ordinal);
        Assert.Equal(@"D:\Win11\sources\install.wim", page.Run!.Options.Artifacts[0].Path);

        // Une ISO est toujours extraite.
        host.Session.SourcePath = @"D:\ISO\Win11.iso";
        await page.RefreshCommand.ExecuteAsync(null);
        Assert.False(page.CanModifyMediaInPlace);
    });

    [Fact]
    public void WinRE_CanBeServicedInEveryEdition() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await OpenAsync(host);
        Assert.False(page.CanServiceWinREPerEdition);

        host.Session.Preset.BootImage.ServiceWinRE = true;
        host.Session.SelectedIndexes.Add(1);
        await page.RefreshCommand.ExecuteAsync(null);
        Assert.True(page.CanServiceWinREPerEdition);
        Assert.False(page.ServiceWinREPerEdition);
        var shared = page.Plan!;
        Assert.Contains(shared.Issues, i => i.Code == "NTL-DISM-036");

        page.ServiceWinREPerEdition = true;
        await WaitAsync(() => !page.IsChecking && !ReferenceEquals(shared, page.Plan));
        Assert.DoesNotContain(page.Plan!.Issues, i => i.Code == "NTL-DISM-036");
        Assert.True(page.Plan.Steps.Count > shared.Steps.Count);
    });

    // ------------------------------------------------------------------------------------------------------------- Export

    [Fact]
    public void Script_IsExportedWithoutSecretsByDefault() => UiThread.Run(async () =>
    {
        using var host = Ready();
        AddAccount(host, SecretStorage.Prompt);
        var page = await OpenAsync(host);
        Assert.True(page.HasSensitiveFiles);
        Assert.Equal(SensitiveContentMode.AskAtLaunch, page.SensitiveMode);
        var path = Path.Combine(host.Workspace, "poste standard.ps1");
        host.Dialogs.FilesToSave.Enqueue(path);

        await page.ExportScriptCommand.ExecuteAsync(null);

        Assert.Empty(host.Dialogs.Messages);
        var bytes = File.ReadAllBytes(path);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Contains("SensitiveContentDirectory", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Empty(Directory.GetDirectories(host.Workspace));
        var script = page.ExportedScript!;
        Assert.Equal($"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{path}\"", script.LaunchCommand);
        Assert.Null(script.SensitiveFolder);

        page.CopyLaunchLineCommand.Execute(null);
        Assert.Equal(script.LaunchCommand, host.Host.Clipboard.Text);
        page.ShowScriptCommand.Execute(null);
        Assert.Equal(["fichier " + path], host.Shell.Opened);
    });

    [Fact]
    public void Script_NamesTheOnlineUpdates_OnceDownloaded() => UiThread.Run(async () =>
    {
        using var host = Ready();
        AddAccount(host, SecretStorage.Prompt);
        host.Session.Preset.Updates.Online = new OnlineUpdateOptions { Enabled = true, Kinds = [UpdateKind.Cumulative] };
        var page = await OpenAsync(host);
        var path = Path.Combine(host.Workspace, "poste.ps1");
        host.Dialogs.FilesToSave.Enqueue(path);

        // Aucun mot de passe n'est demandé pour ce script.
        await page.ExportScriptCommand.ExecuteAsync(null);

        Assert.Empty(host.Dialogs.Messages);
        Assert.Contains(FakeUpdateCatalog.Lcu, host.Host.UpdateCatalog.Transfers);
        Assert.Contains(FakeUpdateCatalog.Lcu, File.ReadAllText(path), StringComparison.Ordinal);
    });

    [Fact]
    public void Script_WritesTheSecretsNextToItOnRequest() => UiThread.Run(async () =>
    {
        using var host = Ready();
        AddAccount(host, SecretStorage.Prompt);
        var page = await OpenAsync(host);
        page.SensitiveMode = SensitiveContentMode.SeparateFolder;
        Assert.True(page.IsSensitiveModeRisky);
        Assert.Contains("En clair", page.SensitiveModeDescription, StringComparison.Ordinal);
        var path = Path.Combine(host.Workspace, "poste.ps1");
        var folder = Path.Combine(host.Workspace, "poste-secrets");

        host.Dialogs.SecretAnswers.Enqueue(Secret);
        host.Dialogs.FilesToSave.Enqueue(path);
        await page.ExportScriptCommand.ExecuteAsync(null);

        Assert.Equal(folder, page.ExportedScript!.SensitiveFolder);
        Assert.EndsWith($" -SensitiveContentDirectory \"{folder}\"", page.ExportedScript.LaunchCommand, StringComparison.Ordinal);
        Assert.Empty(host.Dialogs.Messages);
        Assert.Equal(page.SensitiveFiles.Select(f => f.FileName).Order(), Directory.GetFiles(folder).Select(Path.GetFileName).Order());
        Assert.DoesNotContain(Secret, File.ReadAllText(path), StringComparison.Ordinal);
    });

    [Fact]
    public void Script_IncludesTheSecretsOnRequest() => UiThread.Run(async () =>
    {
        using var host = Ready();
        AddAccount(host, SecretStorage.Prompt);
        var page = await OpenAsync(host);
        var asking = Path.Combine(host.Workspace, "a.ps1");
        var including = Path.Combine(host.Workspace, "b.ps1");
        host.Dialogs.FilesToSave.Enqueue(asking);
        host.Dialogs.FilesToSave.Enqueue(including);
        host.Dialogs.SecretAnswers.Enqueue(Secret);

        await page.ExportScriptCommand.ExecuteAsync(null);
        page.SensitiveMode = SensitiveContentMode.InsideScript;
        await page.ExportScriptCommand.ExecuteAsync(null);

        Assert.Empty(host.Dialogs.Messages);
        Assert.True(new FileInfo(including).Length > new FileInfo(asking).Length);
        Assert.Null(page.ExportedScript!.SensitiveFolder);
        Assert.Empty(Directory.GetDirectories(host.Workspace));
    });

    [Fact]
    public void Script_OfALinuxImage_NeverHoldsItsSecrets() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await OpenAsync(host);
        page.SensitiveMode = SensitiveContentMode.InsideScript;

        host.Session.LoadPreset(new Preset { System = PresetSystem.Linux }, null);
        await page.OnActivatedAsync();

        Assert.Equal([SensitiveContentMode.AskAtLaunch, SensitiveContentMode.SeparateFolder], page.SensitiveModes.Select(m => m.Value));
        Assert.Equal(SensitiveContentMode.AskAtLaunch, page.SensitiveMode);
    });

    [Fact]
    public void Script_OfAPlanWithErrors_IsLaunchedDespiteThem() => UiThread.Run(async () =>
    {
        using var host = Ready();
        host.Session.Preset.Output.Compression = CompressionKind.Recovery;
        host.Session.Preset.Output.SplitImage = true;
        var page = await OpenAsync(host);
        var path = Path.Combine(host.Workspace, "poste.ps1");
        host.Dialogs.FilesToSave.Enqueue(path);

        await page.ExportScriptCommand.ExecuteAsync(null);

        Assert.True(File.Exists(path));
        Assert.Empty(host.Dialogs.Messages);
        Assert.EndsWith(" -AllowPlanErrors", page.ExportedScript!.LaunchCommand, StringComparison.Ordinal);
    });

    [Fact]
    public void ExportFailure_IsShown_AndTheCommandStaysUsable() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await OpenAsync(host);
        var file = Path.Combine(host.Workspace, "fichier");
        File.WriteAllText(file, string.Empty);
        host.Dialogs.FilesToSave.Enqueue(Path.Combine(file, "poste.ps1"));

        await page.ExportScriptCommand.ExecuteAsync(null);

        Assert.Equal("error", Assert.Single(host.Dialogs.Messages).Kind);
        Assert.Null(page.ExportedScript);
        Assert.False(page.IsWorking);
        Assert.False(host.Get<BusyService>().IsBusy);
        Assert.True(page.ExportScriptCommand.CanExecute(null));
    });

    [Fact]
    public void Plan_IsSavedAsTextWithoutSecrets() => UiThread.Run(async () =>
    {
        using var host = Ready();
        AddAccount(host, SecretStorage.Plain);
        var page = await OpenAsync(host);
        var path = Path.Combine(host.Workspace, "plan.txt");
        host.Dialogs.FilesToSave.Enqueue(path);

        await page.SavePlanCommand.ExecuteAsync(null);

        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(path)[..3]);
        var text = File.ReadAllText(path);
        Assert.Contains("1. ", text, StringComparison.Ordinal);
        Assert.Contains("/Mount-Image", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, text, StringComparison.Ordinal);
    });

    [Fact]
    public void ShellErrors_AreShown() => UiThread.Run(async () =>
    {
        using var host = Ready();
        var page = await OpenAsync(host);

        // Créé s'il n'existe pas encore.
        var logs = new WorkspaceLayout(host.Workspace).LogDirectory;
        page.OpenLogDirectoryCommand.Execute(null);
        Assert.True(host.Files.DirectoryExists(logs));
        Assert.Equal(["dossier " + logs], host.Shell.Opened);

        host.Shell.Error = "Explorateur indisponible";
        page.OpenLogDirectoryCommand.Execute(null);
        Assert.Equal(("error", "Explorateur indisponible"), (host.Dialogs.Messages[^1].Kind, host.Dialogs.Messages[^1].Message));
    });

    private static FinishHost Ready(Action<IServiceCollection>? configure = null, string source = @"D:\ISO\Win11.iso")
    {
        var host = new FinishHost(configure);
        var preset = new Preset { Name = "Poste standard" };
        preset.Components.RemoveAppx.Add("Microsoft.BingNews*");
        host.Session.LoadPreset(preset, null);
        host.OpenSource(source, 2);
        return host;
    }

    private static async Task<ApplyViewModel> OpenAsync(FinishHost host)
    {
        var page = host.Get<ApplyViewModel>();
        await page.OnActivatedAsync();
        Assert.False(page.IsChecking);
        return page;
    }

    private static void AddAccount(FinishHost host, SecretStorage storage)
    {
        var unattend = host.Session.Preset.Unattend;
        unattend.Enabled = true;
        unattend.LocalAccounts.Add(new LocalAccount
        {
            Name = "Admin",
            Password = storage == SecretStorage.Prompt ? SecretValue.PromptAtBuild("Mot de passe d'Admin") : SecretValue.FromPlain(Secret),
        });
    }

    private static void Mount(FinishHost host, string folder, bool readOnly)
    {
        var info = host.Session.Editions[1];
        host.Session.Mounted = new MountedImageState(@"D:\Images\install.wim", info.Index, folder, readOnly, info);
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 3000 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    /// <summary>Fichiers du preset présents ou non, lecture retenue tant que <see cref="Gate"/> est fermé.</summary>
    private sealed class SwitchInputs : IPlanInputs
    {
        public bool AreFilesPresent { get; set; } = true;

        public Exception? Failure { get; set; }

        public ManualResetEventSlim? Gate { get; init; }

        public bool IsAvailable
        {
            get
            {
                Gate?.Wait(TimeSpan.FromSeconds(30));
                return true;
            }
        }

        public bool FileExists(string path) => Failure is null ? AreFilesPresent : throw Failure;

        public bool DirectoryExists(string path) => AreFilesPresent;

        public string? TryReadText(string path) => null;

        public byte[]? TryReadBytes(string path) => null;

        public long? GetFileSize(string path) => null;

        public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recurse) => [];
    }
}
