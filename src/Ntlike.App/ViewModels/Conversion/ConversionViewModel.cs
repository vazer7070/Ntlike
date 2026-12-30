using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Conversion;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Source;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Conversion;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Conversion;

/// <summary>Résultat proposé : une nature et un format pour Windows, une extension pour Linux.</summary>
public sealed record ConversionTarget(ConversionResult Result, InstallImageFormat? Format = null, string? Extension = null);

/// <summary>
/// Fenêtre « Convertir » : sources, éditions gardées et leurs textes, résultat, puis suivi. Convertir, modifier les éditions et réunir des
/// sources sont la même demande (<see cref="ConversionRequest"/>).
/// </summary>
public sealed partial class ConversionViewModel : ObservableObject
{
    private const string DialogTitle = "Convertir";

    private static readonly IReadOnlyList<Choice<ConversionTarget>> WindowsTargets =
    [
        new(new(ConversionResult.Image, InstallImageFormat.Wim), "Fichier WIM"),
        new(new(ConversionResult.Image, InstallImageFormat.Esd), "Fichier ESD"),
        new(new(ConversionResult.Image, InstallImageFormat.Swm), "Fichiers SWM"),
        new(new(ConversionResult.Folder), "Dossier d'installation"),
        new(new(ConversionResult.Iso), "ISO d'installation"),
        new(new(ConversionResult.VirtualDisk), "Disque virtuel (VHDX)"),
    ];

    private readonly ProjectSession _session;
    private readonly BuildService _build;
    private readonly PlanRunService _runs;
    private readonly IHostEnvironment _host;
    private readonly IFileSystem _files;
    private readonly IDriveProbe _drives;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly IMessenger _messenger;
    private readonly LinuxImageRead _readLinux;
    private readonly ConversionSourceRead _read;
    private bool _isDestinationTyped;
    private bool _isSuggesting;
    private bool _isUpdating;
    private bool _editsInPlace;
    private int _checkNumber;
    private Finished? _finished;

    public ConversionViewModel(
        ProjectSession session,
        BuildService build,
        PlanRunService runs,
        IHostEnvironment host,
        IFileSystem files,
        IDriveProbe drives,
        IDialogService dialogs,
        IShellService shell,
        IMessenger messenger,
        LinuxImageRead? readLinux = null,
        ConversionSourceRead? read = null)
    {
        _session = session;
        _build = build;
        _runs = runs;
        _host = host;
        _files = files;
        _drives = drives;
        _dialogs = dialogs;
        _shell = shell;
        _messenger = messenger;
        _readLinux = readLinux ?? ((_, _, _) => null);
        _read = read ?? ConversionSourceReader.Read;
        _runs.PropertyChanged += OnRunsChanged;
        if (_runs.IsRunning && _runs.Current is { } run && ConversionPlanner.IsConversion(run.Plan))
        {
            Observe(run);
        }
    }

    // ----- Sources et éditions -----

    public ObservableCollection<ConversionSourceRow> Sources { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveSourceCommand))]
    private ConversionSourceRow? _selectedSource;

    public ObservableCollection<ConversionEditionRow> Editions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditTexts))]
    [NotifyCanExecuteChangedFor(nameof(MoveUpCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveDownCommand))]
    [NotifyCanExecuteChangedFor(nameof(DuplicateCommand))]
    private ConversionEditionRow? _selectedEdition;

    public bool HasEditions => Editions.Count > 0;

    /// <summary>Plusieurs sources : la liste dit de laquelle vient chaque édition.</summary>
    public bool HasSeveralSources => Sources.Count > 1;

    public bool IsLinux => Sources.Any(s => s.Linux is not null);

    public bool IsWindows => !IsLinux;

    public bool CanEditTexts => SelectedEdition is { Variant: null };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _isReading;

    /// <summary>Source qui n'a pas pu être lue.</summary>
    [ObservableProperty]
    private string? _sourceError;

    // ----- Résultat -----

    [ObservableProperty]
    private IReadOnlyList<Choice<ConversionTarget>> _targets = WindowsTargets;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImageFormat))]
    [NotifyPropertyChangedFor(nameof(HasCompression))]
    [NotifyPropertyChangedFor(nameof(HasPartSize))]
    [NotifyPropertyChangedFor(nameof(HasIntegrity))]
    [NotifyPropertyChangedFor(nameof(IsDisk))]
    [NotifyPropertyChangedFor(nameof(IsIso))]
    [NotifyPropertyChangedFor(nameof(HasMediaSource))]
    [NotifyPropertyChangedFor(nameof(HasEditionFiles))]
    [NotifyPropertyChangedFor(nameof(DefaultIsoLabel))]
    private ConversionTarget? _target = WindowsTargets[0].Value;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private string _destination = string.Empty;

    /// <summary>« Sera remplacé », ou null.</summary>
    [ObservableProperty]
    private string? _replacesText;

    public IReadOnlyList<Choice<InstallImageFormat?>> ImageFormats { get; } =
        [new(null, "Celle de la source"), new(InstallImageFormat.Wim, "WIM"), new(InstallImageFormat.Esd, "ESD"), new(InstallImageFormat.Swm, "SWM")];

    /// <summary>Image d'installation d'un dossier ou d'un ISO.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCompression))]
    [NotifyPropertyChangedFor(nameof(HasPartSize))]
    private InstallImageFormat? _imageFormat;

    public IReadOnlyList<Choice<CompressionKind?>> Compressions { get; } =
        [new(null, "Automatique"), new(CompressionKind.Maximum, "Maximale"), new(CompressionKind.Fast, "Rapide"), new(CompressionKind.None, "Aucune")];

    [ObservableProperty]
    private CompressionKind? _compression;

    [ObservableProperty]
    private int _partSizeMb = ConversionRequest.DefaultPartSizeMb;

    [ObservableProperty]
    private bool _checkIntegrity = true;

    [ObservableProperty]
    private int _diskSizeGb = 64;

    [ObservableProperty]
    private bool _isFixedSize;

    [ObservableProperty]
    private bool _hasRecovery = true;

    [ObservableProperty]
    private string _isoLabel = string.Empty;

    /// <summary>Étiquette écrite si le champ reste vide.</summary>
    public string DefaultIsoLabel => IsWindows ? ConversionPlanner.LabelOf(CreateRequest(string.Empty) with { IsoLabel = null }) : string.Empty;

    public IReadOnlyList<Choice<IsoBootMode>> BootModes { get; } = [new(IsoBootMode.BiosAndUefi, "BIOS et UEFI"), new(IsoBootMode.UefiOnly, "UEFI seul")];

    [ObservableProperty]
    private IsoBootMode _bootMode;

    public IReadOnlyList<Choice<IsoBootCertificate>> Certificates { get; } =
    [
        new(IsoBootCertificate.Auto, "Automatique"),
        new(IsoBootCertificate.Pca2011, "2011"),
        new(IsoBootCertificate.UefiCa2023, "2023"),
        new(IsoBootCertificate.Both, "2023, et 2011 dans efi\\boot2011"),
    ];

    [ObservableProperty]
    private IsoBootCertificate _certificate;

    [ObservableProperty]
    private bool _noPrompt;

    /// <summary>Supports parmi les sources ; null : le plus récent.</summary>
    [ObservableProperty]
    private IReadOnlyList<Choice<ConversionSourceRow?>> _mediaSources = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEditionFiles))]
    [NotifyPropertyChangedFor(nameof(DefaultIsoLabel))]
    private ConversionSourceRow? _mediaSource;

    [ObservableProperty]
    private bool _keepEditionFiles;

    public bool IsDisk => Target is { Result: ConversionResult.VirtualDisk, Extension: null };

    public bool IsIso => Target is { Result: ConversionResult.Iso, Extension: null };

    private bool IsMedia => Target is { Result: ConversionResult.Folder or ConversionResult.Iso, Extension: null };

    public bool HasImageFormat => IsMedia;

    public bool HasIntegrity => IsWindows && !IsDisk;

    public bool HasCompression => HasIntegrity && EffectiveFormat != InstallImageFormat.Esd;

    public bool HasPartSize => HasIntegrity && EffectiveFormat == InstallImageFormat.Swm;

    public bool HasMediaSource => IsMedia && MediaSources.Count > 2;

    /// <summary>Le support a un fichier qui choisit ou cache une édition, ou en recevra un.</summary>
    public bool HasEditionFiles => IsMedia && (HasSeveralSources || (MediaSource is { } chosen ? [chosen] : Sources.AsEnumerable()).Any(s => s.Windows is { } w && (w.EditionConfig is not null || w.HasProductKeyFile)));

    private InstallImageFormat EffectiveFormat => Target?.Format ?? ImageFormat ?? Sources.FirstOrDefault()?.Windows?.Format ?? InstallImageFormat.Wim;

    [ObservableProperty]
    private IReadOnlyList<ValidationIssue> _issues = [];

    // ----- Exécution -----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    private PlanRun? _run;

    public bool IsRunning => Run is { IsRunning: true };

    public bool CanEdit => !IsRunning && !IsReading;

    /// <summary>Une autre exécution occupe NTLike.</summary>
    public string? BusyText => _runs.IsRunning && !IsRunning ? "Une exécution est en cours" : null;

    public string? StepText => Run switch
    {
        { IsRunning: true, IsCancelling: true } or { IsRunning: true, IsRollingBack: true } => Run.StateText,
        { IsRunning: true, CurrentStep: { } step } => step.Title,
        _ => null,
    };

    public string? ResultText => Run switch
    {
        null or { IsRunning: true } => null,
        { State: PlanRunState.Succeeded or PlanRunState.SucceededWithWarnings } => _finished is { } done ? $"Terminé : {done.Path}" : "Terminé",
        { State: PlanRunState.Cancelled } => "Annulé",
        _ => Run.Error ?? Run.StateText,
    };

    public bool HasFailed => Run is { State: PlanRunState.Failed or PlanRunState.CompletedWithErrors or PlanRunState.Cancelled };

    public bool HasResult => Run is { State: PlanRunState.Succeeded or PlanRunState.SucceededWithWarnings } && _finished is not null;

    /// <summary>Le résultat peut devenir l'image du projet.</summary>
    public bool CanOpenResult => HasResult && _finished?.Openable is not null;

    /// <summary>Demande la fermeture de la fenêtre (résultat ouvert par la page « Source »).</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Attente avant de contrôler ce qui vient d'être saisi.</summary>
    internal TimeSpan CheckDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Dernier contrôle lancé.</summary>
    internal Task Checking { get; private set; } = Task.CompletedTask;

    private bool CanStart => CanEdit && !_runs.IsRunning && !string.IsNullOrWhiteSpace(Destination) && Editions.Any(e => e.IsChecked) | (IsLinux && Editions.Count == 0);

    private bool CanCancel => Run is { CanCancel: true };

    private bool CanRemoveSource => CanEdit && SelectedSource is not null;

    private bool CanMoveUp => CanEdit && SelectedEdition is { Variant: null } row && Editions.IndexOf(row) > 0;

    private bool CanMoveDown => CanEdit && SelectedEdition is { Variant: null } row && Editions.IndexOf(row) < Editions.Count - 1;

    private bool CanDuplicate => CanEdit && SelectedEdition is { CanDuplicate: true };

    /// <summary>Remplit la fenêtre à son ouverture.</summary>
    public async Task LoadAsync(ConversionStart start)
    {
        ArgumentNullException.ThrowIfNull(start);
        await AddAsync(start.Sources);
        if (start.Edition is not { } index || Editions.FirstOrDefault(e => e.Index == index) is not { } row)
        {
            return;
        }

        SelectedEdition = row;
        switch (start.Change)
        {
            case EditionChange.Duplicate:
                Duplicate();
                break;
            case EditionChange.Delete:
                row.IsChecked = false;
                break;
            case EditionChange.None:
                foreach (var other in Editions)
                {
                    other.IsChecked = other == row;
                }

                break;
        }

        _editsInPlace = start.Change != EditionChange.None;
        if (_editsInPlace && Sources[0].Windows is { } windows)
        {
            PartSizeMb = ConversionRequest.PartSizeOf(windows);
        }

        SuggestTarget();
        Check();
    }

    /// <summary>La fenêtre est fermée : l'exécution éventuelle continue sans elle.</summary>
    public void Close()
    {
        _checkNumber++;
        _runs.PropertyChanged -= OnRunsChanged;
        Observe(null);
    }

    /// <summary>Ajoute des images, après celles déjà là.</summary>
    [RelayCommand]
    private async Task AddAsync(IReadOnlyList<string>? paths)
    {
        if (paths is not { Count: > 0 } || IsRunning || IsReading)
        {
            return;
        }

        IsReading = true;
        SourceError = null;
        try
        {
            foreach (var path in paths.Select(SourceClassifier.CleanPath).Where(p => p.Length > 0))
            {
                await AddOneAsync(path);
            }
        }
        finally
        {
            IsReading = false;
        }

        OnSourcesChanged();
    }

    private async Task AddOneAsync(string path)
    {
        ConversionSourceRow row;
        try
        {
            row = await Task.Run(() => Read(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or ArgumentException)
        {
            SourceError = ex.Message;
            return;
        }

        if (Sources.Count > 0 && (IsLinux || row.Linux is not null))
        {
            SourceError = "Une image Linux se convertit seule.";
            return;
        }

        Sources.Add(row);
        var editions = row.Windows is { } windows
            ? windows.Images.Select(i => new ConversionEditionRow(row, i))
            : row.Linux!.Variants.Select((v, n) => new ConversionEditionRow(row, v, n + 1));
        foreach (var edition in editions)
        {
            edition.PropertyChanged += OnEditionChanged;
            Editions.Add(edition);
        }
    }

    private ConversionSourceRow Read(string path)
    {
        LinuxImageInfo? linux = null;
        if (LinuxSource.CanRead(path))
        {
            try
            {
                linux = _readLinux(path, null, CancellationToken.None);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or ArgumentException)
            {
                // La lecture qui suit dit ce qui ne va pas.
            }
        }

        return linux is null ? new ConversionSourceRow(_read(path)) : new ConversionSourceRow(path, linux);
    }

    [RelayCommand]
    private Task AddFileAsync() =>
        AddAsync(_dialogs.OpenFile("Ajouter une image", SourceClassifier.FileFilter, Folder) is { Length: > 0 } path ? [path] : null);

    [RelayCommand]
    private Task AddFolderAsync() =>
        AddAsync(_dialogs.OpenFolder("Ajouter un dossier d'installation", Folder) is { Length: > 0 } path ? [path] : null);

    [RelayCommand(CanExecute = nameof(CanRemoveSource))]
    private void RemoveSource()
    {
        if (SelectedSource is not { } source)
        {
            return;
        }

        foreach (var edition in Editions.Where(e => e.Source == source).ToList())
        {
            edition.PropertyChanged -= OnEditionChanged;
            Editions.Remove(edition);
        }

        Sources.Remove(source);
        OnSourcesChanged();
    }

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => Move(-1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => Move(1);

    private void Move(int offset)
    {
        if (SelectedEdition is { } row)
        {
            var from = Editions.IndexOf(row);
            Editions.Move(from, from + offset);
            SelectedEdition = row;
            OnEditionsChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanDuplicate))]
    private void Duplicate()
    {
        if (SelectedEdition is not { CanDuplicate: true } row)
        {
            return;
        }

        var number = 2;
        while (Editions.Any(e => e.Name.Equals(NameOf(number), StringComparison.OrdinalIgnoreCase)))
        {
            number++;
        }

        var copy = row.Duplicate(NameOf(number));
        copy.PropertyChanged += OnEditionChanged;
        Editions.Insert(Editions.IndexOf(row) + 1, copy);
        SelectedEdition = copy;
        OnEditionsChanged();

        string NameOf(int n) => $"{row.Name} ({n.ToString(CultureInfo.InvariantCulture)})";
    }

    [RelayCommand]
    private void BrowseDestination()
    {
        var path = Target is { Result: ConversionResult.Folder, Extension: null }
            ? _dialogs.OpenFolder("Dossier du résultat", Folder)
            : _dialogs.SaveFile("Résultat", FilterOf(), WinPath.GetFileName(Destination), WinPath.GetDirectoryName(Destination));
        if (path is { Length: > 0 })
        {
            Destination = path;
        }
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        if (IsWindows && HostRequirements.ExplainMissing(_host) is { } missing)
        {
            _dialogs.ShowWarning(DialogTitle, missing);
            return;
        }

        // Le contrôle en attente ne doit pas remplacer celui-ci.
        _checkNumber++;
        var destination = CleanDestination;
        if (_session.Mounted is { } mounted && (WinPath.EqualsPath(mounted.ImageFile, destination) || WinPath.IsUnder(mounted.ImageFile, destination)))
        {
            _dialogs.ShowWarning(DialogTitle, $"Démontez d'abord « {mounted.DisplayName} » : ce résultat remplace son image.");
            return;
        }

        var replaced = Replaced(destination, WindowsRequest(destination));
        if (replaced.Count > 0 && !_dialogs.Confirm(DialogTitle, $"Remplacer {string.Join(", ", replaced)} ?\n{(replaced.Count > 1 ? "Leur" : "Son")} contenu actuel sera perdu.", isDanger: true))
        {
            return;
        }

        BuildPlan plan;
        try
        {
            plan = await CreatePlanAsync(destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _dialogs.ShowError(DialogTitle, ex.Message);
            return;
        }

        Issues = plan.Issues;
        if (plan.HasErrors || _runs.IsRunning)
        {
            return;
        }

        var replacement = replaced.Count == 0 ? null : Renumbered(destination);
        var run = _runs.RunAsync(plan, new PlanRunOptions());
        Follow(_runs.Current, destination);
        var done = await run;
        if (replacement is not null && done.State is PlanRunState.Succeeded or PlanRunState.SucceededWithWarnings)
        {
            // La fenêtre peut être fermée depuis longtemps : la page « Source » relit l'image qu'elle montre.
            _messenger.Send(replacement!);
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _runs.Cancel();

    /// <summary>Le résultat devient l'image du projet.</summary>
    [RelayCommand]
    private void OpenResult()
    {
        if (_finished?.Openable is { } path)
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
            _messenger.Send(new OpenSourceRequest(path));
        }
    }

    [RelayCommand]
    private void ShowResult()
    {
        if (_finished is { } done)
        {
            try
            {
                _shell.ShowInFolder(done.Path);
            }
            catch (InvalidOperationException ex)
            {
                _dialogs.ShowError("Explorateur", ex.Message);
            }
        }
    }

    private Task<BuildPlan> CreatePlanAsync(string destination)
    {
        if (!IsLinux)
        {
            return _build.CreateConversionPlanAsync(CreateRequest(destination));
        }

        var (preset, request) = CreateLinuxBuild(destination) ?? throw new InvalidOperationException($"Extension inconnue : {WinPath.GetFileName(destination)}");
        return _build.CreatePlanAsync(preset, request, new Dictionary<(string, string?), string>());
    }

    private (Preset Preset, BuildRequest Request)? CreateLinuxBuild(string destination)
    {
        if (Sources.FirstOrDefault() is not { Linux: { } linux } source)
        {
            return null;
        }

        var chosen = Editions.Where(e => e.IsChecked).Select(e => e.Variant!).ToList();
        return LinuxConversion.CreatePreset(linux, destination, chosen.Count == Editions.Count ? [] : chosen) is { } preset
            ? (preset, new BuildRequest { SourcePath = source.Path, LinuxImage = linux, WorkspaceRoot = _build.Layout.Root })
            : null;
    }

    /// <summary>Fichiers du résultat : plusieurs systèmes d'une image Linux font autant de fichiers.</summary>
    private IReadOnlyList<string> OutputsOf(string destination) =>
        CreateLinuxBuild(destination) is var (preset, request) ? LinuxConversion.OutputsOf(preset, request) : [destination];

    /// <summary>Demande telle que la fenêtre la montre.</summary>
    public ConversionRequest CreateRequest(string destination)
    {
        var sources = Sources.Select(s => s.Windows!).ToList();
        return new ConversionRequest
        {
            Sources = sources,
            Editions = Editions.Where(e => e.IsChecked).Select(e => e.ToEdition(Sources.IndexOf(e.Source))).ToList(),
            Result = Target?.Result ?? ConversionResult.Image,
            Destination = destination,
            Format = Target?.Format ?? (IsMedia ? ImageFormat : null),
            Compression = HasCompression ? Compression : null,
            PartSizeMb = PartSizeMb,
            CheckIntegrity = CheckIntegrity,
            Overwrite = true,
            MediaSource = HasMediaSource && MediaSource is { } media ? Sources.IndexOf(media) : null,
            KeepEditionFiles = KeepEditionFiles,
            DiskSizeGb = DiskSizeGb,
            FixedSizeDisk = IsFixedSize,
            RecoveryPartition = HasRecovery,
            IsoLabel = string.IsNullOrWhiteSpace(IsoLabel) ? null : IsoLabel.Trim(),
            IsoBootMode = BootMode,
            IsoBootCertificate = Certificate,
            IsoNoPrompt = NoPrompt,
            WorkspaceRoot = _build.Layout.Root,
        };
    }

    private ConversionRequest? WindowsRequest(string destination) => IsWindows && Sources.Count > 0 && destination.Length > 0 ? CreateRequest(destination) : null;

    // ----- Propositions -----

    private void OnSourcesChanged()
    {
        _isUpdating = true;
        Targets = Sources.FirstOrDefault()?.Linux is { } linux
            ? LinuxConversion.Formats(linux).Select(f => new Choice<ConversionTarget>(new(ConversionResult.Image, null, f.Extension), f.Label)).ToList()
            : WindowsTargets;
        var medias = Sources.Where(s => s.Windows is { IsMedia: true }).ToList();
        MediaSources = [new(null, "Le plus récent"), .. medias.Select(m => new Choice<ConversionSourceRow?>(m, m.Name))];
        MediaSource = medias.Contains(MediaSource!) ? MediaSource : null;
        _isUpdating = false;
        SelectedSource ??= Sources.FirstOrDefault();
        SelectedEdition = SelectedEdition is { } row && Editions.Contains(row) ? row : Editions.FirstOrDefault();
        SuggestTarget();
        foreach (var name in new[] { nameof(IsLinux), nameof(IsWindows), nameof(HasSeveralSources), nameof(HasMediaSource), nameof(HasEditionFiles), nameof(HasIntegrity), nameof(HasCompression), nameof(HasPartSize), nameof(CanEditTexts) })
        {
            OnPropertyChanged(name);
        }

        OnEditionsChanged();
    }

    /// <summary>Un support reste un support, un fichier devient le format qu'il n'a pas ; une édition modifiée l'est dans son image.</summary>
    private void SuggestTarget()
    {
        if (Sources.Count == 0)
        {
            return;
        }

        if (IsLinux)
        {
            Target = Targets.Any(t => t.Value == Target) ? Target : Targets[0].Value;
            Suggest();
            return;
        }

        var first = Sources[0].Windows!;
        var isMedia = Sources.Any(s => s.Windows!.IsMedia);
        Target = (first.Kind, first.Format) switch
        {
            (ConversionSourceKind.Iso, _) when _editsInPlace => WindowsTargets[4].Value,
            _ when isMedia => WindowsTargets[Sources.Count > 1 ? 4 : 3].Value,
            (ConversionSourceKind.Image, { } format) when _editsInPlace => WindowsTargets.First(t => t.Value.Format == format).Value,
            (ConversionSourceKind.Image, InstallImageFormat.Wim) when Sources.Count == 1 => WindowsTargets[1].Value,
            _ => WindowsTargets[0].Value,
        };
        Suggest();
    }

    private void Suggest()
    {
        if (Sources.Count == 0 || Target is not { } target || _isDestinationTyped)
        {
            return;
        }

        var source = Sources[0];
        var folder = WinPath.GetDirectoryName(WinPath.TrimTrailingSeparator(source.Path)) is { Length: > 0 } parent && _drives.Find(source.Path)?.Type != DriveType.CDRom ? parent : _build.Layout.OutputDirectory;
        string path;
        if (source.Windows is not { } windows)
        {
            path = Free(folder, WinPath.GetFileNameWithoutExtension(source.Path), target.Extension!);
        }
        else if (folder != _build.Layout.OutputDirectory && Sources.Count == 1 && ((_editsInPlace && target.Format == windows.Format && target.Result == ConversionResult.Image) || (windows.Kind == ConversionSourceKind.MediaFolder && target.Result == ConversionResult.Folder)))
        {
            path = windows.Path;
        }
        else
        {
            var name = ConversionNames.Suggest(windows, target.Result, target.Format ?? InstallImageFormat.Wim);
            var extension = target.Result == ConversionResult.Folder ? string.Empty : WinPath.GetExtension(name);
            path = Free(folder, name[..^extension.Length], extension);
        }

        _isSuggesting = true;
        Destination = path;
        _isSuggesting = false;
    }

    /// <summary>Nom libre : « install.wim », puis « install (2).wim ».</summary>
    private string Free(string folder, string stem, string extension)
    {
        for (var n = 1; ; n++)
        {
            var path = WinPath.Combine(folder, n == 1 ? stem + extension : $"{stem} ({n.ToString(CultureInfo.InvariantCulture)}){extension}");
            if (!Exists(path))
            {
                return path;
            }
        }
    }

    private bool Exists(string path)
    {
        try
        {
            return _files.FileExists(path) || _files.DirectoryExists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Ce que le résultat remplace : l'image d'installation d'un support modifié sur place, un fichier ou un dossier, puis les parties d'une autre image.</summary>
    private List<string> Replaced(string destination, ConversionRequest? request)
    {
        var parts = request is null ? [] : _build.FindForeignParts(request);
        if (Target is { Result: ConversionResult.Folder } && Sources is [{ Windows: { Kind: ConversionSourceKind.MediaFolder } media }] && WinPath.EqualsPath(media.Path, destination))
        {
            return [WinPath.Combine(media.Path, "sources", media.MediaImage!), .. parts];
        }

        return [.. OutputsOf(destination).Where(Exists), .. parts];
    }

    /// <summary>Numéros des éditions de l'image que ce résultat remplace, si elle est aussi la source.</summary>
    private ImageReplacedMessage Renumbered(string destination)
    {
        var same = Sources.FirstOrDefault(s => WinPath.EqualsPath(s.Path, destination));
        var numbers = new Dictionary<int, int>();
        foreach (var (edition, index) in Editions.Where(e => e.IsChecked).Select((e, n) => (e, n + 1)).Where(e => e.e.Source == same))
        {
            numbers.TryAdd(edition.Index, index);
        }

        return new ImageReplacedMessage(destination, numbers);
    }

    private string? Folder => Sources.Count == 0 ? SourceClassifier.LastDirectory(_session.Settings) : WinPath.GetDirectoryName(Sources[0].Path);

    private string CleanDestination => SourceClassifier.CleanPath(Destination);

    private string FilterOf()
    {
        var label = Targets.FirstOrDefault(t => t.Value == Target)?.Label ?? "Résultat";
        var extension = Target?.Extension ?? Target?.Result switch
        {
            ConversionResult.Iso => ".iso",
            ConversionResult.VirtualDisk => ".vhdx",
            _ => ConversionNames.ExtensionOf(Target?.Format ?? InstallImageFormat.Wim),
        };
        return $"{label}|*{extension}";
    }

    // ----- Changements -----

    private void OnEditionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ConversionEditionRow.Number))
        {
            OnEditionsChanged();
        }
    }

    private void OnEditionsChanged()
    {
        var number = 0;
        foreach (var row in Editions)
        {
            row.Number = row.IsChecked ? (++number).ToString(CultureInfo.InvariantCulture) : string.Empty;
        }

        OnPropertyChanged(nameof(HasEditions));
        OnPropertyChanged(nameof(DefaultIsoLabel));
        NotifyCommands();
        Check();
    }

    partial void OnTargetChanged(ConversionTarget? value)
    {
        if (!_isUpdating && value is not null)
        {
            // Un nom tapé garde son dossier et son nom ; seule l'extension suit le format.
            if (_isDestinationTyped && Extension(value) is { } extension && Destination.Length > 0)
            {
                _isSuggesting = true;
                Destination = Extension(Destination) is { } old ? Destination[..^old.Length] + extension : Destination + extension;
                (_isSuggesting, _isDestinationTyped) = (false, true);
            }

            Suggest();
            Check();
        }

        static string? Extension(object of) => of switch
        {
            ConversionTarget { Extension: { } linux } => linux,
            ConversionTarget { Result: ConversionResult.Folder } => string.Empty,
            ConversionTarget { Result: ConversionResult.Iso } => ".iso",
            ConversionTarget { Result: ConversionResult.VirtualDisk } => ".vhdx",
            ConversionTarget { Format: { } format } => ConversionNames.ExtensionOf(format),
            string path => WinPath.GetExtension(path) is { Length: > 1 and < 6 } known ? known : null,
            _ => null,
        };
    }

    partial void OnDestinationChanged(string value)
    {
        _isDestinationTyped = !_isSuggesting && !string.IsNullOrWhiteSpace(value);
        Check();
    }

    partial void OnImageFormatChanged(InstallImageFormat? value) => Check();

    partial void OnCompressionChanged(CompressionKind? value) => Check();

    partial void OnPartSizeMbChanged(int value) => Check();

    partial void OnCheckIntegrityChanged(bool value) => Check();

    partial void OnDiskSizeGbChanged(int value) => Check();

    partial void OnIsFixedSizeChanged(bool value) => Check();

    partial void OnHasRecoveryChanged(bool value) => Check();

    partial void OnIsoLabelChanged(string value) => Check();

    partial void OnBootModeChanged(IsoBootMode value) => Check();

    partial void OnCertificateChanged(IsoBootCertificate value) => Check();

    partial void OnMediaSourceChanged(ConversionSourceRow? value) => Check();

    partial void OnKeepEditionFilesChanged(bool value) => Check();

    private void Check()
    {
        if (!_isUpdating && !IsReading)
        {
            Checking = CheckAsync(++_checkNumber);
        }
    }

    /// <summary>Contrôle la demande sans rien toucher ; seul le dernier contrôle est montré.</summary>
    private async Task CheckAsync(int number)
    {
        if (CheckDelay > TimeSpan.Zero)
        {
            await Task.Delay(CheckDelay);
        }

        if (number != _checkNumber || IsRunning)
        {
            return;
        }

        var destination = CleanDestination;
        IReadOnlyList<ValidationIssue> issues = [];
        if (Sources.Count > 0 && destination.Length > 0 && (IsLinux || Editions.Any(e => e.IsChecked)))
        {
            try
            {
                issues = (await CreatePlanAsync(destination)).Issues;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                issues = [new ValidationIssue(IssueSeverity.Error, ConversionIssues.InvalidDestination, ex.Message)];
            }
        }

        var request = WindowsRequest(destination);
        var replaced = destination.Length > 0 ? await Task.Run(() => Replaced(destination, request)) : [];
        var names = string.Join(", ", replaced.Take(3).Select(WinPath.GetFileName)) + (replaced.Count > 3 ? "…" : string.Empty);
        var replaces = replaced.Count == 0 ? null : replaced.Count == 1 ? $"{names} sera remplacé" : $"{names} seront remplacés";
        if (number == _checkNumber)
        {
            (Issues, ReplacesText) = (issues, replaces);
        }
    }

    /// <summary>Suit une conversion et propose son résultat quand elle a réussi.</summary>
    public void Follow(PlanRun? run, string destination)
    {
        // Un disque virtuel de Windows ne s'ouvre pas dans la page « Source ».
        var path = OutputsOf(destination).FirstOrDefault() ?? destination;
        _finished = new Finished(path, IsDisk ? null : path);
        Observe(run);
    }

    private void Observe(PlanRun? run)
    {
        if (Run is { } previous)
        {
            previous.PropertyChanged -= OnRunChanged;
        }

        Run = run;
        if (run is not null)
        {
            run.PropertyChanged += OnRunChanged;
        }

        NotifyRun();
    }

    private void OnRunsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlanRunService.IsRunning))
        {
            NotifyRun();
        }
    }

    private void OnRunChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlanRun.State) or nameof(PlanRun.CurrentStep) or nameof(PlanRun.IsCancelling) or nameof(PlanRun.IsRollingBack) or nameof(PlanRun.Error))
        {
            NotifyRun();
        }
    }

    private void NotifyRun()
    {
        foreach (var name in new[] { nameof(IsRunning), nameof(CanEdit), nameof(BusyText), nameof(StepText), nameof(ResultText), nameof(HasFailed), nameof(HasResult), nameof(CanOpenResult) })
        {
            OnPropertyChanged(name);
        }

        NotifyCommands();
    }

    private void NotifyCommands()
    {
        StartCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        RemoveSourceCommand.NotifyCanExecuteChanged();
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
        DuplicateCommand.NotifyCanExecuteChanged();
    }

    private sealed record Finished(string Path, string? Openable);
}
