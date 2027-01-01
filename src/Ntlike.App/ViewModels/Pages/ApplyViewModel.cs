using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Source;
using Ntlike.App.Services.Usb;
using Ntlike.App.ViewModels.Conversion;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Conversion;
using Ntlike.Core.Dism;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Media;
using Ntlike.Core.Media.Usb;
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
    public const int ScriptTab = 2;
    public const int RunTab = 3;
    public const int HistoryTab = 4;
    public const int QueueTab = 5;

    private readonly BuildService _build;
    private readonly PlanRunService _runs;
    private readonly ExecutionPreconditions _preconditions;
    private readonly IDismService _dism;
    private readonly IFileSystem _files;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly IClipboardService _clipboard;
    private readonly IToolStatusProvider _tools;
    private readonly BusyService _busy;
    private readonly ActivityLog _log;
    private readonly IMessenger _messenger;
    private readonly IUsbKeyDialog _usbKey;
    private readonly StoppedBuildOpener? _opener;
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
        IToolStatusProvider tools,
        BusyService busy,
        ActivityLog log,
        IMessenger messenger,
        IUsbKeyDialog? usbKey = null,
        StoppedBuildOpener? opener = null,
        TrialService? trials = null,
        BuildQueueViewModel? queue = null,
        ICompositions? compositions = null,
        CompositionRunner? composer = null)
        : base(session)
    {
        (_compositions, _composer) = (compositions, composer);
        Queue = queue;
        if (queue is not null)
        {
            queue.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(BuildQueueViewModel.IsRunning))
                {
                    ApplyCommand.NotifyCanExecuteChanged();
                    SimulateCommand.NotifyCanExecuteChanged();
                    if (!queue.IsRunning && _isActive)
                    {
                        _ = RefreshAsync();
                    }
                }
            };
        }

        _build = build;
        _runs = runs;
        _preconditions = preconditions;
        _dism = dism;
        _files = files;
        _dialogs = dialogs;
        _shell = shell;
        _clipboard = clipboard;
        _tools = tools;
        _busy = busy;
        _log = log;
        _messenger = messenger;
        _usbKey = usbKey ?? new NoUsbKeyDialog();
        _opener = opener;
        _trials = trials;
        if (trials is not null)
        {
            trials.Changed += (_, _) => _ = RefreshBuildsAsync();
        }

        _summary = PresetSummary.Describe(session.Preset);
        session.PresetReplaced += (_, _) => OnPresetReplaced();
        runs.PropertyChanged += OnRunsChanged;
        ObserveRun();
        UpdateHeadline();
    }

    public override string Title => "Appliquer";

    public override string Glyph => "\uE768";

    public override NavGroup Group => NavGroup.Finish;

    public override PageSystems Systems => PageSystems.All;

    public override int Order => 40;

    /// <summary>Onglet affiché (<see cref="CheckTab"/>, <see cref="PlanTab"/>, <see cref="ScriptTab"/>, <see cref="RunTab"/>,
    /// <see cref="HistoryTab"/>).</summary>
    [ObservableProperty]
    private int _selectedTab;

    // ---------------------------------------------------------------------------------------------------------------
    // En-tête
    // ---------------------------------------------------------------------------------------------------------------

    [ObservableProperty]
    private ApplyReadiness _readiness;

    [ObservableProperty]
    private string _headline = string.Empty;

    /// <summary>Taille du plan ou raison du blocage ; null s'il n'y a rien à ajouter.</summary>
    [ObservableProperty]
    private string? _headlineDetails;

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
    [NotifyCanExecuteChangedFor(nameof(ResumeBuildCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResumeRowCommand))]
    [NotifyCanExecuteChangedFor(nameof(AbandonBuildCommand))]
    private bool _isWorking;

    // ---------------------------------------------------------------------------------------------------------------
    // Vérification
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>Ce que fera le preset, page par page.</summary>
    [ObservableProperty]
    private IReadOnlyList<PresetSummaryLine> _summary;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreconditionIssues))]
    [NotifyPropertyChangedFor(nameof(HasProblems))]
    private IReadOnlyList<PreconditionRow> _preconditionRows = [];

    /// <summary>
    /// Prérequis à régler ; les autres ne sont pas annoncés, ni l'image montée en lecture seule, que l'exécution démonte sans
    /// rien perdre.
    /// </summary>
    public IReadOnlyList<PreconditionRow> PreconditionIssues => PreconditionRows
        .Where(p => p.Status != PreconditionStatus.Ok && !(p.Item.Action == PreconditionAction.Unmount && Session.Mounted is not { ReadOnly: false }))
        .ToList();

    /// <summary>Problèmes du preset et du plan, du plus grave au moins grave.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblems))]
    private IReadOnlyList<IssueGroup> _issueGroups = [];

    /// <summary>Quelque chose est à lire ou à régler avant de lancer.</summary>
    public bool HasProblems => IssueGroups.Count > 0 || PreconditionIssues.Count > 0;

    /// <summary>Continue avec l'étape suivante quand une étape échoue.</summary>
    [ObservableProperty]
    private bool _continueOnError;

    /// <summary>Modifie le dossier de support sans le copier dans l'espace de travail ; vaut pour cette session seulement.</summary>
    [ObservableProperty]
    private bool _modifyMediaInPlace;

    /// <summary>La source est un dossier de support, qui peut être modifié sur place.</summary>
    [ObservableProperty]
    private bool _canModifyMediaInPlace;

    /// <summary>Traite WinRE dans chaque édition au lieu de le traiter une fois puis de le recopier ; vaut pour cette session seulement.</summary>
    [ObservableProperty]
    private bool _serviceWinREPerEdition;

    /// <summary>WinRE est traité pour plusieurs éditions.</summary>
    [ObservableProperty]
    private bool _canServiceWinREPerEdition;

    /// <summary>Des mots de passe ont été saisis : ils ne sont plus demandés jusqu'à la fermeture.</summary>
    [ObservableProperty]
    private bool _hasPromptedSecrets;

    // ---------------------------------------------------------------------------------------------------------------
    // Plan
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>Plan d'aperçu ; null sans source ou si sa construction a échoué.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlan))]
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

    private static readonly IReadOnlyList<Choice<SensitiveContentMode>> WindowsSensitiveModes =
    [
        new(SensitiveContentMode.AskAtLaunch, "Demandés au lancement", "Au clavier, ou lus dans -SensitiveContentDirectory"),
        new(SensitiveContentMode.SeparateFolder, "Dans un dossier à côté du script", "En clair : limitez l'accès à ce dossier."),
        new(SensitiveContentMode.InsideScript, "Dans le script", "Encodés, pas chiffrés : limitez l'accès au script."),
    ];

    /// <summary>Un script bash ne contient jamais de secret.</summary>
    private static readonly IReadOnlyList<Choice<SensitiveContentMode>> LinuxSensitiveModes =
    [
        new(SensitiveContentMode.AskAtLaunch, "Demandés au lancement", "Au clavier, ou lus dans le dossier de --secrets"),
        new(SensitiveContentMode.SeparateFolder, "Dans un dossier à côté du script", "En clair : limitez l'accès à ce dossier."),
    ];

    [ObservableProperty]
    private IReadOnlyList<Choice<SensitiveContentMode>> _sensitiveModes = WindowsSensitiveModes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SensitiveModeDescription))]
    [NotifyPropertyChangedFor(nameof(IsSensitiveModeRisky))]
    private SensitiveContentMode _sensitiveMode;

    /// <summary>Précision du choix ; un risque est affiché, le reste n'est qu'en infobulle.</summary>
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

    /// <summary>Ce qui reste à faire après l'exécution, ou null.</summary>
    public string? ResultWarning => Run is { IsRunning: false, Result.RollbackErrors.Count: > 0 }
        ? "Une image est peut-être restée montée : à démonter dans l'espace de travail."
        : null;

    /// <summary>
    /// Étape choisie dans la liste : l'étape en cours pendant l'exécution, puis celle où l'utilisateur veut reprendre.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResumeText))]
    [NotifyCanExecuteChangedFor(nameof(ResumeCommand))]
    private RunStep? _selectedRunStep;

    public string? ResumeText => ResumeStep is { } step ? $"Reprendre à l'étape {step.Number}" : null;

    /// <summary>
    /// Étape de reprise : celle que propose le moteur, ou celle que l'utilisateur a choisie. Une étape qui demande une image
    /// montée est ramenée au montage : l'image a été démontée à la fin de l'exécution.
    /// </summary>
    private RunStep? ResumeStep
    {
        get
        {
            if (Run is not { IsRunning: false, IsSimulation: false } run)
            {
                return null;
            }

            if (SelectedRunStep is not { } selected
                || !run.Steps.Contains(selected)
                || (run.ResumeStep is not null && ReferenceEquals(selected, run.CurrentStep)))
            {
                return run.ResumeStep;
            }

            var id = PlanScopes.SafeResumeStepId(run.Plan, selected.Step.Id);
            return run.Steps.FirstOrDefault(s => string.Equals(s.Step.Id, id, StringComparison.Ordinal));
        }
    }

    /// <summary>Montre la sortie des commandes à côté des étapes.</summary>
    [ObservableProperty]
    private bool _showOutput;

    /// <summary>Fichiers produits par la dernière exécution, si elle est allée à son terme.</summary>
    public IReadOnlyList<ArtifactRow> Artifacts { get; private set; } = [];

    /// <summary>Exécutions terminées de cette session, la plus récente d'abord.</summary>
    public ObservableCollection<PlanRunSummary> History => _runs.History;

    /// <summary>Constructions à faire l'une après l'autre.</summary>
    public BuildQueueViewModel? Queue { get; }

    private bool CanLaunch => !IsChecking && !IsWorking && !IsRunning && Queue is not { IsRunning: true } && Plan is { Steps.Count: > 0 };

    private bool CanApply => CanLaunch && PreconditionRows.All(p => !IsBlocking(p.Item));

    private bool CanResume => !IsWorking && !IsRunning && ResumeStep is not null;

    private bool CanCancelRun => Run is { CanCancel: true } && IsRunning;

    private bool CanExport => !IsChecking && !IsWorking && Plan is not null;

    public override Task OnActivatedAsync()
    {
        _isActive = true;
        Queue?.Reload();
        return Task.WhenAll(CheckAsync(), RefreshBuildsAsync());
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
    private Task RefreshAsync() => Task.WhenAll(CheckAsync(), RefreshBuildsAsync());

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
        switch (row?.Item.Action)
        {
            case PreconditionAction.Unmount:
                await WorkAsync("Démonter l'image", async () =>
                {
                    if (await UnmountAsync())
                    {
                        await CheckAsync();
                    }
                });
                break;
            case PreconditionAction.RestartElevated:
                ElevatedRestart.Run(Session, _tools, _dialogs, _log);
                break;
            default:
                GoTo(row?.Item.Page?.PageTypeName);
                break;
        }
    }

    /// <summary>Oublie les mots de passe saisis (faute de frappe, autre compte) : ils seront redemandés.</summary>
    [RelayCommand]
    private void ForgetPromptedSecrets()
    {
        _build.ForgetPromptedSecrets();
        HasPromptedSecrets = false;
        _log.Info("Mots de passe saisis oubliés.");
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
            if (CreateRequest() is not { } request || !await LeaveInterruptedAsync(title))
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

            var (artifacts, isInPlace, media) = DescribeOutput(request);
            BuildPlan plan;
            var cancellation = new CancellationTokenSource();
            using (_busy.Begin("Construction du plan…", cancellation))
            {
                plan = await _build.CreatePlanAsync(request, cancellationToken: cancellation.Token);
            }

            HasPromptedSecrets = _build.HasPromptedSecrets;
            if (ConfirmRun(title, plan, isInPlace, artifacts))
            {
                await _runs.RunAsync(plan, new PlanRunOptions
                {
                    ContinueOnError = ContinueOnError,
                    AllowPlanWithErrors = plan.HasErrors,
                    Artifacts = artifacts,
                    MediaFolder = media,
                });
            }
            else
            {
                // Le plan réel peut avoir d'autres problèmes que l'aperçu : la page montre les derniers.
                SelectedTab = CheckTab;
                await CheckAsync();
            }
        });
    }

    /// <summary>Déroule toutes les étapes sans rien modifier.</summary>
    [RelayCommand(CanExecute = nameof(CanLaunch))]
    private Task SimulateAsync() => WorkAsync("Simuler", async () =>
    {
        if (Plan is { } plan)
        {
            await _runs.RunAsync(plan, new PlanRunOptions { WhatIf = true, ContinueOnError = ContinueOnError, AllowPlanWithErrors = plan.HasErrors });
        }
    });

    /// <summary>Reprend le même plan à l'étape proposée ou choisie, même si le preset a changé depuis.</summary>
    [RelayCommand(CanExecute = nameof(CanResume))]
    private Task ResumeAsync()
    {
        const string title = "Reprendre l'exécution";
        return WorkAsync(title, async () =>
        {
            if (ResumeStep is { } step && Run is { } run && await PrepareHostAsync(title, _preconditions.CheckResume(CreateRequest()), run.Plan.Layout))
            {
                // Sans autre choix, le journal sait ce qu'un point de reprise a gardé.
                if (ReferenceEquals(step, run.ResumeStep) && await FindStoppedAsync(run.Plan) is { } resume)
                {
                    if (ConfirmResume(title, run.Plan, resume))
                    {
                        await _runs.RunAsync(run.Plan, run.Options with { Resume = resume, StartAtStepId = null, ContinueOnError = ContinueOnError });
                    }

                    return;
                }

                if (await ConfirmStartAsync(title, run, step))
                {
                    await _runs.RunAsync(run.Plan, run.Options with { Resume = null, StartAtStepId = step.Step.Id, ContinueOnError = ContinueOnError });
                }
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
                    "Annuler l'exécution ?\n" + (UsbKeyPlanner.IsUsbPlan(run.Plan) ? "La clé USB restera inachevée." : ConversionPlanner.IsConversion(run.Plan) ? "Le résultat inachevé sera effacé." : "Les modifications de l'image en cours seront perdues."),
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
    /// Écrit le script autonome. Par défaut il ne contient aucun mot de passe ; les deux autres choix, que la page
    /// signale comme risqués, les écrivent en clair.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private Task ExportScriptAsync()
    {
        var format = ScriptFormat.For(Session.Preset.System);
        var title = $"Exporter en script {format.Name}";
        return WorkAsync(title, async () =>
        {
            var mode = HasSensitiveFiles ? SensitiveMode : SensitiveContentMode.AskAtLaunch;
            if (Plan is not { } plan
                || _dialogs.SaveFile(title, format.Filter, FileName(format.Extension), _build.Layout.OutputDirectory) is not { Length: > 0 } path)
            {
                return;
            }

            var cancellation = new CancellationTokenSource();
            if (mode == SensitiveContentMode.AskAtLaunch && (Session.Preset.Updates.Online is { Enabled: true } || DriverPackResolver.IsRequested(Session.Preset)))
            {
                // Le script désigne des fichiers : les mises à jour en ligne et les packs de pilotes doivent être là.
                using (_busy.Begin("Téléchargements…", cancellation))
                {
                    await _build.DownloadOnlineUpdatesAsync(cancellation.Token);
                    plan = await _build.CreatePlanAsync(CreateRequest(), preview: true, cancellation.Token);
                }
            }
            else if (mode != SensitiveContentMode.AskAtLaunch)
            {
                // Les contenus sensibles demandent les vrais mots de passe.
                using (_busy.Begin("Construction du plan…", cancellation))
                {
                    plan = await _build.CreatePlanAsync(CreateRequest(), cancellationToken: cancellation.Token);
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

            ExportedScript = new ExportedScript(path, _build.ScriptCommand(plan, path, folder), folder, NeedsAdministrator: plan.System != PresetSystem.Linux);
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
            Open("Script", () => _shell.ShowInFolder(script.Path));
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Résultat
    // ---------------------------------------------------------------------------------------------------------------

    [RelayCommand]
    private void OpenOutputDirectory() => OpenFolder("Dossier de sortie", (Run?.Plan.Layout ?? _build.Layout).OutputDirectory);

    /// <summary>ISO ou support que l'exécution a produit, à mettre sur une clé USB ; null s'il n'y en a pas.</summary>
    public string? UsbSource => Run is { IsSimulation: false, State: PlanRunState.Succeeded or PlanRunState.SucceededWithWarnings } run
        ? run.Options.MediaFolder is { } media && _files.DirectoryExists(media)
            ? media
            : run.Options.Artifacts.Select(a => a.Path).FirstOrDefault(p => p.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) && _files.FileExists(p))
        : null;

    [RelayCommand]
    private void CreateUsbKey() => _usbKey.Show(UsbSource);

    [RelayCommand]
    private void OpenLogDirectory() => OpenFolder("Dossier des journaux", _build.Layout.LogDirectory);

    private void OpenFolder(string title, string folder)
    {
        Open(title, () =>
        {
            _files.CreateDirectory(folder);
            _shell.OpenFolder(folder);
        });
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

    partial void OnModifyMediaInPlaceChanged(bool value) => OnRunChoiceChanged();

    partial void OnServiceWinREPerEditionChanged(bool value) => OnRunChoiceChanged();

    private void OnRunChoiceChanged()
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
        OnBuildOptionsChanged();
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
        ShowSensitiveModes();
        SensitiveFiles = plan is null ? [] : BuildService.GetSensitiveParameters(plan);
        IssueGroups = GroupIssues(issues, plan is null ? SecretMasker.Default : BuildService.GetMasker(plan));
        await ShowPlanAsync();
        if (ReferenceEquals(checking, _checking))
        {
            IsChecking = false;
            UpdateHeadline();
        }
    }

    private void ShowSensitiveModes()
    {
        var modes = Session.Preset.System == PresetSystem.Linux ? LinuxSensitiveModes : WindowsSensitiveModes;
        if (ReferenceEquals(modes, SensitiveModes))
        {
            return;
        }

        // La liste déroulante perd sa sélection en changeant de choix : le mode est redonné après eux.
        var mode = modes.Any(m => m.Value == SensitiveMode) ? SensitiveMode : SensitiveContentMode.AskAtLaunch;
        SensitiveModes = modes;
        SensitiveMode = mode;
        OnPropertyChanged(nameof(SensitiveMode));
        OnPropertyChanged(nameof(SensitiveModeDescription));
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
            .Select(i => new IssueRow(i.Severity, i.Code, masker.Apply(i.Message), i.Detail is { Length: > 0 } detail ? masker.Apply(detail) : null, IssuePages.Find(i)))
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
        var missing = PreconditionRows.FirstOrDefault(p => IsBlocking(p.Item));
        (Readiness, Headline, HeadlineDetails) = this switch
        {
            { IsChecking: true } => (ApplyReadiness.Checking, "Vérification…", null),
            _ when _planError is { } error => (ApplyReadiness.Blocked, "Le plan n'a pas pu être construit", error),
            { Plan: null } => (ApplyReadiness.Incomplete, "Aucune source", null),
            { Plan: { } plan } => (
                missing is not null ? ApplyReadiness.Incomplete
                    : errors > 0 ? ApplyReadiness.Blocked
                    : warnings > 0 ? ApplyReadiness.Attention
                    : ApplyReadiness.Ready,
                missing is not null ? "Exécution impossible"
                    : errors > 0 ? FinishText.Count(errors, "erreur")
                    : warnings > 0 ? FinishText.Count(warnings, "avertissement")
                    : "Prêt",
                (string?)PlanOutline.StepCount(plan)),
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
            CanServiceWinREPerEdition = false;
            return null;
        }

        var request = _build.CreateRequest();
        CanModifyMediaInPlace = request.ResolveSourceKind() == SourceKind.MediaFolder
            && !WinPath.EqualsPath(request.SourcePath, _build.Layout.MediaDirectory);
        request.CopySourceToWorkspace = !(CanModifyMediaInPlace && ModifyMediaInPlace);
        CanServiceWinREPerEdition = Session.Preset.BootImage.ServiceWinRE && PlanBuilder.ResolveEditions(request).Count > 1;
        request.ServiceWinREPerEdition = CanServiceWinREPerEdition && ServiceWinREPerEdition;
        return request;
    }

    /// <summary>Fichiers que l'exécution doit produire, et si la source elle-même est modifiée.</summary>
    private (IReadOnlyList<RunArtifact> Artifacts, bool IsInPlace, string? MediaFolder) DescribeOutput(BuildRequest request)
    {
        var context = _build.CreateContext(request);
        List<RunArtifact> artifacts = [.. BuildOutputs.Of(context).Select(o => new RunArtifact(o.Label, o.Path))];
        if (request.LinuxImage is not null)
        {
            return (artifacts, false, null);
        }

        var isInPlace = WinPath.EqualsPath(ImagePlanner.DescribeFinalInstallImage(context).WorkingImagePath, request.SourcePath)
            || (CanModifyMediaInPlace && !request.CopySourceToWorkspace);
        return (artifacts, isInPlace, context.MediaRoot);
    }

    /// <summary>Une seule question, posée seulement si le plan contient des erreurs ou si un fichier existant est perdu.</summary>
    private bool ConfirmRun(string title, BuildPlan plan, bool isInPlace, IReadOnlyList<RunArtifact> artifacts)
    {
        var lines = Bullets(plan, IssueSeverity.Error);
        var errors = plan.Issues.Count(i => i.Severity == IssueSeverity.Error);
        if (isInPlace)
        {
            lines.Add("La source est modifiée sur place.");
        }

        // Le premier fichier d'un plan Windows est l'image de travail, que l'exécution prépare elle-même.
        lines.AddRange(artifacts.Skip(plan.System == PresetSystem.Windows ? 1 : 0).Where(a => _files.FileExists(a.Path)).Select(a => $"« {WinPath.GetFileName(a.Path)} » sera remplacé."));
        var question = $"Appliquer « {Session.Preset.Name} »{(errors > 0 ? $" malgré {FinishText.Count(errors, "erreur")}" : string.Empty)} ?";
        return lines.Count == 0 || _dialogs.Confirm(title, question + "\n" + string.Join("\n", lines), isDanger: true);
    }

    /// <summary>Dernier contrôle avant une exécution réelle : prérequis, puis images laissées montées par une exécution interrompue.</summary>
    private async Task<bool> PrepareHostAsync(string title, IReadOnlyList<Precondition> preconditions, WorkspaceLayout layout)
    {
        if (preconditions.FirstOrDefault(IsBlocking) is { } missing)
        {
            _dialogs.ShowWarning(title, $"{missing.Title} : {missing.Text}");
            return false;
        }

        if (preconditions.Any(p => p is { Status: PreconditionStatus.Missing, Action: PreconditionAction.Unmount }) && !await UnmountAsync())
        {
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

        if (!_dialogs.Confirm(
            title,
            $"Démonter {FinishText.Count(leftovers.Count, "ancien montage", "anciens montages")} ?\nLes modifications non enregistrées seront perdues.",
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

    /// <summary>Prérequis qu'un clic sur « Appliquer » ne règle pas ; l'image montée, elle, est démontée au lancement.</summary>
    private static bool IsBlocking(Precondition item) => item is { Status: PreconditionStatus.Missing, Action: not PreconditionAction.Unmount };

    /// <returns>Faux si l'utilisateur garde l'image montée.</returns>
    private async Task<bool> UnmountAsync()
    {
        if (Session.Mounted is not { Installed: null } mounted)
        {
            return true;
        }

        if (!mounted.ReadOnly && !_dialogs.Confirm(
            "Démonter l'image",
            $"Démonter {mounted.DisplayName} sans enregistrer ?\nSes modifications seront perdues.",
            isDanger: true))
        {
            return false;
        }

        using (_busy.Begin($"Démontage de {mounted.DisplayName}…"))
        {
            await _dism.UnmountAsync(mounted.MountDirectory, commit: false, new Progress<double>(p => _busy.Report(p)));
        }

        Session.Mounted = null;
        _log.Success($"Image démontée : {mounted.DisplayName}");
        return true;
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
            var message = ex is DismException { Explanation: { Length: > 0 } explanation } ? $"{ex.Message}\n{explanation}" : ex.Message;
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
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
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

    private static List<string> Bullets(BuildPlan plan, IssueSeverity severity)
    {
        const int max = 3;
        var masker = BuildService.GetMasker(plan);
        var messages = plan.Issues.Where(i => i.Severity == severity).Select(i => "• " + masker.Apply(i.Message)).Distinct().ToList();
        return messages.Count > max ? [.. messages.Take(max), $"• et {messages.Count - max} de plus"] : messages;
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

                // Vrai aussi pour une exécution lancée depuis la page « Sortie » ; la liste garde son onglet d'une construction à l'autre.
                if (Queue is not { IsRunning: true })
                {
                    SelectedTab = RunTab;
                }

                break;
            case nameof(PlanRunService.IsRunning):
                OnPropertyChanged(nameof(IsRunning));
                OnPropertyChanged(nameof(HasInterrupted));
                ResumeBuildCommand.NotifyCanExecuteChanged();
                ResumeRowCommand.NotifyCanExecuteChanged();
                AbandonBuildCommand.NotifyCanExecuteChanged();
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

        SelectedRunStep = _observedRun?.CurrentStep;
        OnPropertyChanged(nameof(Run));
        OnRunStateChanged();
    }

    private void OnRunChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlanRun.CurrentStep):
                SelectedRunStep = Run?.CurrentStep;
                break;
            case nameof(PlanRun.State):
            case nameof(PlanRun.ResumeStep):
                OnRunStateChanged();
                break;
            case nameof(PlanRun.CanCancel):
                CancelRunCommand.NotifyCanExecuteChanged();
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
        OnPropertyChanged(nameof(ResultWarning));
        OnPropertyChanged(nameof(ResumeText));
        OnPropertyChanged(nameof(UsbSource));
        if (Run is { IsRunning: false } finished)
        {
            _ = ShowFiguresAsync(finished);
            _ = RefreshBuildsAsync();
        }

        ResumeCommand.NotifyCanExecuteChanged();
        CancelRunCommand.NotifyCanExecuteChanged();
    }
}
