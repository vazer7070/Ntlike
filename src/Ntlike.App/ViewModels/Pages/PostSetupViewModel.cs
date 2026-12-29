using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.PostSetup;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Scripts exécutés sur le poste, options de la post-installation et fichiers produits (<c>postSetup</c>).</summary>
public sealed partial class PostSetupViewModel : PostSetupPageViewModel
{
    private const int PreviewTab = 2;

    private readonly IDialogService _dialogs;
    private readonly IClipboardService _clipboard;
    private readonly GeneratedFilesService _generated;
    private readonly ScriptFiles _files;
    private readonly IReadOnlyList<ISecretProtector> _protectors;
    private readonly LatestTask _preview = new();
    private readonly Dictionary<string, TextFieldViewModel> _options;

    [ObservableProperty]
    private int _selectedTab;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyFileCommand))]
    private GeneratedFile? _selectedFile;

    /// <summary>L'aperçu n'a pas pu être calculé.</summary>
    [ObservableProperty]
    private string? _previewError;

    /// <summary>Déclencheurs de la phase système, dans l'aperçu.</summary>
    [ObservableProperty]
    private string? _previewLaunch;

    /// <summary>Problème de l'envoi des rapports à FOG.</summary>
    [ObservableProperty]
    private FieldIssue? _reportFogIssue;

    /// <summary>Problème du lancement choisi.</summary>
    [ObservableProperty]
    private FieldIssue? _launchIssue;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoFile))]
    private bool _isPreviewing;

    public PostSetupViewModel(
        ProjectSession session,
        PostSetupChecker checker,
        GeneratedFilesService generated,
        IDialogService dialogs,
        IClipboardService clipboard,
        IPlanInputs inputs,
        IEnumerable<ISecretProtector> protectors)
        : base(session, checker)
    {
        _protectors = protectors.ToList();
        _dialogs = dialogs;
        _clipboard = clipboard;
        _generated = generated;
        _files = new ScriptFiles(Title, session, dialogs, clipboard, inputs);
        List = new StagedListViewModel(
            "Aucun script",
            () => Scripts.Where(s => s is not null).Select(CreateItem),
            items =>
            {
                Scripts.Clear();
                Scripts.AddRange(items.Select(i => (ScriptItem)i.Model));
            },
            OnEdited);
        NetworkTimeout = new TextFieldViewModel(
            "Attente maximale du réseau (secondes)",
            () => Options.NetworkTimeoutSeconds.ToString(CultureInfo.InvariantCulture),
            TextFieldViewModel.Number(v => Options.NetworkTimeoutSeconds = v, minimum: 1),
            OnEdited);
        MaximumRestarts = new TextFieldViewModel(
            "Redémarrages au plus, par phase",
            () => Options.MaximumRestarts.ToString(CultureInfo.InvariantCulture),
            TextFieldViewModel.Number(v => Options.MaximumRestarts = v),
            OnEdited)
        {
            ToolTip = "Demandés par les éléments ; au-delà, un seul redémarrage à la fin",
        };
        LogDirectory = new TextFieldViewModel("Dossier des journaux", () => Options.LogDirectory, TextFieldViewModel.Free(v => Options.LogDirectory = v ?? string.Empty), OnEdited);
        ChocolateyUrl = new TextFieldViewModel("Script d'installation de Chocolatey", () => Options.ChocolateyBootstrapUrl, TextFieldViewModel.Free(v => Options.ChocolateyBootstrapUrl = v ?? string.Empty), OnEdited);
        ReportFolder = new TextFieldViewModel("Dossier partagé", () => Options.Report.Folder, TextFieldViewModel.Free(v => Options.Report.Folder = v), OnEdited)
        {
            ToolTip = "Chaque ordinateur y dépose son rapport avec son compte du domaine",
        };
        ReportIgnoredDevices = new TextFieldViewModel(
            "Périphériques à ignorer",
            () => string.Join("; ", Options.Report.IgnoredDevices),
            TextFieldViewModel.Free(v => Options.Report.IgnoredDevices = [.. (v ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]),
            OnEdited)
        {
            ToolTip = "Nom ou identifiant matériel, * accepté ; séparés par des points-virgules",
        };
        _options = new Dictionary<string, TextFieldViewModel>(StringComparer.Ordinal)
        {
            ["networkTimeoutSeconds"] = NetworkTimeout,
            ["maximumRestarts"] = MaximumRestarts,
            ["logDirectory"] = LogDirectory,
            ["chocolateyBootstrapUrl"] = ChocolateyUrl,
            ["report.folder"] = ReportFolder,
            ["report.ignoredDevices"] = ReportIgnoredDevices,
        };
        Load();
    }

    public override string Title => "Post-installation";

    public override string Glyph => "\uE756";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 90;

    public StagedListViewModel List { get; }

    public TextFieldViewModel NetworkTimeout { get; }

    public TextFieldViewModel MaximumRestarts { get; }

    public TextFieldViewModel LogDirectory { get; }

    public TextFieldViewModel ChocolateyUrl { get; }

    /// <summary>Partage où les ordinateurs déposent leur rapport.</summary>
    public TextFieldViewModel ReportFolder { get; }

    public TextFieldViewModel ReportIgnoredDevices { get; }

    /// <summary>Fichiers que la construction écrira dans l'image.</summary>
    public ObservableCollection<GeneratedFile> Files { get; } = new();

    public bool HasNoFile => Files.Count == 0 && !IsPreviewing;

    public IReadOnlyList<Choice<PostSetupLaunch>> Launches => PostSetupText.Launches;

    /// <summary>Ce qui lance la phase système sur le poste.</summary>
    public PostSetupLaunch Launch
    {
        get => Options.Launch;
        set => SetOption(Options.Launch, value, v => Options.Launch = v);
    }

    public bool WaitForNetwork
    {
        get => Options.WaitForNetwork;
        set => SetOption(Options.WaitForNetwork, value, v => Options.WaitForNetwork = v);
    }

    public bool RebootWhenDone
    {
        get => Options.RebootWhenDone;
        set => SetOption(Options.RebootWhenDone, value, v => Options.RebootWhenDone = v);
    }

    public bool CleanupAnswerFiles
    {
        get => Options.CleanupAnswerFiles;
        set => SetOption(Options.CleanupAnswerFiles, value, v => Options.CleanupAnswerFiles = v);
    }

    public bool DeletePayloadWhenDone
    {
        get => Options.DeletePayloadWhenDone;
        set => SetOption(Options.DeletePayloadWhenDone, value, v => Options.DeletePayloadWhenDone = v);
    }

    public bool WingetUseClientModule
    {
        get => Options.WingetUseClientModule;
        set => SetOption(Options.WingetUseClientModule, value, v => Options.WingetUseClientModule = v);
    }

    /// <summary>Chaque ordinateur écrit son rapport.</summary>
    public bool Reports
    {
        get => Options.Report.Enabled;
        set => SetOption(Options.Report.Enabled, value, v => Options.Report.Enabled = v);
    }

    public bool ReportToFog
    {
        get => Options.Report.SendToFog;
        set => SetOption(Options.Report.SendToFog, value, v => Options.Report.SendToFog = v);
    }

    public bool ReportEveryStartup
    {
        get => Options.Report.EveryStartup;
        set => SetOption(Options.Report.EveryStartup, value, v => Options.Report.EveryStartup = v);
    }

    public bool ReportCompares
    {
        get => Options.Report.Compare;
        set => SetOption(Options.Report.Compare, value, v => Options.Report.Compare = v);
    }

    /// <summary>Fin du calcul de l'aperçu en cours.</summary>
    internal Task Preview => _preview.Completion;

    private PostSetupOptions Options => Session.Preset.PostSetup;

    private List<ScriptItem> Scripts => Options.Scripts;

    private bool CanCopyFile => SelectedFile is { IsSensitive: false };

    /// <summary>Ajoute des fichiers de script.</summary>
    public void AddFiles(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        List.Add(paths.Select(IntegrationPaths.Clean).Where(p => p.Length > 0)
            .Select(_files.CreateScript).Select(CreateItem).ToList());
    }

    public override async Task OnActivatedAsync()
    {
        await base.OnActivatedAsync();
        StartPreview(TimeSpan.Zero);
    }

    public override void OnDeactivated()
    {
        base.OnDeactivated();
        _preview.Cancel();
        IsPreviewing = false;
    }

    protected override void Load()
    {
        List.Load();
        foreach (var field in _options.Values)
        {
            field.Reload();
        }

        OnPropertyChanged(nameof(Launch));
        OnPropertyChanged(nameof(WaitForNetwork));
        OnPropertyChanged(nameof(RebootWhenDone));
        OnPropertyChanged(nameof(CleanupAnswerFiles));
        OnPropertyChanged(nameof(DeletePayloadWhenDone));
        OnPropertyChanged(nameof(WingetUseClientModule));
        OnPropertyChanged(nameof(Reports));
        OnPropertyChanged(nameof(ReportToFog));
        OnPropertyChanged(nameof(ReportEveryStartup));
        OnPropertyChanged(nameof(ReportCompares));
        StartPreview(TimeSpan.Zero);
    }

    protected override void ShowIssues(IReadOnlyList<LocatedIssue> issues)
    {
        List.SetIssues(issues);
        LaunchIssue = FieldIssue.Worst(issues.Where(i => i.Model is null && i.Property == "launch").Select(i => FieldIssue.From(i.Issue)));
        ReportFogIssue = FieldIssue.Worst(issues.Where(i => i.Model is null && i.Property == "report.sendToFog").Select(i => FieldIssue.From(i.Issue)));
        foreach (var (property, field) in _options)
        {
            field.SetChecked(FieldIssue.Worst(issues.Where(i => i.Model is null && i.Property == property).Select(i => FieldIssue.From(i.Issue))));
        }
    }

    protected override void OnEdited()
    {
        base.OnEdited();
        StartPreview(EditDelay);
    }

    protected override void OnSessionChanged() => StartPreview(EditDelay);

    private ScriptItemViewModel CreateItem(ScriptItem script) => new(script, _files, _protectors);

    [RelayCommand]
    private void NewScript() => List.Add([CreateItem(new ScriptItem { Name = "Nouveau script" })]);

    [RelayCommand]
    private void BrowseFiles() => AddFiles(_dialogs.OpenFiles("Ajouter des scripts", ScriptFiles.ScriptFilter, _files.InitialDirectory));

    [RelayCommand(CanExecute = nameof(CanCopyFile))]
    private void CopyFile()
    {
        if (SelectedFile is { IsSensitive: false } file)
        {
            _clipboard.SetText(file.Content);
        }
    }

    partial void OnSelectedTabChanged(int value) => StartPreview(TimeSpan.Zero);

    /// <summary>L'aperçu n'est calculé que lorsqu'il est affiché.</summary>
    private void StartPreview(TimeSpan delay)
    {
        if (!IsActive || SelectedTab != PreviewTab)
        {
            return;
        }

        _preview.Start(async token =>
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, token);
            }

            IsPreviewing = true;
            try
            {
                var generated = await _generated.GetAsync(token);
                token.ThrowIfCancellationRequested();
                ShowFiles(generated.Files);
                PreviewLaunch = generated.Launch;
                PreviewError = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
            {
                ShowFiles([]);
                PreviewLaunch = null;
                PreviewError = $"Aperçu impossible : {ex.Message}";
            }
            finally
            {
                if (!token.IsCancellationRequested)
                {
                    IsPreviewing = false;
                }
            }
        });
    }

    private void ShowFiles(IReadOnlyList<GeneratedFile> files)
    {
        var selected = SelectedFile?.Path;
        Files.Clear();
        foreach (var file in files)
        {
            Files.Add(file);
        }

        SelectedFile = Files.FirstOrDefault(f => f.Path == selected) ?? Files.FirstOrDefault();
        OnPropertyChanged(nameof(HasNoFile));
    }

    private void SetOption<T>(T current, T value, Action<T> set, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            set(value);
            OnPropertyChanged(property);
            OnEdited();
        }
    }
}
