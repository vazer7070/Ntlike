using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.Core.Dism;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>
/// Pilotes : sources à intégrer (dossiers ou fichiers INF, pilotes de ce PC), packs des constructeurs, contenu de ces sources, pilotes tiers et pilotes
/// fournis avec Windows à retirer.
/// </summary>
public sealed partial class DriversViewModel : PageViewModel
{
    private readonly IDialogService _dialogs;
    private readonly IPlanInputs _inputs;
    private readonly BusyService _busy;
    private readonly ActivityLog _log;
    private readonly IDismService _dism;
    private readonly IHardwareCollector _collector;
    private readonly IHostEnvironment _host;
    private readonly LatestTask _inspection = new();
    private bool _isActive;

    public DriversViewModel(
        ProjectSession session,
        IDialogService dialogs,
        IMessenger messenger,
        IPlanInputs inputs,
        BusyService busy,
        ActivityLog log,
        IDismService dism,
        IHostEnvironment host,
        DriverPacksViewModel packs,
        DriverHardwareViewModel hardware,
        IHardwareCollector collector,
        RemovalCatalogs removals)
        : base(session)
    {
        _dialogs = dialogs;
        _inputs = inputs;
        _busy = busy;
        _log = log;
        _dism = dism;
        _collector = collector;
        _host = host;
        Packs = packs;
        Hardware = hardware;
        hardware.Edited += (_, _) =>
        {
            Session.MarkDirty();
            Contents!.SourcesChanged();
        };
        hardware.Catalog.SourceAdded += (_, _) => Load();
        hardware.PackWanted += (_, model) =>
        {
            Packs.Search.Show(model.Computers[0].ToIdentity()?.ToQuery() ?? new DriverPackQuery { Model = model.Name }, model.Name);
            Packs.IsSelected = true;
        };
        NewSource = new PathEntryViewModel(Add) { Placeholder = @"{preset}\Pilotes ou D:\Pilotes\e1d.inf" };
        Contents = new DriverContentsViewModel(session, inputs, dialogs, busy, log);
        ThirdParty = new DriverRemovalViewModel(session, dialogs, messenger, busy, log, removals, inbox: false, session.MarkDirty);
        Inbox = new DriverRemovalViewModel(session, dialogs, messenger, busy, log, removals, inbox: true, session.MarkDirty);
        ThirdParty.TargetsChanged += (_, _) => Inbox.Reload();
        Inbox.TargetsChanged += (_, _) => ThirdParty.Reload();
        Load();
        session.PresetReplaced += (_, _) =>
        {
            Contents.Reset();
            Load();
            Packs.Reload();
            Hardware.Reset();
            InspectIfActive();
        };
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ProjectSession.Mounted))
            {
                OnPropertyChanged(nameof(HasImage));
            }

            switch (e.PropertyName)
            {
                case nameof(ProjectSession.PresetPath) or nameof(ProjectSession.MediaRoot):
                    InspectIfActive();
                    Hardware.Invalidate();
                    break;
                case nameof(ProjectSession.SelectedEdition):
                    RefreshOptions();
                    Contents.OptionsChanged();
                    Packs.Search.SourceChanged();
                    Hardware.Invalidate();
                    break;
                case nameof(ProjectSession.Mounted) when _isActive:
                    LoadImageAsync();
                    Hardware.Invalidate();
                    break;
            }
        };
        messenger.Register<DriversViewModel, ImageContentsChanged>(this, static (page, _) =>
        {
            if (page._isActive)
            {
                page.LoadImageAsync();
                page.Hardware.Invalidate();
            }
        });
    }

    public override string Title => "Pilotes";

    public override string Glyph => "\uE950";

    public override NavGroup Group => NavGroup.Integrate;

    public override int Order => 20;

    /// <summary>Délai avant la vérification des fichiers pendant une saisie (nul dans les tests).</summary>
    internal TimeSpan InspectionDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Fin de la vérification en cours.</summary>
    internal Task Inspection => _inspection.Completion;

    public ObservableCollection<DriverSourceItem> Sources { get; } = new();

    /// <summary>Packs des constructeurs.</summary>
    public DriverPacksViewModel Packs { get; }

    /// <summary>Matériel importé et pilote de chaque périphérique.</summary>
    public DriverHardwareViewModel Hardware { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    private DriverSourceItem? _selectedSource;

    /// <summary>Contenu des sources (fichiers INF).</summary>
    public DriverContentsViewModel Contents { get; }

    /// <summary>Pilotes tiers de l'image.</summary>
    public DriverRemovalViewModel ThirdParty { get; }

    /// <summary>Pilotes fournis avec Windows.</summary>
    public DriverRemovalViewModel Inbox { get; }

    /// <summary>Saisie libre d'un chemin.</summary>
    public PathEntryViewModel NewSource { get; }

    private DriverOptions Options => Session.Preset.Drivers;

    private ImageArchitecture Architecture => DriverContentsViewModel.TargetArchitecture(Session);

    /// <summary>Un pilote qui ne déclare pas l'architecture de l'image est ignoré.</summary>
    public bool SkipArchitectureMismatch
    {
        get => Options.SkipArchitectureMismatch;
        set
        {
            if (Options.SkipArchitectureMismatch != value)
            {
                Options.SkipArchitectureMismatch = value;
                Session.MarkDirty();
                OnPropertyChanged();
                Contents.OptionsChanged();
            }
        }
    }

    /// <summary>Ne garde que le meilleur pilote de chaque famille parmi les sources.</summary>
    public bool SkipDuplicates
    {
        get => Options.SkipDuplicates;
        set
        {
            if (Options.SkipDuplicates != value)
            {
                Options.SkipDuplicates = value;
                Session.MarkDirty();
                OnPropertyChanged();
                Contents.OptionsChanged();
                Hardware.Invalidate();
            }
        }
    }

    /// <summary>L'export de ce PC ne garde que les pilotes de son matériel.</summary>
    [ObservableProperty]
    private bool _exportsOnlyUsed;

    /// <summary>Accepte les pilotes sans signature (<c>/ForceUnsigned</c>).</summary>
    public bool ForceUnsigned
    {
        get => Options.ForceUnsigned;
        set
        {
            if (Options.ForceUnsigned == value)
            {
                return;
            }

            if (value && Session.Settings.ConfirmRiskyRemovals && !_dialogs.Confirm(
                    "Accepter les pilotes non signés",
                    "Windows 64 bits ne charge pas un pilote non signé, sauf en mode test. Les intégrer quand même ?",
                    isDanger: true))
            {
                OnPropertyChanged();
                return;
            }

            Options.ForceUnsigned = value;
            Session.MarkDirty();
            RefreshOptions();
            Hardware.Invalidate();
        }
    }

    /// <summary>Remarque sur <c>/ForceUnsigned</c>, ou null.</summary>
    public string? ForceUnsignedNotice => !ForceUnsigned ? null
        : Architecture == ImageArchitecture.Amd64 ? "Windows 64 bits ne charge ces pilotes qu'en mode test."
        : $"Sans effet : DISM ne l'accepte que pour x64, l'édition est {IntegrationText.Architecture(Architecture)}.";

    public override async Task OnActivatedAsync()
    {
        _isActive = true;
        Load();
        Packs.Activate();
        Hardware.Activate();
        await Task.WhenAll(Inspect(TimeSpan.Zero), LoadImageAsync());
    }

    public override void OnDeactivated()
    {
        _isActive = false;
        _inspection.Cancel();
        Packs.Deactivate();
        Hardware.Deactivate();
        ThirdParty.Image.Cancel();
        Inbox.Image.Cancel();
        IsBusy = false;
    }

    /// <summary>Ajoute des dossiers et des fichiers .inf (boîtes de dialogue, glisser-déposer).</summary>
    /// <returns>Nombre de sources ajoutées.</returns>
    public int AddPaths(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var added = 0;
        var rejected = new List<string>();
        foreach (var path in paths.Select(IntegrationPaths.Clean).Where(p => p.Length > 0))
        {
            var isInf = WinPath.GetExtension(path).Equals(".inf", StringComparison.OrdinalIgnoreCase);
            if (!isInf && !_inputs.DirectoryExists(path))
            {
                rejected.Add(WinPath.GetFileName(path));
                continue;
            }

            if (Options.Sources.Any(s => s is not null && WinPath.EqualsPath(s.Path, path)))
            {
                SelectedSource = Sources.FirstOrDefault(s => WinPath.EqualsPath(s.Model.Path, path));
                continue;
            }

            Append(new DriverSource { Path = path });
            added++;
        }

        if (added > 0)
        {
            Edited();
        }

        if (rejected.Count > 0)
        {
            _dialogs.ShowWarning(
                Title,
                $"Ni dossier, ni fichier .inf : {IntegrationText.Join(rejected)}. Décompressez d'abord les archives.");
        }

        return added;
    }

    /// <summary>Saisie libre : le chemin est ajouté même s'il n'existe pas (encore) sur cet ordinateur.</summary>
    private void Add(string path)
    {
        if (Sources.FirstOrDefault(s => WinPath.EqualsPath(s.Model.Path, path)) is { } existing)
        {
            SelectedSource = existing;
            return;
        }

        Append(new DriverSource { Path = path });
        Edited();
    }

    private void Append(DriverSource model)
    {
        Options.Sources.Add(model);
        var item = CreateItem(model);
        Sources.Add(item);
        SelectedSource = item;
    }

    [RelayCommand]
    private void AddFolder()
    {
        if (_dialogs.OpenFolder("Ajouter un dossier de pilotes", InitialDirectory()) is { Length: > 0 } folder)
        {
            AddPaths([folder]);
        }
    }

    [RelayCommand]
    private void AddFiles() => AddPaths(_dialogs.OpenFiles("Ajouter des pilotes", DriverSourceItem.FileFilter, InitialDirectory()));

    /// <summary>Copie les pilotes tiers de ce PC dans un dossier à son nom, rangés par classe, et l'ajoute aux sources.</summary>
    [RelayCommand(IncludeCancelCommand = true)]
    private Task ExportHostDriversAsync(CancellationToken cancellationToken) =>
        ExportAsync("Exporter les pilotes de ce PC", DismImageRef.Online, Environment.MachineName, ExportsOnlyUsed, cancellationToken);

    /// <summary>Une image est montée.</summary>
    public bool HasImage => Session.Mounted is not null;

    /// <summary>Copie les pilotes tiers de l'image montée.</summary>
    [RelayCommand(IncludeCancelCommand = true)]
    private Task ExportImageDriversAsync(CancellationToken cancellationToken) => Session.Mounted is not { } mounted ? Task.CompletedTask
        : ExportAsync("Exporter les pilotes de l'image", mounted.ImageRef, SafeFileName.From(mounted.DisplayName, "Image"), onlyUsed: false, cancellationToken);

    private async Task ExportAsync(string title, DismImageRef image, string name, bool onlyUsed, CancellationToken cancellationToken)
    {
        if (!_host.IsWindows || !_host.IsElevated)
        {
            _dialogs.ShowWarning(title, _host.IsWindows ? "Relancez NTLike en tant qu'administrateur." : "Disponible sous Windows seulement.");
            return;
        }

        if (_dialogs.OpenFolder(title, InitialDirectory()) is not { Length: > 0 } parent)
        {
            return;
        }

        var folder = OperatingSystem.IsWindows() || !System.IO.Path.IsPathRooted(parent) ? WinPath.Combine(parent, name) : System.IO.Path.Combine(parent, name);
        using var operation = _busy.Begin("Export des pilotes…");
        try
        {
            var computer = onlyUsed ? await Task.Run(() => _collector.ReadAsync(cancellationToken), cancellationToken) : null;
            var result = await DriverExport.RunAsync(_dism, image, folder, computer, new Progress<double>(p => _busy.Report(p)), cancellationToken);
            _log.Success($"{IntegrationText.Count(result.Drivers.Count, "pilote exporté", "pilotes exportés")} dans {folder}"
                + (result.LeftOut.Count == 0 ? "." : $", {result.LeftOut.Count} sans usage."));
            Add(folder);
        }
        catch (OperationCanceledException)
        {
            _log.Warning("Export des pilotes annulé.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var reason = ex is DismException { Explanation: { Length: > 0 } explanation } ? explanation : ex.Message;
            _log.Error($"Export des pilotes impossible : {reason}");
            _dialogs.ShowError(title, reason);
        }
    }

    private bool HasSelection => SelectedSource is not null;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove()
    {
        if (SelectedSource is not { } item)
        {
            return;
        }

        var index = Sources.IndexOf(item);
        Options.Sources.Remove(item.Model);
        Sources.Remove(item);
        SelectedSource = Sources.Count == 0 ? null : Sources[Math.Min(index, Sources.Count - 1)];
        Edited();
    }

    /// <summary>Vérifie de nouveau les fichiers.</summary>
    [RelayCommand]
    private Task RefreshAsync() => Inspect(TimeSpan.Zero);

    /// <summary>Recrée la liste depuis le preset, en conservant la sélection.</summary>
    private void Load()
    {
        var selected = SelectedSource?.Model;
        var index = SelectedSource is null ? 0 : Sources.IndexOf(SelectedSource);
        Sources.Clear();
        foreach (var model in Options.Sources.Where(s => s is not null))
        {
            Sources.Add(CreateItem(model));
        }

        SelectedSource = Sources.FirstOrDefault(s => ReferenceEquals(s.Model, selected))
            ?? (Sources.Count == 0 ? null : Sources[Math.Clamp(index, 0, Sources.Count - 1)]);
        ThirdParty.Reload();
        Inbox.Reload();
        Contents.SourcesChanged();
        Hardware.Reload();
        RefreshOptions();
    }

    private DriverSourceItem CreateItem(DriverSource model) => new(model, _dialogs, () => IntegrationPaths.FromSession(Session), Edited);

    /// <summary>Une source a changé : le preset est déjà à jour.</summary>
    private void Edited()
    {
        Session.MarkDirty();
        Contents.SourcesChanged();
        Hardware.Invalidate();
        Inspect(InspectionDelay);
    }

    private void RefreshOptions()
    {
        OnPropertyChanged(nameof(SkipArchitectureMismatch));
        OnPropertyChanged(nameof(SkipDuplicates));
        OnPropertyChanged(nameof(ForceUnsigned));
        OnPropertyChanged(nameof(ForceUnsignedNotice));
    }

    private string? InitialDirectory()
    {
        var paths = IntegrationPaths.FromSession(Session);
        var last = paths.Resolve(Sources.LastOrDefault()?.Model.Path);
        return last is null ? paths.PresetDirectory : WinPath.GetDirectoryName(last) ?? last;
    }

    private Task LoadImageAsync() => Task.WhenAll(ThirdParty.Image.LoadAsync(), Inbox.Image.LoadAsync());

    private void InspectIfActive()
    {
        if (_isActive)
        {
            Inspect(TimeSpan.Zero);
        }
    }

    /// <summary>Vérifie en arrière-plan que les sources existent et compte leurs fichiers INF.</summary>
    private Task Inspect(TimeSpan delay) => _inspection.Start(async cancellationToken =>
    {
        IsBusy = true;
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken);
            }

            var paths = IntegrationPaths.FromSession(Session);
            var items = Sources.ToList();
            var requests = items.Select(i => DriverSourceRequest.From(i.Model, paths)).ToList();
            var states = await Task.Run(
                () => requests.Select(r => DriverSourceAnalyzer.Inspect(r, new AnalysisInputs(_inputs, cancellationToken))).ToList(),
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            StatusMessage = null;
            foreach (var (item, state) in items.Zip(states))
            {
                item.ApplyState(state, item.Enabled ? IntegrationText.UnprocessedTargets(item.Model.Targets, Session.Preset.BootImage) : null);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            StatusMessage = $"Vérification des sources impossible : {ex.Message}";
            _log.Warning(StatusMessage);
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                IsBusy = false;
            }
        }
    });
}
