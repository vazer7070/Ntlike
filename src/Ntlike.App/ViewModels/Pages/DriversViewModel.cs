using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>
/// Pilotes : sources à intégrer (dossiers ou fichiers INF), contenu de ces sources, options d'intégration et suppression de
/// pilotes tiers de l'image.
/// </summary>
public sealed partial class DriversViewModel : PageViewModel
{
    private readonly IDialogService _dialogs;
    private readonly IPlanInputs _inputs;
    private readonly ActivityLog _log;
    private readonly LatestTask _inspection = new();
    private bool _isActive;

    public DriversViewModel(ProjectSession session, IDialogService dialogs, IMessenger messenger, IPlanInputs inputs, BusyService busy, ActivityLog log)
        : base(session)
    {
        _dialogs = dialogs;
        _inputs = inputs;
        _log = log;
        Contents = new DriverContentsViewModel(session, inputs, dialogs, busy, log);
        Removal = new DriverRemovalViewModel(session, dialogs, messenger, busy, log, session.MarkDirty);
        Load();
        session.PresetReplaced += (_, _) =>
        {
            Contents.Reset();
            Load();
            InspectIfActive();
        };
        session.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(ProjectSession.PresetPath) or nameof(ProjectSession.MediaRoot):
                    InspectIfActive();
                    break;
                case nameof(ProjectSession.SelectedEdition):
                    RefreshOptions();
                    Contents.OptionsChanged();
                    break;
                case nameof(ProjectSession.Mounted) when _isActive:
                    Removal.Image.LoadAsync();
                    break;
            }
        };
        messenger.Register<DriversViewModel, ImageContentsChanged>(this, static (page, _) =>
        {
            if (page._isActive)
            {
                page.Removal.Image.LoadAsync();
            }
        });
    }

    public override string Title => "Pilotes";

    public override string? Subtitle => "Ajoutez à l'image les pilotes de vos ordinateurs, ou retirez ceux dont elle n'a plus besoin.";

    public override string Glyph => "\uE950";

    public override NavGroup Group => NavGroup.Integrate;

    public override int Order => 20;

    /// <summary>Délai avant la vérification des fichiers pendant une saisie (nul dans les tests).</summary>
    internal TimeSpan InspectionDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Fin de la vérification en cours.</summary>
    internal Task Inspection => _inspection.Completion;

    public ObservableCollection<DriverSourceItem> Sources { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    private DriverSourceItem? _selectedSource;

    /// <summary>Contenu des sources (fichiers INF).</summary>
    public DriverContentsViewModel Contents { get; }

    /// <summary>Pilotes tiers à supprimer.</summary>
    public DriverRemovalViewModel Removal { get; }

    private DriverOptions Options => Session.Preset.Drivers;

    private ImageArchitecture Architecture => DriverContentsViewModel.TargetArchitecture(Session);

    public string Summary
    {
        get
        {
            var disabled = Sources.Count(s => !s.Enabled);
            return Sources.Count == 0
                ? string.Empty
                : $"{IntegrationText.Count(Sources.Count, "source")}{(disabled > 0 ? $", dont {IntegrationText.Count(disabled, "désactivée")}" : string.Empty)}. Elles sont intégrées dans l'ordre de la liste.";
        }
    }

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
                    "Windows 64 bits refuse de charger un pilote non signé (sauf en mode test) et son origine n'est pas vérifiable. Les intégrer quand même ?",
                    isDanger: true))
            {
                OnPropertyChanged();
                return;
            }

            Options.ForceUnsigned = value;
            Session.MarkDirty();
            RefreshOptions();
        }
    }

    /// <summary>Architecture à laquelle les pilotes sont comparés.</summary>
    public string ArchitectureText => Session.SelectedEdition is { } edition && edition.Architecture != ImageArchitecture.Unknown
        ? $"Édition choisie : {edition.Name} ({IntegrationText.Architecture(Architecture)})."
        : "Aucune édition choisie : l'image est supposée x64.";

    /// <summary>L'option « non signés » n'existe pas pour l'architecture de l'édition choisie : avertissement, ou null.</summary>
    public string? ForceUnsignedNotice => ForceUnsigned && Architecture != ImageArchitecture.Amd64
        ? $"Sans effet sur l'édition choisie : DISM n'accepte les pilotes non signés que dans une image x64, celle-ci est {IntegrationText.Architecture(Architecture)}."
        : null;

    public override async Task OnActivatedAsync()
    {
        _isActive = true;
        Load();
        await Task.WhenAll(Inspect(TimeSpan.Zero), Removal.Image.LoadAsync());
    }

    public override void OnDeactivated()
    {
        _isActive = false;
        _inspection.Cancel();
        Removal.Image.Cancel();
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

            var model = new DriverSource { Path = path };
            Options.Sources.Add(model);
            var item = CreateItem(model);
            Sources.Add(item);
            SelectedSource = item;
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
                $"Fichiers ignorés : {IntegrationText.Join(rejected)}.\n\nAjoutez des dossiers de pilotes ou des fichiers .inf. "
                    + "Les archives et les programmes d'installation des constructeurs (.zip, .cab, .exe) doivent d'abord être décompressés dans un dossier.");
        }

        return added;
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
        Removal.Reload();
        Contents.SourcesChanged();
        OnPropertyChanged(nameof(Summary));
        RefreshOptions();
    }

    private DriverSourceItem CreateItem(DriverSource model) => new(model, _dialogs, () => IntegrationPaths.FromSession(Session), Edited);

    /// <summary>Une source a changé : le preset est déjà à jour.</summary>
    private void Edited()
    {
        Session.MarkDirty();
        OnPropertyChanged(nameof(Summary));
        Contents.SourcesChanged();
        Inspect(InspectionDelay);
    }

    private void RefreshOptions()
    {
        OnPropertyChanged(nameof(SkipArchitectureMismatch));
        OnPropertyChanged(nameof(ForceUnsigned));
        OnPropertyChanged(nameof(ArchitectureText));
        OnPropertyChanged(nameof(ForceUnsignedNotice));
    }

    private string? InitialDirectory()
    {
        var paths = IntegrationPaths.FromSession(Session);
        var last = paths.Resolve(Sources.LastOrDefault()?.Model.Path);
        return last is null ? paths.PresetDirectory : WinPath.GetDirectoryName(last) ?? last;
    }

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
