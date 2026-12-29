using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Deployment;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Media.Usb;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Usb;

/// <summary>Disque de la liste.</summary>
/// <param name="Disk">Disque lu de Windows.</param>
/// <param name="Blocker">Raison pour laquelle il ne peut pas être choisi, ou null.</param>
public sealed record UsbDiskRow(UsbDisk Disk, string? Blocker)
{
    public string Name => Disk.Name;

    public string SizeText => Disk.SizeText;

    /// <summary>« USB, n° 2 ».</summary>
    public string BusText => $"{(Disk.BusName.Length == 0 ? "Disque" : Disk.BusName)}, n° {Disk.Number}";

    public string Contents => Disk.Contents;

    public bool CanSelect => Blocker is null;

    public override string ToString() => $"{Name}, {SizeText}, {BusText}";
}

/// <summary>Disposition des partitions et son libellé.</summary>
public sealed record UsbLayoutChoice(UsbKeyLayout Value, string Label);

/// <summary>Boîte « Clé USB » : image, disque, étiquette, partitions, puis suivi de la création.</summary>
public sealed partial class UsbKeyViewModel : ObservableObject
{
    private const string DialogTitle = "Clé USB";

    private readonly ProjectSession _session;
    private readonly BuildService _build;
    private readonly PlanRunService _runs;
    private readonly ExecutionPreconditions _preconditions;
    private readonly IUsbDiskReader _reader;
    private readonly IFileSystem _files;
    private readonly IDialogService _dialogs;
    private readonly LinuxImageRead _readLinux;
    private bool _isLayoutChosen;
    private bool _updatingLayout;
    private string? _readSource;
    private IReadOnlyList<UsbDisk> _allDisks = [];
    private int _checkNumber;
    private bool _updatingRows;
    private bool _isClosed;

    public UsbKeyViewModel(
        ProjectSession session,
        BuildService build,
        PlanRunService runs,
        ExecutionPreconditions preconditions,
        IUsbDiskReader reader,
        IFileSystem files,
        IDialogService dialogs,
        LinuxImageRead? readLinux = null)
    {
        _session = session;
        _build = build;
        _runs = runs;
        _preconditions = preconditions;
        _reader = reader;
        _files = files;
        _dialogs = dialogs;
        _readLinux = readLinux ?? ((_, _, _) => null);
        _runs.PropertyChanged += OnRunsChanged;
        if (_runs.IsRunning && _runs.Current is { } run && UsbKeyPlanner.IsUsbPlan(run.Plan))
        {
            Observe(run);
        }
    }

    public IReadOnlyList<UsbLayoutChoice> Layouts { get; } =
    [
        new(UsbKeyLayout.MbrFat32, "FAT32 (UEFI et BIOS)"),
        new(UsbKeyLayout.GptFat32, "FAT32, GPT (UEFI)"),
        new(UsbKeyLayout.Fat32Ntfs, "FAT32 et NTFS (fichiers de plus de 4 Go)"),
        new(UsbKeyLayout.Raw, "Copie brute (Linux, UEFI et BIOS)"),
    ];

    public IReadOnlyList<Choice<IsoBootCertificate?>> Loaders { get; } =
    [
        new(null, "Celui de l'image"),
        new(IsoBootCertificate.Pca2011, "2011"),
        new(IsoBootCertificate.UefiCa2023, "2023"),
        new(IsoBootCertificate.Both, "2023, et 2011 dans efi\\boot2011"),
    ];

    /// <summary>Images connues : support et ISO de l'espace de travail, WinPE du kit réseau.</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _sources = [];

    /// <summary>ISO ou dossier à copier.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    private string _source = string.Empty;

    [ObservableProperty]
    private string _label = UsbVolumeLabel.Fallback;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLabel))]
    [NotifyPropertyChangedFor(nameof(CanChooseLoader))]
    private UsbKeyLayout _layout = UsbKeyLayout.MbrFat32;

    /// <summary>Chargeur UEFI d'une clé Windows ; null : celui de l'image.</summary>
    [ObservableProperty]
    private IsoBootCertificate? _loader;

    /// <summary>Le chargeur vient du boot.wim : une image Linux ou une copie brute garde le sien.</summary>
    public bool CanChooseLoader => Image is null && Layout != UsbKeyLayout.Raw;

    /// <summary>Image Linux de la source ; null pour Windows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPersist))]
    [NotifyPropertyChangedFor(nameof(CanChooseLoader))]
    private LinuxImageInfo? _image;

    /// <summary>La session live garde ses changements sur la clé.</summary>
    [ObservableProperty]
    private bool _isPersistent;

    /// <summary>La copie brute garde l'étiquette de l'image.</summary>
    public bool HasLabel => Layout != UsbKeyLayout.Raw;

    public bool CanPersist => UsbKeyPlanner.CanPersist(Image);

    /// <summary>Montre aussi les disques internes.</summary>
    [ObservableProperty]
    private bool _showAllDisks;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    private IReadOnlyList<UsbDiskRow> _disks = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    private UsbDiskRow? _selectedDisk;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    private bool _isReading;

    /// <summary>Raison pour laquelle les disques n'ont pas pu être lus.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    private string? _diskError;

    /// <summary>Texte à la place d'une liste vide, ou null.</summary>
    public string? EmptyText =>
        Disks.Count > 0 || DiskError is not null ? null
        : IsReading ? "Lecture…"
        : ShowAllDisks ? "Aucun disque" : "Aucune clé USB";

    [ObservableProperty]
    private IReadOnlyList<ValidationIssue> _issues = [];

    /// <summary>Création lancée depuis cette boîte, ou déjà en cours à son ouverture.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    [NotifyPropertyChangedFor(nameof(StepText))]
    [NotifyPropertyChangedFor(nameof(ResultText))]
    [NotifyPropertyChangedFor(nameof(HasFailed))]
    private PlanRun? _run;

    public bool IsRunning => Run is { IsRunning: true };

    /// <summary>Les champs sont modifiables.</summary>
    public bool CanEdit => !IsRunning;

    /// <summary>Une autre exécution occupe NTLike.</summary>
    public string? BusyText => _runs.IsRunning && !IsRunning ? "Une exécution est en cours" : null;

    public string? StepText => Run switch
    {
        { IsRunning: true, IsCancelling: true } or { IsRunning: true, IsRollingBack: true } => Run.StateText,
        { IsRunning: true, CurrentStep: { } step } => step.Title,
        _ => null,
    };

    /// <summary>Résultat de la dernière création, ou null.</summary>
    public string? ResultText => Run switch
    {
        null or { IsRunning: true } => null,
        { State: PlanRunState.Succeeded or PlanRunState.SucceededWithWarnings } => "Clé prête",
        { State: PlanRunState.Cancelled } => HasErased ? "Annulé : la clé est inachevée" : "Annulé",
        _ => Run.Error ?? Run.StateText,
    };

    public bool HasFailed => Run is { State: PlanRunState.Failed or PlanRunState.CompletedWithErrors or PlanRunState.Cancelled };

    /// <summary>Attente avant de contrôler ce qui vient d'être saisi.</summary>
    internal TimeSpan CheckDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Dernier contrôle lancé.</summary>
    internal Task Checking { get; private set; } = Task.CompletedTask;

    private bool HasErased => Run?.Steps.FirstOrDefault(s => s.Step.Id == UsbKeyPlanner.EraseStepId) is { Status: not (RunStepStatus.Pending or RunStepStatus.NotRun) };

    private bool CanCreate => !_runs.IsRunning && !string.IsNullOrWhiteSpace(Source) && SelectedDisk is { CanSelect: true };

    private bool CanRefresh => !IsReading;

    private bool CanCancel => Run is { CanCancel: true };

    /// <summary>Remplit la boîte à son ouverture.</summary>
    public Task LoadAsync(string? source, string? name)
    {
        var layout = _build.Layout;
        Sources = new[] { source, layout.MediaDirectory, DeploymentLayout.NetworkKitMediaDirectory(layout) }
            .OfType<string>()
            .Where(p => p.Length > 0 && (p == source || _files.DirectoryExists(WinPath.Combine(p, "sources"))))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        Source = Sources.FirstOrDefault() ?? string.Empty;
        Label = UsbVolumeLabel.Suggest(string.IsNullOrWhiteSpace(name) ? _session.Preset.Output.IsoLabel : name);
        return RefreshAsync();
    }

    /// <summary>La boîte est fermée : l'exécution éventuelle continue sans elle.</summary>
    public void Close()
    {
        _isClosed = true;
        _checkNumber++;
        _runs.PropertyChanged -= OnRunsChanged;
        Observe(null);
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        IsReading = true;
        DiskError = null;
        try
        {
            _allDisks = await _reader.ReadAsync();
        }
        catch (UsbDiskException ex)
        {
            _allDisks = [];
            DiskError = ex.Message;
        }
        finally
        {
            IsReading = false;
        }

        ShowDisks();
        Check();
    }

    [RelayCommand]
    private void BrowseIso()
    {
        if (_dialogs.OpenFile("Image ISO", "Image ISO (*.iso)|*.iso", FolderOf(Source)) is { Length: > 0 } path)
        {
            Source = path;
        }
    }

    [RelayCommand]
    private void BrowseFolder()
    {
        if (_dialogs.OpenFolder("Dossier du support", FolderOf(Source)) is { Length: > 0 } path)
        {
            Source = path;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task CreateAsync()
    {
        if (SelectedDisk is not { } row)
        {
            return;
        }

        if (_preconditions.CheckHost().FirstOrDefault(p => p.Status == PreconditionStatus.Missing) is { } missing)
        {
            _dialogs.ShowWarning(DialogTitle, missing.Text);
            return;
        }

        // Le contrôle en attente ne doit pas remplacer celui-ci.
        _checkNumber++;
        await ReadImageAsync(CleanSource);
        var plan = await _build.CreateUsbPlanAsync(CreateRequest(row.Disk));
        Issues = plan.Issues;
        if (plan.HasErrors
            || _runs.IsRunning
            || !_dialogs.Confirm(DialogTitle, $"Effacer ce disque ?\n{UpperFirst(row.Disk.Identity)}\n{row.Disk.Contents}", isDanger: true))
        {
            return;
        }

        var run = _runs.RunAsync(plan, new PlanRunOptions());
        Observe(_runs.Current);
        await run;
        if (!_isClosed)
        {
            await RefreshAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _runs.Cancel();

    partial void OnSourceChanged(string value)
    {
        ShowDisks();
        Check();
    }

    partial void OnLabelChanged(string value) => Check();

    partial void OnLayoutChanged(UsbKeyLayout value)
    {
        if (!_updatingLayout)
        {
            _isLayoutChosen = true;
            Check();
        }
    }

    partial void OnIsPersistentChanged(bool value) => Check();

    partial void OnLoaderChanged(IsoBootCertificate? value) => Check();

    partial void OnShowAllDisksChanged(bool value) => ShowDisks();

    partial void OnSelectedDiskChanged(UsbDiskRow? value)
    {
        if (!_updatingRows)
        {
            Check();
        }
    }

    private UsbKeyRequest CreateRequest(UsbDisk disk) => new()
    {
        Source = CleanSource,
        Disk = disk,
        Label = Label,
        Layout = Layout,
        Linux = Image,
        Persistent = IsPersistent && CanPersist,
        Loader = CanChooseLoader ? Loader : null,
        WorkspaceRoot = _build.Layout.Root,
    };

    private string CleanSource => Source.Trim().Trim('"');

    /// <summary>Reconstruit la liste ; le disque choisi le reste, même si son numéro a changé.</summary>
    private void ShowDisks()
    {
        var selected = SelectedDisk?.Disk;
        var rows = _allDisks
            .Where(d => ShowAllDisks || d.IsRemovable)
            .Select(d => new UsbDiskRow(d, d.FindBlocker(CleanSource, _build.Layout.Root)))
            .ToList();
        _updatingRows = true;
        try
        {
            Disks = rows;
            SelectedDisk = rows.FirstOrDefault(r => r.CanSelect && selected is not null && IsSame(r.Disk, selected))
                ?? (rows.Count(r => r.CanSelect && r.Disk.IsRemovable) == 1 ? rows.First(r => r.CanSelect && r.Disk.IsRemovable) : null);
        }
        finally
        {
            _updatingRows = false;
        }
    }

    private static bool IsSame(UsbDisk a, UsbDisk b) =>
        a.DevicePath is null ? a.Number == b.Number : string.Equals(a.DevicePath, b.DevicePath, StringComparison.OrdinalIgnoreCase) && a.SizeBytes == b.SizeBytes;

    private void Check() => Checking = CheckAsync(++_checkNumber);

    /// <summary>Contrôle la place, l'étiquette et la taille des fichiers, sans rien toucher ; seul le dernier contrôle est montré.</summary>
    private async Task CheckAsync(int number)
    {
        if (CheckDelay > TimeSpan.Zero)
        {
            await Task.Delay(CheckDelay);
        }

        if (number != _checkNumber)
        {
            return;
        }

        await ReadImageAsync(CleanSource);
        if (number != _checkNumber)
        {
            return;
        }

        if (SelectedDisk is not { } row || string.IsNullOrWhiteSpace(Source))
        {
            Issues = [];
            return;
        }

        IReadOnlyList<ValidationIssue> issues;
        try
        {
            issues = (await _build.CreateUsbPlanAsync(CreateRequest(row.Disk))).Issues;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            issues = [new ValidationIssue(IssueSeverity.Error, UsbIssues.SourceNotFound, ex.Message)];
        }

        if (number == _checkNumber)
        {
            Issues = issues;
        }
    }

    /// <summary>Une image Linux se copie d'abord telle quelle : sa clé démarre comme son DVD, UEFI et BIOS.</summary>
    private async Task ReadImageAsync(string source)
    {
        if (_readSource == source)
        {
            return;
        }

        LinuxImageInfo? image = null;
        if (source.Length > 0 && LinuxSource.CanRead(source))
        {
            try
            {
                image = await Task.Run(() => _readLinux(source, null, CancellationToken.None));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or ArgumentException)
            {
                // Le contrôle qui suit dit ce qui ne va pas.
            }
        }

        if (source != CleanSource)
        {
            return;
        }

        (_readSource, Image) = (source, image);
        if (!_isLayoutChosen)
        {
            _updatingLayout = true;
            // D'un autre fichier qu'une ISO, comme un disque brut, seule la copie brute est possible.
            var isIso = source.EndsWith(".iso", StringComparison.OrdinalIgnoreCase);
            Layout = isIso ? image is not null ? UsbKeyLayout.Raw : UsbKeyLayout.MbrFat32 : _files.FileExists(source) ? UsbKeyLayout.Raw : UsbKeyLayout.MbrFat32;
            _updatingLayout = false;
        }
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
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(BusyText));
        OnPropertyChanged(nameof(StepText));
        OnPropertyChanged(nameof(ResultText));
        OnPropertyChanged(nameof(HasFailed));
        CreateCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    private static string? FolderOf(string path) => string.IsNullOrWhiteSpace(path) ? null : WinPath.GetDirectoryName(path.Trim());

    private static string UpperFirst(string text) => char.ToUpperInvariant(text[0]) + text[1..];
}
