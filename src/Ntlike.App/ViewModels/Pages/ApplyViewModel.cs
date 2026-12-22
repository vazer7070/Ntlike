using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Finish;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>
/// Appliquer : vérifie le preset et l'ordinateur, montre le plan, le simule, l'exécute ou l'exporte en script.
/// </summary>
/// <remarks>
/// Le plan affiché est un aperçu (<see cref="BuildService.CreatePreviewPlan"/>), reconstruit chaque fois que la page
/// s'affiche : il ne demande aucun mot de passe. Le plan exécuté est construit au lancement, avec les vrais secrets.
/// </remarks>
public sealed partial class ApplyViewModel : PageViewModel
{
    public const int CheckTab = 0;
    public const int PlanTab = 1;
    public const int ExportTab = 2;
    public const int RunTab = 3;

    private readonly BuildService _build;
    private readonly PlanRunService _runs;
    private readonly ExecutionPreconditions _preconditions;
    private readonly IDismService _dism;
    private readonly IFileSystem _files;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly IClipboardService _clipboard;
    private readonly BusyService _busy;
    private readonly ActivityLog _log;
    private readonly IMessenger _messenger;
    private CancellationTokenSource? _checking;
    private PlanRun? _observedRun;
    private string? _planError;
    private bool _isActive;

    public ApplyViewModel(
        ProjectSession session,
        BuildService build,
        PlanRunService runs,
        ExecutionPreconditions preconditions,
        IDismService dism,
        IFileSystem files,
        IDialogService dialogs,
        IShellService shell,
        IClipboardService clipboard,
        BusyService busy,
        ActivityLog log,
        IMessenger messenger)
        : base(session)
    {
        _build = build;
        _runs = runs;
        _preconditions = preconditions;
        _dism = dism;
        _files = files;
        _dialogs = dialogs;
        _shell = shell;
        _clipboard = clipboard;
        _busy = busy;
        _log = log;
        _messenger = messenger;
        _summary = PresetSummary.Describe(session.Preset);
        session.PresetReplaced += (_, _) => OnPresetReplaced();
        runs.PropertyChanged += OnRunsChanged;
        ObserveRun();
        UpdateHeadline();
    }

    public override string Title => "Appliquer";

    public override string? Subtitle => "Vérifiez le plan, simulez-le, puis lancez-le. Rien n'est modifié avant « Appliquer ».";

    public override string Glyph => "\uE768";

    public override NavGroup Group => NavGroup.Finish;

    public override int Order => 30;

    /// <summary>Onglet affiché (<see cref="CheckTab"/>, <see cref="PlanTab"/>, <see cref="ExportTab"/>, <see cref="RunTab"/>).</summary>
    [ObservableProperty]
    private int _selectedTab;

    // ---------------------------------------------------------------------------------------------------------------
    // En-tête
    // ---------------------------------------------------------------------------------------------------------------

    [ObservableProperty]
    private ApplyReadiness _readiness;

    [ObservableProperty]
    private string _headline = string.Empty;

    [ObservableProperty]
    private string _headlineDetails = string.Empty;

    /// <summary>Le plan est en cours de construction.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SimulateCommand))]
    [NotifyCanExecuteChangedFor(nameof(SavePlanCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportScriptCommand))]
    private bool _isChecking;

    /// <summary>Une commande de la page est en cours (lancement, export, démontage).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SimulateCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResumeCommand))]
    [NotifyCanExecuteChangedFor(nameof(SavePlanCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportScriptCommand))]
    private bool _isWorking;

    // ---------------------------------------------------------------------------------------------------------------
    // Vérification
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>Ce que fera le preset, page par page.</summary>
    [ObservableProperty]
    private IReadOnlyList<PresetSummaryLine> _summary;

    [ObservableProperty]
    private IReadOnlyList<PreconditionRow> _preconditionRows = [];

    /// <summary>Problèmes du preset et du plan, du plus grave au moins grave.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoIssue))]
    private IReadOnlyList<IssueGroup> _issueGroups = [];

    public bool HasNoIssue => IssueGroups.Count == 0;

    /// <summary>Sans source, seuls les réglages du preset ont pu être contrôlés.</summary>
    public string NoIssueText => HasPlan
        ? "Aucun problème trouvé."
        : "Aucun problème trouvé dans les réglages du preset. Le reste sera contrôlé une fois la source choisie.";

    /// <summary>Continue avec l'étape suivante quand une étape échoue.</summary>
    [ObservableProperty]
    private bool _continueOnError;

    /// <summary>Modifie le dossier de support sans le copier dans l'espace de travail ; vaut pour cette session seulement.</summary>
    [ObservableProperty]
    private bool _modifyMediaInPlace;

    /// <summary>La source est un dossier de support, qui peut être modifié sur place.</summary>
    [ObservableProperty]
    private bool _canModifyMediaInPlace;

    /// <summary>Des mots de passe ont été saisis : ils ne sont plus demandés jusqu'à la fermeture.</summary>
    [ObservableProperty]
    private bool _hasPromptedSecrets;

    // ---------------------------------------------------------------------------------------------------------------
    // Plan
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>Plan d'aperçu ; null sans source ou si sa construction a échoué.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlan))]
    [NotifyPropertyChangedFor(nameof(NoIssueText))]
    private BuildPlan? _plan;

    public bool HasPlan => Plan is not null;

    /// <summary>Plan entier, puis ses étapes.</summary>
    [ObservableProperty]
    private IReadOnlyList<PlanRow> _planRows = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlanText))]
    private PlanRow? _selectedPlanRow;

    /// <summary>Description du plan ou de l'étape choisie.</summary>
    public string PlanText => SelectedPlanRow?.Text ?? string.Empty;

    /// <summary>Montre aussi les lignes de commande et les scripts.</summary>
    [ObservableProperty]
    private bool _showCommands;

    // ---------------------------------------------------------------------------------------------------------------
    // Exporter
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>Fichiers contenant des mots de passe que le script devra écrire.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSensitiveFiles))]
    private IReadOnlyList<SensitiveContentParameter> _sensitiveFiles = [];

    public bool HasSensitiveFiles => SensitiveFiles.Count > 0;

    public IReadOnlyList<Choice<SensitiveContentMode>> SensitiveModes { get; } =
    [
        new(
            SensitiveContentMode.AskAtLaunch,
            "Ne pas les exporter",
            "Le script ne contient aucun de ces fichiers et les demande à son lancement. Une saisie au clavier ne convient qu'à un contenu d'une ligne : pour un fichier de réponses, indiquez un dossier avec le paramètre -SensitiveContentDirectory."),
        new(
            SensitiveContentMode.SeparateFolder,
            "Les écrire dans un dossier à côté du script",
            "Les mots de passe sont en clair dans ce dossier. Limitez son accès et supprimez-le après usage."),
        new(
            SensitiveContentMode.InsideScript,
            "Les inclure dans le script",
            "Les mots de passe sont encodés, pas chiffrés : toute personne qui lit le script peut les retrouver. Limitez son accès et supprimez-le après usage."),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SensitiveModeDescription))]
    [NotifyPropertyChangedFor(nameof(IsSensitiveModeRisky))]
    private SensitiveContentMode _sensitiveMode;

    public string? SensitiveModeDescription => SensitiveModes.FirstOrDefault(m => m.Value == SensitiveMode)?.Description;

    public bool IsSensitiveModeRisky => SensitiveMode != SensitiveContentMode.AskAtLaunch;

    /// <summary>Dernier script exporté.</summary>
    [ObservableProperty]
    private ExportedScript? _exportedScript;

    // ---------------------------------------------------------------------------------------------------------------
    // Exécution
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>Exécution en cours ou dernière exécution.</summary>
    public PlanRun? Run => _runs.Current;

    public bool IsRunning => _runs.IsRunning;

    /// <summary>La dernière exécution est terminée : son résultat peut être affiché.</summary>
    public bool HasResult => Run is { IsRunning: false };

    /// <summary>Durée, échecs et avertissements de la dernière exécution.</summary>
    public string ResultText
    {
        get
        {
            if (Run is not { IsRunning: false } run)
            {
                return string.Empty;
            }

            var failed = run.State == PlanRunState.CompletedWithErrors ? run.Steps.Count(s => s.Status == RunStepStatus.Failed) : 0;
            string?[] parts =
            [
                FinishText.Duration(run.Duration),
                failed == 0 ? null : FinishText.Count(failed, "étape en échec", "étapes en échec"),
                run.Warnings.Count == 0 ? null : FinishText.Count(run.Warnings.Count, "avertissement"),
            ];
            return string.Join(", ", parts.OfType<string>());
        }
    }

    /// <summary>Ce que le résultat implique et la suite conseillée.</summary>
    public string? ResultHint
    {
        get
        {
            if (Run is not { IsRunning: false } run)
            {
                return null;
            }

            return run switch
            {
                { IsSimulation: true } => "Rien n'a été modifié.",
                { Result.RollbackErrors.Count: > 0 } => "Une image est peut-être restée montée. NTLike proposera de la démonter au prochain lancement.",
                { State: PlanRunState.Failed, ResumeStep: not null } => "Corrigez la cause, puis reprenez. Les étapes précédentes ne seront pas refaites.",
                { State: PlanRunState.Cancelled, ResumeStep: not null } => "Les modifications en cours n'ont pas été enregistrées. Vous pouvez reprendre plus tard, tant que NTLike reste ouvert.",
                { State: PlanRunState.CompletedWithErrors } => "Les autres étapes sont faites. Lisez les étapes en échec avant d'utiliser l'image.",
                { State: PlanRunState.SucceededWithWarnings } => "Chaque avertissement est affiché sous son étape.",
                _ => null,
            };
        }
    }

    public string? ResumeText => Run?.ResumeStep is { } step ? $"Reprendre à l'étape {step.Number}" : null;

    /// <summary>Pourquoi l'annulation n'est pas possible maintenant, ou ce qu'elle est en train de faire.</summary>
    public string? CancelNote => Run switch
    {
        { IsRollingBack: true } => "Les images montées sont démontées sans enregistrer.",
        { IsCancelling: true, IsUninterruptible: true } => "Annulation demandée : elle aura lieu à la fin de cette opération.",
        { IsCancelling: true } => "Annulation demandée…",
        { IsUninterruptible: true } => "Montage ou démontage en cours : vous pourrez annuler à la fin de cette opération.",
        _ => null,
    };

    /// <summary>Fichiers produits par la dernière exécution, si elle est allée à son terme.</summary>
    public IReadOnlyList<ArtifactRow> Artifacts { get; private set; } = [];

    /// <summary>Exécutions terminées de cette session, la plus récente d'abord.</summary>
    public ObservableCollection<PlanRunSummary> History => _runs.History;

    private bool CanLaunch => !IsChecking && !IsWorking && !IsRunning && Plan is { HasErrors: false };

    private bool CanApply => CanLaunch && PreconditionRows.All(p => p.Status != PreconditionStatus.Missing);

    private bool CanResume => !IsWorking && !IsRunning && Run?.ResumeStep is not null;

    private bool CanCancelRun => Run is { CanCancel: true } && IsRunning;

    private bool CanExport => !IsChecking && !IsWorking && Plan is not null;

    public override Task OnActivatedAsync()
    {
        _isActive = true;
        return CheckAsync();
    }

    public override void OnDeactivated()
    {
        _isActive = false;
        _checking?.Cancel();
        _checking = null;
        IsChecking = false;
        base.OnDeactivated();
    }

    [RelayCommand]
    private Task RefreshAsync() => CheckAsync();

    /// <summary>Ouvre une page ; paramètre : nom du type du view model.</summary>
    [RelayCommand]
    private void GoTo(string? pageTypeName)
    {
        if (!string.IsNullOrEmpty(pageTypeName))
        {
            _messenger.Send(new NavigateToPageNamedRequest(pageTypeName));
        }
    }

    /// <summary>Règle un prérequis : ouvre sa page ou démonte l'image.</summary>
    [RelayCommand]
    private async Task ResolvePreconditionAsync(PreconditionRow? row)
    {
        if (row?.Item.Action == PreconditionAction.Unmount)
        {
            await WorkAsync("Démonter l'image", UnmountAsync);
        }
        else
        {
            GoTo(row?.Item.Page?.PageTypeName);
        }
    }

    /// <summary>Oublie les mots de passe saisis (faute de frappe, autre compte) : ils seront redemandés.</summary>
    [RelayCommand]
    private void ForgetPromptedSecrets()
    {
        _build.ForgetPromptedSecrets();
        HasPromptedSecrets = false;
        _log.Info("Mots de passe saisis oubliés : ils seront redemandés au prochain lancement.");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Lancement
    // ---------------------------------------------------------------------------------------------------------------

    [RelayCommand(CanExecute = nameof(CanApply))]
    private Task ApplyAsync()
    {
        const string title = "Appliquer le preset";
        return WorkAsync(title, async () =>
        {
            if (CreateRequest() is not { } request)
            {
                return;
            }

            // La vérification affichée peut dater : l'ordinateur a pu changer depuis.
            var preconditions = _preconditions.Check(request);
            ShowPreconditions(preconditions);
            UpdateHeadline();
            if (!await PrepareHostAsync(title, preconditions, new WorkspaceLayout(request.WorkspaceRoot)))
            {
                return;
            }

            var (artifacts, isInPlace) = DescribeOutput(request);
            BuildPlan plan;
            using (_busy.Begin("Construction du plan…"))
            {
                plan = await _build.CreatePlanAsync(request);
            }

            HasPromptedSecrets = _build.HasPromptedSecrets;
            if (plan.HasErrors)
            {
                SelectedTab = CheckTab;
                _dialogs.ShowError(title, "Le plan contient des erreurs, il ne peut pas être exécuté :\n\n" + Bullets(plan, IssueSeverity.Error));
                await CheckAsync();
                return;
            }

            if (_dialogs.Confirm(title, ConfirmationText(plan, isInPlace), isInPlace))
            {
                await _runs.RunAsync(plan, new PlanRunOptions { ContinueOnError = ContinueOnError, Artifacts = artifacts });
            }
        });
    }

    /// <summary>Déroule toutes les étapes sans rien modifier.</summary>
    [RelayCommand(CanExecute = nameof(CanLaunch))]
    private Task SimulateAsync() => WorkAsync("Simuler", async () =>
    {
        if (Plan is { } plan)
        {
            await _runs.RunAsync(plan, new PlanRunOptions { WhatIf = true, ContinueOnError = ContinueOnError });
        }
    });

    /// <summary>Reprend le même plan à l'étape sûre indiquée par le moteur.</summary>
    [RelayCommand(CanExecute = nameof(CanResume))]
    private Task ResumeAsync()
    {
        const string title = "Reprendre l'exécution";
        return WorkAsync(title, async () =>
        {
            if (Run is not { ResumeStep: { } step } run || !await PrepareHostAsync(title, _preconditions.CheckResume(CreateRequest()), run.Plan.Layout))
            {
                return;
            }

            var message = $"Reprendre à l'étape {step.Number} ({step.Title}) ?\n\n"
                + "Les étapes précédentes ne sont pas refaites. Le plan reste celui de la dernière exécution : les changements faits depuis dans le preset n'en font pas partie.";
            if (_dialogs.Confirm(title, message))
            {
                await _runs.RunAsync(run.Plan, run.Options with { StartAtStepId = step.Step.Id, ContinueOnError = ContinueOnError });
            }
        });
    }

    [RelayCommand(CanExecute = nameof(CanCancelRun))]
    private void CancelRun()
    {
        if (Run is { } run
            && (run.IsSimulation
                || _dialogs.Confirm(
                    "Annuler l'exécution",
                    "Les images montées seront démontées sans enregistrer : les modifications de l'image en cours seront perdues.\n\nAnnuler l'exécution ?",
                    isDanger: true)))
        {
            _runs.Cancel();
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Plan et script
    // ---------------------------------------------------------------------------------------------------------------

    [RelayCommand]
    private void CopyPlanText()
    {
        if (PlanText.Length > 0)
        {
            Copy(PlanText);
        }
    }

    [RelayCommand(CanExecute = nameof(CanExport))]
    private Task SavePlanAsync()
    {
        const string title = "Enregistrer le plan";
        return WorkAsync(title, async () =>
        {
            if (Plan is not { } plan
                || _dialogs.SaveFile(title, "Fichier texte (*.txt)|*.txt", FileName(" - plan.txt"), _build.Layout.OutputDirectory) is not { Length: > 0 } path)
            {
                return;
            }

            using (_busy.Begin("Enregistrement du plan…"))
            {
                await Task.Run(() => File.WriteAllText(path, BuildService.Render(plan), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)));
            }

            _log.Success($"Plan enregistré : {path}");
        });
    }

    /// <summary>
    /// Écrit le script PowerShell autonome. Par défaut il ne contient aucun mot de passe ; les deux autres choix demandent
    /// une confirmation, car ils les écrivent en clair.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private Task ExportScriptAsync()
    {
        const string title = "Exporter en script PowerShell";
        return WorkAsync(title, async () =>
        {
            var mode = HasSensitiveFiles ? SensitiveMode : SensitiveContentMode.AskAtLaunch;
            if (Plan is not { } plan
                || (plan.HasErrors && !_dialogs.Confirm(
                    title,
                    "Le plan contient des erreurs : le script refusera de démarrer, sauf avec le paramètre -AllowPlanErrors.\n\nExporter quand même ?"))
                || (mode != SensitiveContentMode.AskAtLaunch && !_dialogs.Confirm(
                    title,
                    (mode == SensitiveContentMode.InsideScript
                        ? "Les mots de passe seront lisibles par toute personne qui ouvre le script."
                        : "Les mots de passe seront écrits en clair dans un dossier, à côté du script.")
                    + " Limitez l'accès à cet emplacement et supprimez les fichiers après usage.\n\nExporter les mots de passe ?",
                    isDanger: true)))
            {
                return;
            }

            if (_dialogs.SaveFile(title, "Script PowerShell (*.ps1)|*.ps1", FileName(".ps1"), _build.Layout.OutputDirectory) is not { Length: > 0 } path)
            {
                return;
            }

            if (mode != SensitiveContentMode.AskAtLaunch)
            {
                // Les contenus sensibles demandent les vrais mots de passe.
                using (_busy.Begin("Construction du plan…"))
                {
                    plan = await _build.CreatePlanAsync(CreateRequest());
                }

                HasPromptedSecrets = _build.HasPromptedSecrets;
            }

            var folder = mode == SensitiveContentMode.SeparateFolder ? Path.ChangeExtension(path, null) + "-secrets" : null;
            using (_busy.Begin("Export du script…"))
            {
                await Task.Run(() =>
                {
                    _build.ExportScriptToFile(plan, path, new ScriptExportOptions { IncludeSensitiveContent = mode == SensitiveContentMode.InsideScript });
                    if (folder is not null)
                    {
                        BuildService.WriteSensitiveContentFiles(plan, folder);
                    }
                });
            }

            ExportedScript = new ExportedScript(
                path,
                "powershell.exe -NoProfile -ExecutionPolicy Bypass -File " + CommandLine.QuoteAlways(path)
                    + (folder is null ? string.Empty : " -SensitiveContentDirectory " + CommandLine.QuoteAlways(folder)),
                folder,
                mode == SensitiveContentMode.AskAtLaunch && HasSensitiveFiles
                    ? $"{FinishText.Count(SensitiveFiles.Count, "fichier sensible n'est pas dans le script", "fichiers sensibles ne sont pas dans le script")} : il faudra les fournir au lancement, au clavier ou avec -SensitiveContentDirectory."
                    : null);
            _log.Success($"Script exporté : {path}");
        });
    }

    [RelayCommand]
    private void CopyLaunchLine()
    {
        if (ExportedScript is { } script)
        {
            Copy(script.LaunchCommand);
        }
    }

    [RelayCommand]
    private void ShowScript()
    {
        if (ExportedScript is { } script)
        {
            Open("Script PowerShell", () => _shell.ShowInFolder(script.Path));
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Résultat
    // ---------------------------------------------------------------------------------------------------------------

    [RelayCommand]
    private void OpenOutputDirectory() => OpenFolder("Dossier de sortie", (Run?.Plan.Layout ?? _build.Layout).OutputDirectory);

    [RelayCommand]
    private void OpenLogDirectory() => OpenFolder("Dossier des journaux", _build.Layout.LogDirectory);

    private void OpenFolder(string title, string folder)
    {
        if (_files.DirectoryExists(folder))
        {
            Open(title, () => _shell.OpenFolder(folder));
        }
        else
        {
            _dialogs.ShowInfo(title, $"Ce dossier n'existe pas encore :\n{folder}");
        }
    }

    [RelayCommand]
    private void OpenLog(string? path)
    {
        if (!string.IsNullOrEmpty(path))
        {
            Open("Journal", () => _shell.OpenFile(path));
        }
    }

    [RelayCommand]
    private void ShowArtifact(ArtifactRow? artifact)
    {
        if (artifact is not null)
        {
            Open(artifact.Label, () => _shell.ShowInFolder(artifact.Path));
        }
    }

    [RelayCommand]
    private void CopyOutput()
    {
        if (Run is { Output.Count: > 0 } run)
        {
            Copy(string.Join(Environment.NewLine, run.Output.Select(l => l.Text)));
        }
    }

    partial void OnModifyMediaInPlaceChanged(bool value)
    {
        if (_isActive)
        {
            _ = CheckAsync();
        }
    }

    partial void OnShowCommandsChanged(bool value) => _ = ShowPlanAsync();

    private void OnPresetReplaced()
    {
        Summary = PresetSummary.Describe(Session.Preset);
        ExportedScript = null;
        if (_isActive)
        {
            _ = CheckAsync();
        }
        else
        {
            // Le plan de l'ancien preset ne doit pas pouvoir être lancé ; la page le reconstruit quand elle s'affiche.
            _planError = null;
            Plan = null;
            PlanRows = [];
            IssueGroups = [];
            UpdateHeadline();
        }
    }

    /// <summary>
    /// Vérifie le preset et construit le plan d'aperçu. Une nouvelle vérification remplace celle qui est en cours ; aucune
    /// exception n'en sort.
    /// </summary>
    private async Task CheckAsync()
    {
        _checking?.Cancel();
        var checking = new CancellationTokenSource();
        _checking = checking;
        IsChecking = true;
        UpdateHeadline();
        Summary = PresetSummary.Describe(Session.Preset);
        HasPromptedSecrets = _build.HasPromptedSecrets;

        BuildPlan? plan = null;
        IReadOnlyList<ValidationIssue> issues = [];
        string? error = null;
        try
        {
            var request = CreateRequest();
            ShowPreconditions(_preconditions.Check(request));
            if (request is null)
            {
                issues = PresetValidator.Validate(Session.Preset, PresetValidationContexts.FromCatalogs());
            }
            else
            {
                plan = await _build.CreatePlanAsync(request, preview: true, checking.Token);
                issues = plan.Issues;
            }
        }
        catch (OperationCanceledException) when (checking.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = ex.Message;
        }

        if (!ReferenceEquals(checking, _checking))
        {
            return;
        }

        if (error is not null)
        {
            _log.Error($"Le plan n'a pas pu être construit : {error}");
        }

        _planError = error;
        Plan = plan;
        SensitiveFiles = plan is null ? [] : BuildService.GetSensitiveParameters(plan);
        IssueGroups = GroupIssues(issues, plan is null ? SecretMasker.Default : BuildService.GetMasker(plan));
        await ShowPlanAsync();
        if (ReferenceEquals(checking, _checking))
        {
            IsChecking = false;
            UpdateHeadline();
        }
    }

    private void ShowPreconditions(IReadOnlyList<Precondition> preconditions) =>
        PreconditionRows = preconditions.Select(p => new PreconditionRow(p)).ToList();

    /// <summary>Décrit le plan (hors du thread de l'interface : les scripts font des milliers de lignes) en gardant l'étape choisie.</summary>
    private async Task ShowPlanAsync()
    {
        var (plan, showCommands) = (Plan, ShowCommands);
        IReadOnlyList<PlanRow> rows = [];
        try
        {
            rows = plan is null ? [] : await Task.Run(() => PlanOutline.Describe(plan, showCommands));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Error($"Le plan n'a pas pu être affiché : {ex.Message}");
        }

        if (!ReferenceEquals(plan, Plan) || showCommands != ShowCommands)
        {
            return;
        }

        var selected = SelectedPlanRow?.Number ?? 0;
        PlanRows = rows;
        SelectedPlanRow = rows.FirstOrDefault(r => r.Number == selected) ?? rows.FirstOrDefault();
    }

    private static IReadOnlyList<IssueGroup> GroupIssues(IEnumerable<ValidationIssue> issues, SecretMasker masker) =>
        issues
            .Select(i => new IssueRow(i.Severity, i.Code, masker.Apply(i.Message), IssuePages.Find(i)))
            .Distinct()
            .GroupBy(i => i.Severity)
            .OrderByDescending(g => g.Key)
            .Select(g => new IssueGroup(
                g.Key,
                g.Key switch
                {
                    IssueSeverity.Error => FinishText.Count(g.Count(), "erreur"),
                    IssueSeverity.Warning => FinishText.Count(g.Count(), "avertissement"),
                    _ => FinishText.Count(g.Count(), "information"),
                },
                g.ToList()))
            .ToList();

    private void UpdateHeadline()
    {
        var errors = CountIssues(IssueSeverity.Error);
        var warnings = CountIssues(IssueSeverity.Warning);
        var missing = PreconditionRows.FirstOrDefault(p => p.Status == PreconditionStatus.Missing);
        (Readiness, Headline, HeadlineDetails) = this switch
        {
            { IsChecking: true } => (ApplyReadiness.Checking, "Vérification en cours…", "Lecture du preset, de la source et des fichiers à intégrer."),
            _ when _planError is { } error => (ApplyReadiness.Blocked, "Le plan n'a pas pu être construit", error),
            { Plan: null } => (ApplyReadiness.Incomplete, "Aucune source choisie", "Choisissez l'ISO, le dossier de support ou le fichier image à personnaliser."),
            _ when errors > 0 => (
                ApplyReadiness.Blocked,
                $"{FinishText.Count(errors, "erreur")} à corriger",
                "Le plan ne peut être ni simulé ni exécuté tant qu'il contient des erreurs."),
            _ when missing is not null => (ApplyReadiness.Incomplete, "Simulation possible, exécution impossible pour l'instant", missing.Text),
            { Plan: { } plan } => (
                warnings > 0 ? ApplyReadiness.Attention : ApplyReadiness.Ready,
                "Prêt à appliquer",
                warnings > 0
                    ? $"{PlanOutline.StepCount(plan)}. {FinishText.Count(warnings, "avertissement")} à lire avant de lancer."
                    : $"{PlanOutline.StepCount(plan)}. Aucun problème trouvé."),
        };
        ApplyCommand.NotifyCanExecuteChanged();
        SimulateCommand.NotifyCanExecuteChanged();
    }

    private int CountIssues(IssueSeverity severity) => IssueGroups.FirstOrDefault(g => g.Severity == severity)?.Issues.Count ?? 0;

    /// <summary>Demande de construction de la page, ou null sans source.</summary>
    private BuildRequest? CreateRequest()
    {
        if (string.IsNullOrWhiteSpace(Session.SourcePath))
        {
            CanModifyMediaInPlace = false;
            return null;
        }

        var request = _build.CreateRequest();
        CanModifyMediaInPlace = request.ResolveSourceKind() == SourceKind.MediaFolder
            && !WinPath.EqualsPath(request.SourcePath, _build.Layout.MediaDirectory);
        request.CopySourceToWorkspace = !(CanModifyMediaInPlace && ModifyMediaInPlace);
        return request;
    }

    /// <summary>Fichiers que l'exécution doit produire, et si la source elle-même est modifiée.</summary>
    private (IReadOnlyList<RunArtifact> Artifacts, bool IsInPlace) DescribeOutput(BuildRequest request)
    {
        var context = _build.CreateContext(request);
        var image = ImagePlanner.DescribeFinalInstallImage(context);
        var artifacts = new List<RunArtifact> { new("Image d'installation", image.Path) };
        if (Session.Preset.Output.CreateIso && context.MediaRoot is not null && IsoOutputPath.Resolve(context).Path is { } iso)
        {
            artifacts.Add(new RunArtifact("ISO", iso));
        }

        var isInPlace = WinPath.EqualsPath(image.WorkingImagePath, request.SourcePath)
            || (CanModifyMediaInPlace && !request.CopySourceToWorkspace);
        return (artifacts, isInPlace);
    }

    private string ConfirmationText(BuildPlan plan, bool isInPlace)
    {
        var source = PreconditionRows.FirstOrDefault()?.Text ?? Session.SourcePath;
        var text = new StringBuilder($"Appliquer « {Session.Preset.Name} » à cette source ?\n{source}\n\n{PlanOutline.StepCount(plan)}. Cela peut prendre plus d'une heure.");
        if (isInPlace)
        {
            text.Append("\n\nLa source est modifiée sur place : gardez-en une copie.");
        }

        if (plan.Issues.Count(i => i.Severity == IssueSeverity.Warning) is > 0 and var warnings)
        {
            text.Append($"\n\n{FinishText.Count(warnings, "avertissement")} à lire dans l'onglet « Vérification ».");
        }

        return text.ToString();
    }

    /// <summary>Dernier contrôle avant une exécution réelle : prérequis, puis images laissées montées par une exécution interrompue.</summary>
    private async Task<bool> PrepareHostAsync(string title, IReadOnlyList<Precondition> preconditions, WorkspaceLayout layout)
    {
        if (preconditions.FirstOrDefault(p => p.Status == PreconditionStatus.Missing) is { } missing)
        {
            _dialogs.ShowWarning(title, missing.Text);
            return false;
        }

        using var busy = _busy.Begin("Recherche d'images restées montées…");
        IReadOnlyList<MountedImageInfo> leftovers;
        try
        {
            leftovers = await _preconditions.FindLeftoverMountsAsync(layout);
        }
        catch (DismException ex)
        {
            // Le montage lui-même donnera une erreur claire si DISM ne fonctionne pas.
            _log.Warning($"Les images montées n'ont pas pu être listées : {ex.Message}");
            return true;
        }

        if (leftovers.Count == 0)
        {
            return true;
        }

        var list = string.Join("\n", leftovers.Select(m => "• " + m.MountDir));
        if (!_dialogs.Confirm(
            title,
            $"Des images sont restées montées après une exécution ou une session interrompue :\n{list}\n\nLes démonter sans enregistrer, puis continuer ?",
            isDanger: true))
        {
            return false;
        }

        // Winre.wim est monté depuis l'édition montée : il doit être démonté avant elle.
        foreach (var image in leftovers.OrderByDescending(m => leftovers.Any(o => !ReferenceEquals(o, m) && WinPath.IsUnder(m.ImageFile, o.MountDir))))
        {
            _busy.Report(null, $"Démontage de {image.MountDir}…");
            await _dism.UnmountAsync(image.MountDir, commit: false);
            _log.Info($"Image démontée sans enregistrer : {image.MountDir}");
        }

        return true;
    }

    private async Task UnmountAsync()
    {
        if (Session.Mounted is not { } mounted)
        {
            await CheckAsync();
            return;
        }

        if (!mounted.ReadOnly && !_dialogs.Confirm(
            "Démonter l'image",
            $"{mounted.DisplayName} est montée en écriture. Les modifications non enregistrées seront perdues ; pour les garder, enregistrez-les d'abord sur la page Source.\n\nDémonter sans enregistrer ?",
            isDanger: true))
        {
            return;
        }

        using (_busy.Begin($"Démontage de {mounted.DisplayName}…"))
        {
            await _dism.UnmountAsync(mounted.MountDirectory, commit: false, new Progress<double>(p => _busy.Report(p)));
        }

        Session.Mounted = null;
        _log.Success($"Image démontée : {mounted.DisplayName}");
        await CheckAsync();
    }

    /// <summary>Exécute une commande de la page : une seule à la fois, erreurs journalisées et affichées.</summary>
    private async Task WorkAsync(string title, Func<Task> action)
    {
        if (IsWorking)
        {
            return;
        }

        IsWorking = true;
        try
        {
            await action();
        }
        catch (OperationCanceledException ex)
        {
            _log.Info($"{title} : {ex.Message}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var message = ex is DismException { Explanation: { Length: > 0 } explanation } ? $"{ex.Message}\n\n{explanation}" : ex.Message;
            _log.Error($"{title} : {ex.Message}");
            _dialogs.ShowError(title, message);
        }
        finally
        {
            IsWorking = false;
        }
    }

    private void Open(string title, Action open)
    {
        try
        {
            open();
        }
        catch (InvalidOperationException ex)
        {
            _dialogs.ShowError(title, ex.Message);
        }
    }

    private void Copy(string text)
    {
        try
        {
            _clipboard.SetText(text);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Le presse-papiers est parfois verrouillé par une autre application (bureau à distance, gestionnaire de mots de passe).
            _dialogs.ShowWarning("Copier", $"Le presse-papiers n'est pas disponible : {ex.Message}");
        }
    }

    private string FileName(string suffix) => IsoOutputPath.SanitizeFileName(Session.Preset.Name) + suffix;

    private static string Bullets(BuildPlan plan, IssueSeverity severity)
    {
        var masker = BuildService.GetMasker(plan);
        var messages = plan.Issues.Where(i => i.Severity == severity).Select(i => "• " + masker.Apply(i.Message)).Distinct().ToList();
        return string.Join("\n", messages.Take(5)) + (messages.Count > 5 ? $"\n… et {messages.Count - 5} autres." : string.Empty);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Suivi de l'exécution
    // ---------------------------------------------------------------------------------------------------------------

    private void OnRunsChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlanRunService.Current):
                ObserveRun();

                // Vrai aussi pour une exécution lancée depuis la page « Sortie ».
                SelectedTab = RunTab;
                break;
            case nameof(PlanRunService.IsRunning):
                OnPropertyChanged(nameof(IsRunning));
                ApplyCommand.NotifyCanExecuteChanged();
                SimulateCommand.NotifyCanExecuteChanged();
                ResumeCommand.NotifyCanExecuteChanged();
                CancelRunCommand.NotifyCanExecuteChanged();
                if (!_runs.IsRunning && _isActive)
                {
                    // L'exécution a changé les fichiers (support copié, ISO créée) : la vérification n'est plus à jour.
                    _ = CheckAsync();
                }

                break;
        }
    }

    private void ObserveRun()
    {
        if (_observedRun is not null)
        {
            _observedRun.PropertyChanged -= OnRunChanged;
        }

        _observedRun = _runs.Current;
        if (_observedRun is not null)
        {
            _observedRun.PropertyChanged += OnRunChanged;
        }

        OnPropertyChanged(nameof(Run));
        OnRunStateChanged();
    }

    private void OnRunChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlanRun.State):
            case nameof(PlanRun.ResumeStep):
                OnRunStateChanged();
                break;
            case nameof(PlanRun.CanCancel):
                CancelRunCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(CancelNote));
                break;
        }
    }

    private void OnRunStateChanged()
    {
        Artifacts = Run is { IsSimulation: false, State: PlanRunState.Succeeded or PlanRunState.SucceededWithWarnings or PlanRunState.CompletedWithErrors } run
            ? run.Options.Artifacts.Select(a => new ArtifactRow(a.Label, a.Path, _files.FileExists(a.Path))).ToList()
            : [];
        OnPropertyChanged(nameof(Artifacts));
        OnPropertyChanged(nameof(HasResult));
        OnPropertyChanged(nameof(ResultText));
        OnPropertyChanged(nameof(ResultHint));
        OnPropertyChanged(nameof(ResumeText));
        OnPropertyChanged(nameof(CancelNote));
        ResumeCommand.NotifyCanExecuteChanged();
        CancelRunCommand.NotifyCanExecuteChanged();
    }
}
