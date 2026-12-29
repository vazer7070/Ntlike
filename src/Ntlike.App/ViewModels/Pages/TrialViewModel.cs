using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Source;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Trials;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>
/// Essai : l'image construite est installée dans une machine virtuelle, sans personne, puis contrôlée d'après le preset. L'image n'est jamais
/// modifiée ; seules les machines créées par NTLike sont touchées.
/// </summary>
public sealed partial class TrialViewModel : PageViewModel
{
    /// <summary>Rang de l'onglet « Résultats ».</summary>
    public const int ResultsTab = 1;

    private const string HyperVFilter = "Images (*.iso;*.wim;*.esd;*.vhdx;*.vhd)|*.iso;*.wim;*.esd;*.vhdx;*.vhd|Tous les fichiers (*.*)|*.*";
    private const string QemuFilter = "Images (*.iso;*.qcow2;*.img;*.raw;*.vmdk;*.vdi;*.vhdx;*.vhd)|*.iso;*.qcow2;*.img;*.raw;*.vmdk;*.vdi;*.vhdx;*.vhd|Tous les fichiers (*.*)|*.*";

    private readonly TrialService _trials;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly IFileSystem _files;
    private readonly IToolStatusProvider _tools;
    private readonly IUiDispatcher _dispatcher;
    private readonly ActivityLog _log;
    private readonly TypedTexts _typed = new();
    private int _planning;
    private bool _imageChosen, _loadingImage;
    private int? _chosenEdition;
    private int _plannedEdition = 1;

    public TrialViewModel(ProjectSession session, TrialService trials, PageOperation operation, IDialogService dialogs, IShellService shell, IFileSystem files, IToolStatusProvider tools, IUiDispatcher dispatcher, ActivityLog log)
        : base(session)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(trials);
        (_trials, _dialogs, _shell, _files, _tools, _dispatcher, _log) = (trials, dialogs, shell, files, tools, dispatcher, log);
        Operation = operation;
        Scenarios = [.. Enum.GetValues<TrialScenario>().Select(s => new TrialScenarioItem(s, WriteScenarios))];
        IgnoredChecks = new StringListEditorViewModel(() => Session.Preset.Trial.IgnoredChecks, OnOptionChanged) { EmptyText = "Aucun contrôle ignoré" };
        operation.IdleChanged += (_, _) => NotifyCommands();
        trials.Changed += (_, _) => _dispatcher.Post(() => _ = RefreshResultsAsync());
        session.PresetReplaced += (_, e) =>
        {
            // Annuler ou rétablir change le preset, pas l'image à essayer.
            if (e.IsOpened)
            {
                (_imageChosen, _chosenEdition) = (false, null);
            }

            Reload();
            _ = ReadImagesAsync();
        };
        LoadScenarios();
    }

    public override string Title => "Essai";

    public override string Glyph => "\uE9D9";

    public override NavGroup Group => NavGroup.Finish;

    public override int Order => 50;

    public override PageSystems Systems => PageSystems.All;

    public PageOperation Operation { get; }

    [ObservableProperty]
    private int _selectedTab;

    // ---------------------------------------------------------------------------------------------------------------
    // Hyper-V sur cet ordinateur
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>Null tant qu'il n'est pas lu.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HostProblem))]
    [NotifyPropertyChangedFor(nameof(HostDetail))]
    [NotifyPropertyChangedFor(nameof(CanEnable))]
    [NotifyPropertyChangedFor(nameof(CanRestartElevated))]
    [NotifyPropertyChangedFor(nameof(Switches))]
    private TrialHostStatus? _host;

    public string? HostProblem => Host?.Problem;

    public string? HostDetail => Host?.Detail;

    public bool CanEnable => Host?.State == TrialHostState.NotEnabled;

    public bool CanRestartElevated => Host?.State == TrialHostState.NotElevated && _tools.GetElevation().CanRestartElevated;

    public IReadOnlyList<string> Switches => [.. (Host?.Switches ?? []).Select(s => s.Name)];

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task EnableHostAsync()
    {
        const string title = "Activer Hyper-V";
        if (!_dialogs.Confirm(title, "Activer Hyper-V sur cet ordinateur ?\nIl devra redémarrer ; NTLike ne le redémarre pas."))
        {
            return;
        }

        var restart = false;
        if (await Operation.RunAsync("Activation d'Hyper-V…", title, async (progress, token) => restart = await _trials.EnableAsync(text => progress.Report(new SourceProgress(text, CanCancel: false)), token)))
        {
            _log.Success(restart ? "Hyper-V activé : redémarrez l'ordinateur." : "Hyper-V activé.");
        }

        await RefreshHostAsync();
    }

    [RelayCommand]
    private void RestartElevated() => ElevatedRestart.Run(Session, _tools, _dialogs, _log);

    [RelayCommand]
    private async Task RefreshHostAsync()
    {
        try
        {
            Host = await _trials.ReadStatusAsync();
        }
        catch (Exception ex) when (SourceErrors.IsExpected(ex))
        {
            Host = new TrialHostStatus { State = TrialHostState.Unavailable, Engine = _trials.Engine, Detail = SourceErrors.Describe(ex) };
        }

        NotifyCommands();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Image
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>Images des constructions de l'espace de travail.</summary>
    public ObservableCollection<string> Images { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDiskSize))]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    private string _image = string.Empty;

    /// <summary>La machine démarre sur le réseau de son commutateur : WDS, FOG ou kit réseau.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImage))]
    [NotifyPropertyChangedFor(nameof(HasDiskSize))]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    private bool _startsFromNetwork;

    public bool HasImage => !StartsFromNetwork;

    /// <summary>L'essai choisit l'édition d'un .wim, ou d'une ISO sans fichier de réponses.</summary>
    public bool HasEdition => Editions.Count > 1;

    /// <summary>Éditions de l'image, quand c'est à l'essai de choisir.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEdition))]
    private IReadOnlyList<Choice<int>> _editions = [];

    /// <summary>Édition à essayer ; celle du preset tant qu'aucune n'est choisie.</summary>
    public int Edition
    {
        get => _chosenEdition ?? _plannedEdition;
        set
        {
            // Une liste qui se vide écrit 0.
            if (value > 0 && value != Edition)
            {
                _chosenEdition = value;
                OnPropertyChanged();
                Replan();
            }
        }
    }

    /// <summary>Un disque virtuel garde sa taille.</summary>
    public bool HasDiskSize => StartsFromNetwork || Kind != TrialMediaKind.Disk;

    private TrialMediaKind? Kind => TrialPlanner.KindOf(Image);

    partial void OnImageChanged(string value)
    {
        _imageChosen |= !_loadingImage;
        _chosenEdition = null;
        Replan();
    }

    partial void OnStartsFromNetworkChanged(bool value) => Replan();

    [RelayCommand]
    private void BrowseImage()
    {
        if (_dialogs.OpenFile("Image à essayer", _trials.Engine == TrialEngine.HyperV ? HyperVFilter : QemuFilter) is { } path)
        {
            Image = path;
        }
    }

    private async Task ReadImagesAsync()
    {
        try
        {
            var (images, last) = await _trials.ReadImagesAsync();
            var current = Image;
            if (!Images.SequenceEqual(images))
            {
                Images.Clear();
                foreach (var image in images)
                {
                    Images.Add(image);
                }
            }

            // La liste vidée efface le texte de la liste déroulante.
            _loadingImage = true;
            Image = _imageChosen && current.Length > 0 ? current : last ?? string.Empty;
            _loadingImage = false;
        }
        catch (Exception ex) when (SourceErrors.IsExpected(ex))
        {
            _log.Warning($"Les constructions n'ont pas pu être lues : {ex.Message}");
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Réglages (preset)
    // ---------------------------------------------------------------------------------------------------------------

    public IReadOnlyList<TrialScenarioItem> Scenarios { get; }

    public StringListEditorViewModel IgnoredChecks { get; }

    public IReadOnlyList<Choice<TrialSecureBoot>> SecureBootChoices { get; } = Choices.ForEnum<TrialSecureBoot>(s => s switch
    {
        TrialSecureBoot.Auto => "Selon l'image",
        TrialSecureBoot.Windows => "Microsoft Windows",
        TrialSecureBoot.MicrosoftUefiCa => "Autorité UEFI de Microsoft",
        _ => "Désactivé",
    });

    /// <summary>Les autres scénarios et leurs réglages n'existent que pour Windows.</summary>
    public bool IsWindowsPreset => Session.Preset.System == PresetSystem.Windows;

    public bool HasMaintenance => IsWindowsPreset && Scenarios.Any(s => s is { Scenario: TrialScenario.Maintenance, IsChecked: true });

    public int MemoryMb
    {
        get => Options.MemoryMb;
        set => Change(Options.MemoryMb != value, () => Options.MemoryMb = value, nameof(MemoryMb));
    }

    public int Processors
    {
        get => Options.Processors;
        set => Change(Options.Processors != value, () => Options.Processors = value, nameof(Processors));
    }

    public int DiskSizeGb
    {
        get => Options.DiskSizeGb;
        set => Change(Options.DiskSizeGb != value, () => Options.DiskSizeGb = value, nameof(DiskSizeGb));
    }

    public int TimeoutMinutes
    {
        get => Options.TimeoutMinutes;
        set => Change(Options.TimeoutMinutes != value, () => Options.TimeoutMinutes = value, nameof(TimeoutMinutes));
    }

    public TrialSecureBoot SecureBoot
    {
        get => Options.SecureBoot;
        set => Change(Options.SecureBoot != value, () => Options.SecureBoot = value, nameof(SecureBoot));
    }

    public bool Tpm
    {
        get => Options.Tpm;
        set => Change(Options.Tpm != value, () => Options.Tpm = value, nameof(Tpm));
    }

    public bool KeepMachine
    {
        get => Options.KeepMachine;
        set => Change(Options.KeepMachine != value, () => Options.KeepMachine = value, nameof(KeepMachine));
    }

    /// <summary>Commutateur ; vide = réseau isolé.</summary>
    public string? Switch
    {
        get => _typed.Show(Options.Switch ?? string.Empty);
        set => SetText(Options.Switch, value, v => Options.Switch = v, nameof(Switch));
    }

    public string? Update
    {
        get => _typed.Show(Options.Update);
        set => SetText(Options.Update, value, v => Options.Update = v, nameof(Update));
    }

    public string? Capability
    {
        get => _typed.Show(Options.Capability);
        set => SetText(Options.Capability, value, v => Options.Capability = v, nameof(Capability));
    }

    public string? CapabilitySource
    {
        get => _typed.Show(Options.CapabilitySource);
        set => SetText(Options.CapabilitySource, value, v => Options.CapabilitySource = v, nameof(CapabilitySource));
    }

    /// <summary>Administrateur de la machine, quand le preset n'en dit pas ; jamais enregistré.</summary>
    [ObservableProperty]
    private string _user = string.Empty;

    [ObservableProperty]
    private string _password = string.Empty;

    private TrialOptions Options => Session.Preset.Trial;

    partial void OnUserChanged(string value) => Replan();

    partial void OnPasswordChanged(string value) => Replan();

    [RelayCommand]
    private void BrowseUpdate()
    {
        if (_dialogs.OpenFile("Mise à jour", "Mises à jour (*.msu;*.cab)|*.msu;*.cab") is { } path)
        {
            Update = path;
        }
    }

    [RelayCommand]
    private void BrowseCapabilitySource()
    {
        if (_dialogs.OpenFile("ISO des fonctionnalités à la demande", "Image ISO (*.iso)|*.iso") is { } path)
        {
            CapabilitySource = path;
        }
    }

    private void SetText(string? current, string? value, Action<string?> write, string property)
    {
        var stored = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        _typed.Keep(value, stored, property);
        Change(stored != current, () => write(stored), property);
    }

    private void Change(bool isDifferent, Action change, string property)
    {
        if (isDifferent)
        {
            change();
            OnPropertyChanged(property);
            OnOptionChanged();
        }
    }

    private void OnOptionChanged()
    {
        Session.MarkDirty();
        Replan();
    }

    /// <summary>Le scénario normal seul est la valeur par défaut : le preset n'en garde rien.</summary>
    private void WriteScenarios()
    {
        var chosen = Scenarios.Where(s => s.IsChecked).Select(s => s.Scenario).ToList();
        Options.Scenarios = chosen is [TrialScenario.Normal] ? [] : chosen;
        OnPropertyChanged(nameof(HasMaintenance));
        OnOptionChanged();
        if (chosen.Count == 0)
        {
            // Rien de coché vaut « normal ».
            LoadScenarios();
        }
    }

    private void LoadScenarios()
    {
        var chosen = Options.Scenarios is { Count: > 0 } list ? list : [TrialScenario.Normal];
        foreach (var item in Scenarios)
        {
            item.Load(chosen.Contains(item.Scenario));
        }
    }

    private void Reload()
    {
        LoadScenarios();
        IgnoredChecks.Reload();
        foreach (var name in new[] { nameof(IsWindowsPreset), nameof(HasMaintenance), nameof(MemoryMb), nameof(Processors), nameof(DiskSizeGb), nameof(TimeoutMinutes), nameof(SecureBoot), nameof(Tpm), nameof(KeepMachine), nameof(Switch), nameof(Update), nameof(Capability), nameof(CapabilitySource) })
        {
            OnPropertyChanged(name);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Essai prévu, puis fait
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>Ce que l'essai ne pourra pas faire, ou pas contrôler.</summary>
    [ObservableProperty]
    private IReadOnlyList<ValidationIssue> _issues = [];

    /// <summary>Écran de la machine ; null avant la première capture.</summary>
    [ObservableProperty]
    private byte[]? _screen;

    public ObservableCollection<TrialMomentRow> Moments { get; } = [];

    /// <summary>Un essai tourne : son écran prend la place des réglages.</summary>
    [ObservableProperty]
    private bool _isTrying;

    private bool IsIdle => Operation.IsIdle;

    private bool CanRun => IsIdle && Host?.Problem is null && (StartsFromNetwork || Image.Trim().Length > 0);

    private TrialChoice Chosen => new(StartsFromNetwork ? string.Empty : Image.Trim().Trim('"'), _chosenEdition, User.Trim(), Password);

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunAsync()
    {
        const string title = "Essai";
        StoredTrial? stored = null;
        await Operation.RunAsync("Préparation de l'essai…", title, async (progress, token) =>
        {
            var plan = await _trials.PlanAsync(Chosen, token);
            Issues = plan.Issues;
            if (plan.Issues.FirstOrDefault(i => i.Severity == IssueSeverity.Error) is { } error)
            {
                throw new SourceOperationException(error.Message, error.Detail);
            }

            Moments.Clear();
            Screen = null;
            IsTrying = true;
            try
            {
                stored = await _trials.RunAsync(plan, p => Show(p, progress), token);
            }
            finally
            {
                IsTrying = false;
            }
        });

        await RefreshHostAsync();
        await RefreshResultsAsync();
        if (stored is not null)
        {
            _log.Add(stored.Report.State == TrialCheckState.Failed ? LogLevel.Error : LogLevel.Success, $"Essai de « {stored.Report.Image.Preset} » : {stored.Report.Verdict}");
            SelectedResult = Results.FirstOrDefault(r => r.Report.Id == stored.Report.Id);
            SelectedTab = ResultsTab;
        }
    }

    private void Show(TrialProgress progress, IProgress<SourceProgress> operation)
    {
        var scenario = progress.Count > 1 ? $"{TrialText.Name(progress.Scenario)} ({progress.Number}/{progress.Count}) : " : string.Empty;
        if (progress.IsMoment)
        {
            operation.Report(new SourceProgress(scenario + progress.Text));
        }

        _dispatcher.Post(() =>
        {
            Screen = progress.Screen ?? Screen;
            if (progress is { IsMoment: true, Text.Length: > 0 })
            {
                Moments.Insert(0, new TrialMomentRow(TimeSpan.FromSeconds(progress.Seconds).ToString(@"hh\:mm\:ss", FrenchFormat.Culture), scenario + progress.Text));
            }
        });
    }

    /// <summary>Relit ce que l'essai ne pourra pas faire ; une lecture plus ancienne qui finit après elle est ignorée.</summary>
    private void Replan() => _ = ReplanAsync();

    private async Task ReplanAsync()
    {
        var number = ++_planning;
        if (!StartsFromNetwork && Image.Trim().Length == 0)
        {
            (Issues, Editions) = ([], []);
            return;
        }

        try
        {
            var plan = await _trials.PlanAsync(Chosen);
            if (number == _planning)
            {
                Issues = plan.Issues;
                ShowEditions(plan);
            }
        }
        catch (Exception ex) when (SourceErrors.IsExpected(ex))
        {
            _log.Warning($"Essai : {SourceErrors.DescribeForLog(ex)}");
        }
    }

    private void ShowEditions(TrialPlan plan)
    {
        IReadOnlyList<Choice<int>> editions = [.. plan.Editions.Select(e => new Choice<int>(e.Index, e.Name.Length > 0 ? e.Name : $"Édition {e.Index}"))];
        if (!editions.SequenceEqual(Editions))
        {
            Editions = editions;
        }

        _plannedEdition = plan.Index;
        OnPropertyChanged(nameof(Edition));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Résultats
    // ---------------------------------------------------------------------------------------------------------------

    [ObservableProperty]
    private IReadOnlyList<TrialRow> _results = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    [NotifyPropertyChangedFor(nameof(Others))]
    [NotifyPropertyChangedFor(nameof(Checks))]
    [NotifyPropertyChangedFor(nameof(ResultText))]
    private TrialRow? _selectedResult;

    /// <summary>Essai comparé à celui qui est choisi, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsComparing))]
    [NotifyPropertyChangedFor(nameof(Checks))]
    [NotifyPropertyChangedFor(nameof(ResultText))]
    private TrialRow? _comparedTo;

    public bool HasResult => SelectedResult is not null;

    public bool IsComparing => SelectedResult is not null && ComparedTo is not null;

    /// <summary>Essais auxquels comparer celui qui est choisi.</summary>
    public IReadOnlyList<TrialRow> Others => [.. Results.Where(r => r.Report.Id != SelectedResult?.Report.Id)];

    public IReadOnlyList<TrialCheckRow> Checks => SelectedResult is not { } row ? [] : ComparedTo is { } other ? TrialCheckRow.Of(other.Report, row.Report) : TrialCheckRow.Of(row.Report);

    public string ResultText => SelectedResult is not { } row ? string.Empty : ComparedTo is { } other ? TrialComparison.Compare(other.Report, row.Report).Verdict : row.Verdict;

    [ObservableProperty]
    private IReadOnlyList<TrialMachineRow> _machines = [];

    partial void OnSelectedResultChanged(TrialRow? value) => ComparedTo = null;

    [RelayCommand]
    private void ClearComparison() => ComparedTo = null;

    [RelayCommand]
    private void OpenReport(TrialRow? row)
    {
        if (row is not null)
        {
            try
            {
                _shell.OpenFile(row.Trial.Html);
            }
            catch (InvalidOperationException ex)
            {
                _dialogs.ShowError("Rapport", ex.Message);
            }
        }
    }

    [RelayCommand]
    private void ExportReport(TrialRow? row)
    {
        const string title = "Exporter le rapport";
        if (row is null || _dialogs.SaveFile(title, "Page HTML (*.html)|*.html|JSON (*.json)|*.json", $"Essai {row.Report.Id}.html") is not { } path)
        {
            return;
        }

        try
        {
            _files.WriteDurable(path, WinPath.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase) ? row.Report.ToJson() : _trials.Page(row.Trial));
        }
        catch (Exception ex) when (SourceErrors.IsExpected(ex))
        {
            _dialogs.ShowError(title, SourceErrors.Describe(ex));
        }
    }

    [RelayCommand]
    private async Task DeleteResultAsync(TrialRow? row)
    {
        const string title = "Effacer l'essai";
        if (row is null || !_dialogs.Confirm(title, $"Effacer le rapport de l'essai du {row.DateText} ?", isDanger: true))
        {
            return;
        }

        try
        {
            await _trials.DeleteAsync(row.Trial);
        }
        catch (Exception ex) when (SourceErrors.IsExpected(ex))
        {
            _dialogs.ShowError(title, SourceErrors.Describe(ex));
        }

        await RefreshResultsAsync();
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task RemoveMachineAsync(TrialMachineRow? row)
    {
        const string title = "Effacer la machine";
        if (row is null || !_dialogs.Confirm(title, $"Effacer « {row.Name} » et ses disques ?", isDanger: true))
        {
            return;
        }

        await Operation.RunAsync("Effacement de la machine…", title, (_, token) => _trials.RemoveMachineAsync(row.Machine, token));
        await RefreshResultsAsync();
    }

    private Task _resultsReading = Task.CompletedTask;

    /// <summary>Relit les essais et les machines, une lecture à la fois ; aucune exception n'en sort.</summary>
    private Task RefreshResultsAsync() => _resultsReading = ReadResultsAsync(_resultsReading);

    private async Task ReadResultsAsync(Task previous)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        try
        {
            var trials = await _trials.ListAsync();
            var (selected, compared) = (SelectedResult?.Report.Id, ComparedTo?.Report.Id);
            Results = [.. trials.Select(t => new TrialRow(t))];
            SelectedResult = Results.FirstOrDefault(r => r.Report.Id == selected) ?? Results.FirstOrDefault();
            OnPropertyChanged(nameof(Others));
            ComparedTo = Others.FirstOrDefault(r => r.Report.Id == compared);
            Machines = Host?.State == TrialHostState.Ready ? [.. (await _trials.FindMachinesAsync()).Select(m => new TrialMachineRow(m))] : [];
        }
        catch (Exception ex) when (SourceErrors.IsExpected(ex))
        {
            _log.Warning($"Les essais n'ont pas pu être lus : {SourceErrors.DescribeForLog(ex)}");
        }
    }

    public override async Task OnActivatedAsync()
    {
        Reload();
        await ReadImagesAsync();
        if (_trials.Suggested is { } image)
        {
            _trials.Suggested = null;
            (StartsFromNetwork, Image, SelectedTab) = (false, image, 0);
        }

        Replan();
        await RefreshHostAsync();
        await RefreshResultsAsync();
    }

    private void NotifyCommands()
    {
        RunCommand.NotifyCanExecuteChanged();
        EnableHostCommand.NotifyCanExecuteChanged();
        RemoveMachineCommand.NotifyCanExecuteChanged();
    }
}
