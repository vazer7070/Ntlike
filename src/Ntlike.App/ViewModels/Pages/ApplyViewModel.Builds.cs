using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Finish;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Compose;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Trials;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Pages;

/// <content>Constructions de l'espace de travail : interrompue, terminées, et leurs rapports.</content>
public sealed partial class ApplyViewModel
{
    private readonly TrialService? _trials;
    private readonly ICompositions? _compositions;
    private readonly CompositionRunner? _composer;
    private IReadOnlyList<BuildJournal> _journals = [];

    /// <summary>Dernier essai de chaque construction, par identifiant.</summary>
    private IReadOnlyDictionary<string, StoredTrial> _tried = new Dictionary<string, StoredTrial>();

    /// <summary>Construction en échec ou annulée que « Reprendre » continue ; null s'il n'y en a pas.</summary>
    private BuildJournal? _stopped;

    /// <summary>Dernière lecture demandée et son numéro : une plus ancienne qui finit après elle est ignorée.</summary>
    private Task _refresh = Task.CompletedTask;
    private int _reading;

    // ---------------------------------------------------------------------------------------------------------------
    // Options de la construction (preset)
    // ---------------------------------------------------------------------------------------------------------------

    public static IReadOnlyList<Choice<ResumePointKind>> ResumePointChoices { get; } = Choices.ForEnum<ResumePointKind>(k => k switch
    {
        ResumePointKind.Commit => "Image enregistrée après les mises à jour",
        ResumePointKind.Copy => "Image enregistrée et copiée",
        _ => "Aucun",
    });

    public IReadOnlyList<Choice<ResumePointKind>> ResumePoints => ResumePointChoices;

    public bool WritesReport
    {
        get => Session.Preset.Build.Report;
        set => ChangeBuild(value != WritesReport, b => b.Report = value);
    }

    public bool TakesInventory
    {
        get => Session.Preset.Build.Inventory;
        set => ChangeBuild(value != TakesInventory, b => b.Inventory = value);
    }

    public bool SignsImage
    {
        get => Session.Preset.Build.ImageIdentity;
        set => ChangeBuild(value != SignsImage, b => b.ImageIdentity = value);
    }

    public ResumePointKind ResumePoint
    {
        get => Session.Preset.Build.ResumePoint;
        set => ChangeBuild(value != ResumePoint, b => b.ResumePoint = value);
    }

    /// <summary>Les inventaires et les points de reprise portent sur une image Windows montée.</summary>
    public bool IsWindowsPreset => Session.Preset.System == PresetSystem.Windows;

    private void ChangeBuild(bool isDifferent, Action<PresetBuildOptions> change)
    {
        if (!isDifferent)
        {
            return;
        }

        change(Session.Preset.Build);
        Session.MarkDirty();
        OnBuildOptionsChanged();
        OnRunChoiceChanged();
    }

    private void OnBuildOptionsChanged()
    {
        OnPropertyChanged(nameof(WritesReport));
        OnPropertyChanged(nameof(TakesInventory));
        OnPropertyChanged(nameof(SignsImage));
        OnPropertyChanged(nameof(ResumePoint));
        OnPropertyChanged(nameof(IsWindowsPreset));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Construction interrompue
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>Construction arrêtée par une fermeture brutale ; null s'il n'y en a pas.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InterruptedText))]
    [NotifyPropertyChangedFor(nameof(HasInterrupted))]
    [NotifyPropertyChangedFor(nameof(InterruptedLog))]
    [NotifyCanExecuteChangedFor(nameof(ResumeBuildCommand))]
    [NotifyCanExecuteChangedFor(nameof(AbandonBuildCommand))]
    private BuildJournal? _interrupted;

    public bool HasInterrupted => Interrupted is not null && !IsRunning;

    public string? InterruptedText => Interrupted?.StopText;

    public string? InterruptedLog => Interrupted?.Logs.LastOrDefault();

    private bool CanUseInterrupted => Interrupted is not null && !IsWorking && !IsRunning;

    /// <summary>Continue la construction interrompue : preset et image rouverts, plan refait et comparé.</summary>
    [RelayCommand(CanExecute = nameof(CanUseInterrupted))]
    private Task ResumeBuildAsync() => ResumeJournalAsync(Interrupted);

    private bool CanResumeRow(BuildRow? row) => row is { CanResume: true } && !IsWorking && !IsRunning;

    /// <summary>Continue une construction en échec ou annulée, même après la fermeture de NTLike.</summary>
    [RelayCommand(CanExecute = nameof(CanResumeRow))]
    private Task ResumeRowAsync(BuildRow? row) => ResumeJournalAsync(row?.Journal);

    private Task ResumeJournalAsync(BuildJournal? stopped)
    {
        const string title = "Reprendre la construction";
        return WorkAsync(title, async () =>
        {
            if (stopped is not { } journal)
            {
                return;
            }

            if (CompositionStore.OwnerOf(journal, _compositions?.List() ?? []) is { } composition)
            {
                await ResumeCompositionAsync(title, composition);
                return;
            }

            var opening = new CancellationTokenSource();
            using (_busy.Begin("Ouverture…", opening))
            {
                if (_opener is null || !await _opener.OpenAsync(journal, opening.Token))
                {
                    return;
                }
            }

            (ModifyMediaInPlace, ServiceWinREPerEdition) = (journal.ModifiesSource, journal.WinREPerEdition);
            if (CreateRequest() is { } request)
            {
                journal.Continue(request);
                await ContinueAsync(title, journal, request);
            }
        });
    }

    /// <summary>
    /// La construction d'une composition reprend par elle : refait depuis le preset seul, son plan n'aurait ni ses mises à jour, ni son contrôle,
    /// ni son essai.
    /// </summary>
    private async Task ResumeCompositionAsync(string title, string name)
    {
        if (_composer is null || _compositions?.List().FirstOrDefault(k => k.Composition.Name == name) is not { } kept)
        {
            _dialogs.ShowWarning(title, $"Cette construction est celle de la composition « {name} », qui n'existe plus.\n« Télécharger », « Image à jour » la refait.");
            return;
        }

        var outcome = await _composer.BuildAsync(kept.Composition, ifNewer: false, withoutTrial: false);
        if (outcome.State is not (CompositionOutcomeState.Built or CompositionOutcomeState.NothingToDo or CompositionOutcomeState.Cancelled))
        {
            _dialogs.ShowError(title, $"{outcome.Error}{(outcome.Detail is null ? string.Empty : "\n" + outcome.Detail)}");
        }

        await RefreshBuildsAsync();
    }

    /// <summary>Remet l'ordinateur en état sans terminer la construction.</summary>
    [RelayCommand(CanExecute = nameof(CanUseInterrupted))]
    private Task AbandonBuildAsync()
    {
        const string title = "Abandonner la construction";
        return WorkAsync(title, async () =>
        {
            if (Interrupted is { } journal
                && _dialogs.Confirm(title, $"Abandonner la construction de « {journal.Preset} » ?\nLes images montées seront démontées sans enregistrer.", isDanger: true))
            {
                await AbandonAsync(journal);
            }
        });
    }

    /// <summary>Une nouvelle construction prendrait la place des images de l'interrompue : elle est d'abord abandonnée.</summary>
    private async Task<bool> LeaveInterruptedAsync(string title)
    {
        await RefreshBuildsAsync();
        if (Interrupted is not { } journal)
        {
            return true;
        }

        if (!_dialogs.Confirm(title, $"{journal.StopText}.\nL'abandonner et recommencer ?", isDanger: true))
        {
            return false;
        }

        await AbandonAsync(journal);
        return true;
    }

    /// <summary>Reprise d'un plan de cette session, d'après son journal ; null s'il n'en a pas.</summary>
    private async Task<BuildResume?> FindStoppedAsync(BuildPlan plan)
    {
        var journal = await Task.Run(() => _build.Journals.Resumable(plan.Layout.Root));
        return journal is null || journal.Id != plan.Identity?.Id ? null : await Task.Run(() => _build.AnalyzeResumeAsync(journal, plan));
    }

    private async Task AbandonAsync(BuildJournal journal)
    {
        var cancellation = new CancellationTokenSource();
        using (_busy.Begin("Remise en état…", cancellation))
        {
            var result = await Task.Run(() => _build.AbandonAsync(journal, cancellation.Token), CancellationToken.None);
            if (!result.Success)
            {
                throw new InvalidOperationException(result.Error ?? "L'ordinateur n'a pas pu être remis en état.");
            }
        }

        _log.Info($"Construction abandonnée : {journal.Preset}.");
        await RefreshBuildsAsync();
    }

    /// <summary>Refait le plan à la date de la construction arrêtée, montre ce qui a changé, puis continue.</summary>
    private async Task ContinueAsync(string title, BuildJournal journal, BuildRequest request)
    {
        if (_preconditions.CheckResume(request).FirstOrDefault(IsBlocking) is { } missing)
        {
            _dialogs.ShowWarning(title, $"{missing.Title} : {missing.Text}");
            return;
        }

        var (artifacts, _, media) = DescribeOutput(request);
        BuildPlan plan;
        BuildResume resume;
        var cancellation = new CancellationTokenSource();
        using (_busy.Begin("Comparaison avec la construction arrêtée…", cancellation))
        {
            plan = await _build.CreatePlanAsync(request, cancellationToken: cancellation.Token, isResuming: true);
            resume = await Task.Run(() => _build.AnalyzeResumeAsync(journal, plan, cancellation.Token), cancellation.Token);
        }

        HasPromptedSecrets = _build.HasPromptedSecrets;
        if (ConfirmResume(title, plan, resume))
        {
            await _runs.RunAsync(plan, new PlanRunOptions
            {
                ContinueOnError = ContinueOnError,
                AllowPlanWithErrors = plan.HasErrors,
                Artifacts = artifacts,
                MediaFolder = media,
                Resume = resume,
            });
        }
    }

    /// <summary>
    /// Une question si un fichier que les étapes d'avant ont lu a été remplacé : continuer quand même, ou choisir la première étape qui s'en est
    /// servie, que la liste montre alors.
    /// </summary>
    private async Task<bool> ConfirmStartAsync(string title, PlanRun run, RunStep step)
    {
        var replaced = await Task.Run(() => _build.ReplacedBefore(run.Plan, step.Step.Id));
        if (replaced.Count == 0)
        {
            return true;
        }

        var masker = BuildService.GetMasker(run.Plan);
        var id = PlanScopes.SafeResumeStepId(run.Plan, run.Plan.Steps[replaced.Min(f => f.Step)].Id);
        var first = run.Steps.First(s => string.Equals(s.Step.Id, id, StringComparison.Ordinal));
        string[] lines =
        [
            $"Reprendre à l'étape {step.Number} sur {run.Plan.Steps.Count} : {step.Title} ?",
            .. replaced.Select(f => $"{(f.IsSource ? "La source a changé" : "Fichier modifié")} : {masker.Apply(f.Path)}"),
            $"Déjà lu à l'étape {first.Number} : {first.Title}",
        ];
        if (_dialogs.Confirm(title, string.Join("\n", lines), isDanger: true))
        {
            return true;
        }

        SelectedRunStep = first;
        return false;
    }

    /// <summary>Une question seulement si des étapes finies sont à refaire, si le plan a changé ou s'il a des erreurs.</summary>
    private bool ConfirmResume(string title, BuildPlan plan, BuildResume resume)
    {
        const int max = 6;
        var masker = BuildService.GetMasker(plan);
        var lines = Bullets(plan, Ntlike.Core.Validation.IssueSeverity.Error);
        lines.AddRange(resume.Changes.Take(max).Select(c => $"• {ChangeText(c.Kind)} : {masker.Apply(c.Name)}"));
        if (resume.Changes.Count > max)
        {
            lines.Add($"• et {resume.Changes.Count - max} de plus");
        }

        if (resume.Reason is { } reason)
        {
            lines.Add($"{masker.Apply(reason)} {FinishText.Count(resume.RedoneSteps, "étape finie à refaire", "étapes finies à refaire")}.");
        }

        if (resume.KeepsModifiedSource)
        {
            lines.Add("La source a déjà été modifiée : la construction repart de cet état.");
        }

        var step = resume.IsComplete ? "Terminer la construction ?" : $"Reprendre à l'étape {resume.NextStep + 1} sur {plan.Steps.Count} : {masker.Apply(plan.Steps[Math.Min(resume.NextStep, plan.Steps.Count - 1)].Title)} ?";
        return lines.Count == 0 || _dialogs.Confirm(title, step + "\n" + string.Join("\n", lines), isDanger: resume.KeepsModifiedSource);

        static string ChangeText(ResumeChangeKind kind) => kind switch
        {
            ResumeChangeKind.Added => "Ajoutée",
            ResumeChangeKind.Removed => "Retirée",
            ResumeChangeKind.File => "Fichier modifié",
            _ => "Modifiée",
        };
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Constructions terminées et rapports
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>Constructions de l'espace de travail et exécutions de cette session, les plus récentes d'abord.</summary>
    [ObservableProperty]
    private IReadOnlyList<BuildRow> _builds = [];

    /// <summary>Ce qui a changé dans l'image, en chiffres ; null si l'exécution n'a pas de rapport.</summary>
    [ObservableProperty]
    private string? _resultFigures;

    [RelayCommand]
    private void OpenReport(string? path)
    {
        if (!string.IsNullOrEmpty(path))
        {
            Open("Rapport", () => _shell.OpenFile(path));
        }
    }

    /// <summary>Ouvre la page « Essai » avec l'image de cette construction.</summary>
    [RelayCommand]
    private void TryImage(string? image)
    {
        if (_trials is not null && !string.IsNullOrEmpty(image))
        {
            _trials.Suggested = image;
            _messenger.Send(new NavigateToPageNamedRequest(nameof(TrialViewModel)));
        }
    }

    [RelayCommand]
    private Task DeleteBuildAsync(BuildRow? row)
    {
        const string title = "Effacer la construction";
        return WorkAsync(title, async () =>
        {
            if (row?.Journal is { } journal && _dialogs.Confirm(title, $"Effacer le journal et le rapport de « {journal.Preset} » ?\nLes images produites restent.", isDanger: true))
            {
                await Task.Run(() => _build.Journals.Delete(journal));
                History.Where(h => h.LogFile is { } log && journal.Logs.Contains(log)).ToList().ForEach(h => History.Remove(h));
                await RefreshBuildsAsync();
            }
        });
    }

    /// <summary>Relit les constructions de l'espace de travail ; aucune exception n'en sort.</summary>
    private Task RefreshBuildsAsync() => _refresh = ReadBuildsAsync(++_reading);

    private async Task ReadBuildsAsync(int reading)
    {
        try
        {
            var root = _build.Layout.Root;
            var (journals, interrupted, resumable) = await Task.Run(() =>
            {
                var all = _build.Journals.List(root);
                return (all, all.FirstOrDefault(_build.Journals.IsInterrupted), _build.Journals.Resumable(all));
            });
            if (reading != _reading)
            {
                await _refresh;
                return;
            }

            var tried = _trials is null ? _tried : (await _trials.ListAsync()).Where(t => t.Report.Image.BuildId.Length > 0).DistinctBy(t => t.Report.Image.BuildId).ToDictionary(t => t.Report.Image.BuildId);

            // Une relecture commencée pendant la lecture des essais a lu un état plus récent : celle-ci ne le remplace pas.
            if (reading != _reading)
            {
                await _refresh;
                return;
            }

            (_tried, _journals, Interrupted, _stopped) = (tried, journals, interrupted, ReferenceEquals(resumable, interrupted) ? null : resumable);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warning($"Les constructions n'ont pas pu être lues : {ex.Message}");
        }

        ShowBuilds();
    }

    private void ShowBuilds()
    {
        var logs = _journals.SelectMany(j => j.Logs).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Builds =
        [
            .. _journals.Where(j => j.State != BuildState.Running).Select(j => new BuildRow(j.Updated, j.Preset, ReportText.State(j.State), StateOf(j.State), FinishText.Duration(TimeSpan.FromSeconds(j.Seconds)), j.Logs.LastOrDefault(), j.Report, j) 
                {
                    CanResume = ReferenceEquals(j, _stopped),
                    Trial = _tried.GetValueOrDefault(j.Id),
                    ImageToTry = _trials is null || _tried.ContainsKey(j.Id) ? null : TrialSource.Of(j)?.Path,
                })
                .Concat(History.Where(h => h.LogFile is null || !logs.Contains(h.LogFile)).Select(h => new BuildRow(h.StartedAt, h.Title, h.StateText, h.State, h.DurationText, h.LogFile, null, null)))
                .OrderByDescending(r => r.Date),
        ];

        static PlanRunState StateOf(BuildState state) => state switch
        {
            BuildState.Succeeded => PlanRunState.Succeeded,
            BuildState.CompletedWithErrors => PlanRunState.CompletedWithErrors,
            BuildState.Failed => PlanRunState.Failed,
            _ => PlanRunState.Cancelled,
        };
    }

    private async Task ShowFiguresAsync(PlanRun? run)
    {
        ResultFigures = null;
        if (run?.Result?.ReportFile is not { } file)
        {
            return;
        }

        try
        {
            var report = await Task.Run(() => BuildReport.Parse(_files.ReadAllText(WinPath.ChangeExtension(file, ".json"))));
            if (report is not null && ReferenceEquals(run, Run))
            {
                ResultFigures = Figures(report);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warning($"Rapport illisible : {ex.Message}");
        }
    }

    internal static string? Figures(BuildReport report)
    {
        string?[] parts =
        [
            .. report.Images.Where(i => i.BytesBefore is not null && i.BytesAfter is not null).Select(i => $"{FrenchFormat.Size(i.BytesBefore!.Value)} → {FrenchFormat.Size(i.BytesAfter!.Value)}"),
            Number(ReportStatus.Removed, "retiré"),
            Number(ReportStatus.Added, "ajouté"),
            Number(ReportStatus.Returned, "revenu"),
            Number(ReportStatus.Refused, "refusé"),
        ];
        var text = string.Join(", ", parts.OfType<string>());
        return text.Length == 0 ? null : text;

        string? Number(ReportStatus status, string word) => report.Entries(status).Count() is > 0 and var count ? FinishText.Count(count, word) : null;
    }
}
