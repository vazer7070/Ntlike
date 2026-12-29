using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>
/// Mises à jour : fichiers .msu et .cab ou dossiers à intégrer, images ciblées, ordre d'intégration (aperçu calculé par le
/// moteur) et nettoyage du magasin de composants.
/// </summary>
public sealed partial class UpdatesViewModel : PageViewModel
{
    /// <summary>Page des images de démarrage (WinRE et boot.wim n'y sont traités que sur demande).</summary>
    private const string BootImagePage = "BootImageViewModel";

    private readonly IDialogService _dialogs;
    private readonly IMessenger _messenger;
    private readonly IPlanInputs _inputs;
    private readonly ActivityLog _log;
    private readonly LatestTask _analysis = new();
    private bool _isActive;

    public UpdatesViewModel(
        ProjectSession session, IDialogService dialogs, IMessenger messenger, IPlanInputs inputs, ActivityLog log,
        IUpdateCatalog catalog, OnlineUpdateDownloader downloader, IShellService shell, UpdateStorage storage)
        : base(session)
    {
        _dialogs = dialogs;
        _messenger = messenger;
        _inputs = inputs;
        _log = log;
        NewPackage = new PathEntryViewModel(Add) { Placeholder = @"{preset}\MisesAJour ou D:\MAJ\kb5043080.msu" };
        Online = new OnlineUpdatesViewModel(session, catalog, downloader, dialogs, shell, log, AddPackages);
        Extras = new UpdateComponentsViewModel(session, dialogs, storage, log);
        Load();
        session.PresetReplaced += (_, _) =>
        {
            Load();
            Online.Reload();
            Extras.Reload();
            AnalyzeIfActive();
        };
        session.PropertyChanged += (_, e) =>
        {
            // « Enregistrer sous » change la valeur de {preset} ; l'ouverture d'une source peut se terminer page affichée.
            if (e.PropertyName is nameof(ProjectSession.PresetPath) or nameof(ProjectSession.MediaRoot) or nameof(ProjectSession.SelectedEdition))
            {
                AnalyzeIfActive();
            }

            if (e.PropertyName is nameof(ProjectSession.SourcePath) or nameof(ProjectSession.SelectedEdition)
                or nameof(ProjectSession.Mounted) or nameof(ProjectSession.InstallImagePath))
            {
                Online.SourceChanged();
            }
        };
    }

    public override string Title => "Mises à jour";

    public override string Glyph => "\uE895";

    public override NavGroup Group => NavGroup.Integrate;

    public override int Order => 10;

    /// <summary>Délai avant l'analyse pendant une saisie (nul dans les tests).</summary>
    internal TimeSpan AnalysisDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Fin de l'analyse en cours.</summary>
    internal Task Analysis => _analysis.Completion;

    /// <summary>Paquets, dans l'ordre d'intégration quand l'ordre est manuel, sinon dans l'ordre d'ajout.</summary>
    public ObservableCollection<UpdatePackageItem> Packages { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand), nameof(MoveUpCommand), nameof(MoveDownCommand))]
    private UpdatePackageItem? _selectedPackage;

    /// <summary>Aperçu de l'ordre d'intégration, par image.</summary>
    public ObservableCollection<UpdateOrderImage> OrderImages { get; } = new();

    /// <summary>Remarques générales (points de contrôle copiés, .NET après NetFx3…).</summary>
    public IssueListViewModel Notes { get; } = new();

    /// <summary>Saisie libre d'un chemin.</summary>
    public PathEntryViewModel NewPackage { get; }

    /// <summary>Mises à jour du catalogue Microsoft.</summary>
    public OnlineUpdatesViewModel Online { get; }

    /// <summary>Antivirus, composants publiés à part et fichiers gardés.</summary>
    public UpdateComponentsViewModel Extras { get; }

    private UpdateOptions Options => Session.Preset.Updates;

    /// <summary>L'ordre documenté par Microsoft est appliqué ; sinon celui de la liste.</summary>
    public bool AutoOrder
    {
        get => Options.AutoOrder;
        set
        {
            if (Options.AutoOrder == value)
            {
                return;
            }

            Options.AutoOrder = value;
            SortForDisplay();
            Edited();
        }
    }

    public bool ManualOrder
    {
        get => !AutoOrder;
        set => AutoOrder = !value;
    }

    /// <summary>Un ordre imposé dans le preset l'emporte sur l'ordre automatique, pour toute l'image.</summary>
    public bool HasForcedOrders => AutoOrder && Options.Packages.Any(p => p?.Order is not null);

    /// <summary>Nettoie le magasin de composants après l'intégration.</summary>
    public bool StartComponentCleanup
    {
        get => Options.StartComponentCleanup;
        set
        {
            if (Options.StartComponentCleanup == value)
            {
                return;
            }

            Options.StartComponentCleanup = value;
            if (!value)
            {
                Options.ResetBase = false;
            }

            Edited();
        }
    }

    /// <summary>
    /// Rend les mises à jour définitives (<c>/ResetBase</c>). DISM n'accepte l'option qu'avec le nettoyage : la cocher le demande
    /// aussi.
    /// </summary>
    public bool ResetBase
    {
        get => Options.ResetBase;
        set
        {
            if (Options.ResetBase == value)
            {
                return;
            }

            if (value && Session.Settings.ConfirmRiskyRemovals && !_dialogs.Confirm(
                    "Rendre les mises à jour définitives",
                    "Les mises à jour intégrées ne pourront plus être désinstallées. Continuer ?",
                    isDanger: true))
            {
                OnPropertyChanged();
                return;
            }

            Options.ResetBase = value;
            Options.StartComponentCleanup |= value;
            Edited();
        }
    }

    /// <summary>Confie <c>/ResetBase</c> au poste installé, en arrière-plan.</summary>
    public bool ResetBaseAtFirstStart
    {
        get => Options.ResetBaseAtFirstStart;
        set
        {
            if (Options.ResetBaseAtFirstStart == value)
            {
                return;
            }

            Options.ResetBaseAtFirstStart = value;
            Edited();
        }
    }

    /// <summary>Option sans effet dans un preset écrit à la main, ou null.</summary>
    public string? CleanupNotice => ResetBase && !StartComponentCleanup ? "/ResetBase n'a d'effet qu'avec le nettoyage." : null;

    /// <summary>« 5 paquets, 1 désactivé ».</summary>
    public string Summary
    {
        get
        {
            var disabled = Packages.Count(p => !p.Enabled);
            return Packages.Count == 0 ? string.Empty
                : IntegrationText.Count(Packages.Count, "paquet") + (disabled > 0 ? $", {IntegrationText.Count(disabled, "désactivé")}" : string.Empty);
        }
    }

    public override Task OnActivatedAsync()
    {
        _isActive = true;
        Load();
        Online.Activate();
        Extras.Reload();
        _ = Extras.ReadStorage();
        return Analyze(TimeSpan.Zero);
    }

    public override void OnDeactivated()
    {
        _isActive = false;
        Online.Deactivate();
        _analysis.Cancel();
        IsBusy = false;
    }

    /// <summary>Ajoute des fichiers .msu ou .cab et des dossiers (boîtes de dialogue, glisser-déposer).</summary>
    /// <returns>Nombre de paquets ajoutés.</returns>
    public int AddPaths(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var added = 0;
        var rejected = new List<string>();
        foreach (var path in paths.Select(IntegrationPaths.Clean).Where(p => p.Length > 0))
        {
            var isPackage = UpdateClassifier.PackageExtensions.Contains(WinPath.GetExtension(path).ToLowerInvariant());
            if (!isPackage && !_inputs.DirectoryExists(path))
            {
                rejected.Add(WinPath.GetFileName(path));
                continue;
            }

            if (Options.Packages.Any(p => p is not null && WinPath.EqualsPath(p.Path, path)))
            {
                SelectedPackage = Packages.FirstOrDefault(p => WinPath.EqualsPath(p.Model.Path, path));
                continue;
            }

            Append(path, isPackage);
            added++;
        }

        if (added > 0)
        {
            SortForDisplay();
            Edited();
        }

        if (rejected.Count > 0)
        {
            _dialogs.ShowWarning(
                Title,
                $"Ni dossier, ni paquet .msu ou .cab : {IntegrationText.Join(rejected)}.");
        }

        return added;
    }

    /// <summary>Paquets téléchargés, avec leur type et leurs images.</summary>
    private void AddPackages(IReadOnlyList<UpdatePackage> packages)
    {
        foreach (var model in packages)
        {
            var existing = Options.Packages.FirstOrDefault(o => o is { Enabled: true } && o.Kind == model.Kind && WinPath.EqualsPath(o.Path, model.Path));
            if (existing is null)
            {
                Options.Packages.Add(model);
            }
            else
            {
                existing.Targets |= model.Targets;
                existing.Editions = existing.Editions is { Count: > 0 } known && model.Editions is { Count: > 0 } more
                    ? [.. known.Union(more, StringComparer.OrdinalIgnoreCase)]
                    : [];
            }
        }

        Load();
        Session.MarkDirty();
        if (_isActive)
        {
            Analyze(TimeSpan.Zero);
        }
    }

    /// <summary>Saisie libre : le chemin est ajouté même s'il n'existe pas (encore) sur cet ordinateur.</summary>
    private void Add(string path)
    {
        if (Packages.FirstOrDefault(p => WinPath.EqualsPath(p.Model.Path, path)) is { } existing)
        {
            SelectedPackage = existing;
            return;
        }

        Append(path, UpdateClassifier.PackageExtensions.Contains(WinPath.GetExtension(path).ToLowerInvariant()));
        SortForDisplay();
        Edited();
    }

    private void Append(string path, bool isPackage)
    {
        var model = new UpdatePackage { Path = path, Targets = DefaultTargets(path, isPackage) };
        Options.Packages.Add(model);
        var item = CreateItem(model);
        Packages.Add(item);
        SelectedPackage = item;
    }

    [RelayCommand]
    private void AddFiles() =>
        AddPaths(_dialogs.OpenFiles("Ajouter des mises à jour", UpdatePackageItem.FileFilter, InitialDirectory()));

    [RelayCommand]
    private void AddFolder()
    {
        if (_dialogs.OpenFolder("Ajouter un dossier de mises à jour", InitialDirectory()) is { Length: > 0 } folder)
        {
            AddPaths([folder]);
        }
    }

    private bool HasSelection => SelectedPackage is not null;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove()
    {
        if (SelectedPackage is not { } item)
        {
            return;
        }

        var index = Packages.IndexOf(item);
        Options.Packages.Remove(item.Model);
        Packages.Remove(item);
        SelectedPackage = Packages.Count == 0 ? null : Packages[Math.Min(index, Packages.Count - 1)];
        Edited();
    }

    /// <summary>Déplacer un paquet passe à l'ordre manuel, à partir de l'ordre affiché.</summary>
    private bool CanMoveUp => SelectedPackage is { } item && Packages.IndexOf(item) > 0;

    private bool CanMoveDown => SelectedPackage is { } item && Packages.IndexOf(item) < Packages.Count - 1;

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => Move(-1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => Move(1);

    private bool CanSort => Packages.Count > 1;

    /// <summary>Range la liste par type, dans l'ordre de l'intégration automatique, comme point de départ d'un ordre manuel.</summary>
    [RelayCommand(CanExecute = nameof(CanSort))]
    private void SortRecommended()
    {
        var sorted = Packages
            .Select((item, index) => (Item: item, Index: index, Info: item.IsFolder
                ? UpdateClassifier.ClassifyFolder(item.Model.Path.Length > 0 ? item.Model.Path : "?", item.Model.Kind)
                : item.SingleFile ?? UpdateClassifier.Classify(item.Model.Path.Length > 0 ? item.Model.Path : "?", item.Model.Kind)))
            .OrderBy(x => RecommendedRank(x.Info.Kind))
            .ThenBy(x => x.Info.KbNumber ?? int.MaxValue)
            .ThenBy(x => x.Index)
            .Select(x => x.Item)
            .ToList();
        Reorder(sorted);
    }

    /// <summary>Retire les ordres imposés : l'ordre automatique (ou celui de la liste) s'applique de nouveau.</summary>
    [RelayCommand]
    private void ClearOrders()
    {
        foreach (var item in Packages)
        {
            item.Model.Order = null;
            item.RefreshOrder();
        }

        Edited();
    }

    /// <summary>Relit les fichiers et les dossiers.</summary>
    [RelayCommand]
    private Task RefreshAsync() => Analyze(TimeSpan.Zero);

    [RelayCommand]
    private void GoToBootImage() => _messenger.Send(new NavigateToPageNamedRequest(BootImagePage));

    /// <summary>Recrée la liste depuis le preset, en conservant la sélection.</summary>
    private void Load()
    {
        var selected = SelectedPackage?.Model;
        var index = SelectedPackage is null ? 0 : Packages.IndexOf(SelectedPackage);
        Packages.Clear();
        foreach (var model in DisplayOrder(Options.Packages.Where(p => p is not null)))
        {
            Packages.Add(CreateItem(model));
        }

        SelectedPackage = Packages.FirstOrDefault(p => ReferenceEquals(p.Model, selected))
            ?? (Packages.Count == 0 ? null : Packages[Math.Clamp(index, 0, Packages.Count - 1)]);
        RefreshState();
    }

    private UpdatePackageItem CreateItem(UpdatePackage model) =>
        new(model, _dialogs, () => IntegrationPaths.FromSession(Session), Edited, OnOrderEdited);

    /// <summary>Une option a changé : le preset est déjà à jour.</summary>
    private void Edited()
    {
        Session.MarkDirty();
        RefreshState();
        Online.MarkPreset();
        Analyze(AnalysisDelay);
    }

    private void RefreshState()
    {
        OnPropertyChanged(nameof(AutoOrder));
        OnPropertyChanged(nameof(ManualOrder));
        OnPropertyChanged(nameof(HasForcedOrders));
        OnPropertyChanged(nameof(StartComponentCleanup));
        OnPropertyChanged(nameof(ResetBase));
        OnPropertyChanged(nameof(ResetBaseAtFirstStart));
        OnPropertyChanged(nameof(CleanupNotice));
        OnPropertyChanged(nameof(Summary));
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
        SortRecommendedCommand.NotifyCanExecuteChanged();
    }

    // ----- Ordre -----

    /// <summary>
    /// Ordre d'affichage : celui de l'intégration quand il est manuel (ordre imposé d'abord, puis position dans la liste),
    /// sinon celui du preset.
    /// </summary>
    private IEnumerable<UpdatePackage> DisplayOrder(IEnumerable<UpdatePackage> packages) =>
        ManualOrder ? packages.OrderBy(p => p.Order ?? int.MaxValue) : packages;

    private void SortForDisplay()
    {
        var sorted = DisplayOrder(Options.Packages.Where(p => p is not null)).ToList();
        var selected = SelectedPackage;
        for (var i = 0; i < sorted.Count; i++)
        {
            var current = Packages.IndexOf(Packages.First(p => ReferenceEquals(p.Model, sorted[i])));
            if (current != i)
            {
                Packages.Move(current, i);
            }
        }

        SelectedPackage = selected;
    }

    private void OnOrderEdited(UpdatePackageItem item)
    {
        SortForDisplay();
        RefreshState();
    }

    private void Move(int offset)
    {
        if (SelectedPackage is not { } item)
        {
            return;
        }

        var sequence = Packages.ToList();
        var index = sequence.IndexOf(item);
        var target = index + offset;
        if (index < 0 || target < 0 || target >= sequence.Count)
        {
            return;
        }

        sequence.RemoveAt(index);
        sequence.Insert(target, item);
        Reorder(sequence);
    }

    /// <summary>
    /// Écrit une nouvelle séquence dans le preset. Si des ordres sont imposés, ils sont renumérotés (10, 20, 30…) pour dire
    /// la même chose que la liste.
    /// </summary>
    private void Reorder(IReadOnlyList<UpdatePackageItem> sequence)
    {
        var numbered = sequence.Any(p => p.Model.Order is not null);
        Options.AutoOrder = false;
        Options.Packages.Clear();
        for (var i = 0; i < sequence.Count; i++)
        {
            Options.Packages.Add(sequence[i].Model);
            if (numbered)
            {
                sequence[i].Model.Order = (i + 1) * 10;
                sequence[i].RefreshOrder();
            }
        }

        SortForDisplay();
        Edited();
    }

    /// <summary>Même ordre de types que l'ordre automatique du moteur.</summary>
    private static int RecommendedRank(UpdateKind kind) => kind switch
    {
        UpdateKind.ServicingStack => 0,
        UpdateKind.LanguagePack => 1,
        UpdateKind.FeatureOnDemand => 2,
        UpdateKind.Checkpoint => 3,
        UpdateKind.Cumulative => 4,
        UpdateKind.WinPEComponent => 5,
        UpdateKind.SafeOS => 6,
        UpdateKind.Enablement => 7,
        UpdateKind.DotNet => 9,
        UpdateKind.SetupDynamicUpdate => 10,
        _ => 8,
    };

    /// <summary>
    /// Images ciblées par défaut : l'image d'installation, sauf pour un paquet qui n'y a pas sa place (mise à jour dynamique
    /// Safe OS pour WinRE, composant Windows PE pour boot.wim).
    /// </summary>
    private static ImageTargets DefaultTargets(string path, bool isPackage)
    {
        var kind = (isPackage ? UpdateClassifier.Classify(path) : UpdateClassifier.ClassifyFolder(path)).Kind;
        return kind switch
        {
            UpdateKind.SafeOS => ImageTargets.WinRE,
            UpdateKind.WinPEComponent => ImageTargets.BootWinPE,
            _ => ImageTargets.Install,
        };
    }

    private string? InitialDirectory()
    {
        var paths = IntegrationPaths.FromSession(Session);
        var last = paths.Resolve(Packages.LastOrDefault()?.Model.Path);
        return last is null ? paths.PresetDirectory : WinPath.GetDirectoryName(last) ?? last;
    }

    // ----- Analyse -----

    private void AnalyzeIfActive()
    {
        if (_isActive)
        {
            Analyze(TimeSpan.Zero);
        }
    }

    /// <summary>Analyse la liste en arrière-plan ; une nouvelle modification remplace l'analyse en cours.</summary>
    private Task Analyze(TimeSpan delay) => _analysis.Start(async cancellationToken =>
    {
        IsBusy = true;
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken);
            }

            var request = UpdateAnalyzer.CreateRequest(Session);
            var models = Options.Packages.ToList();
            var result = await Task.Run(() => UpdateAnalyzer.Analyze(request, _inputs, cancellationToken), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Apply(models, result);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            Apply([], UpdateAnalysis.Empty);
            StatusMessage = $"Analyse impossible : {ex.Message}";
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

    private void Apply(IReadOnlyList<UpdatePackage> models, UpdateAnalysis analysis)
    {
        StatusMessage = null;
        foreach (var item in Packages)
        {
            var index = models.TakeWhile(m => !ReferenceEquals(m, item.Model)).Count();
            item.ApplyAnalysis(index < analysis.Packages.Count ? analysis.Packages[index] : null);
        }

        OrderImages.Clear();
        foreach (var image in analysis.Images)
        {
            OrderImages.Add(image);
        }

        // L'ordre affiché dit déjà ce que les remarques d'information expliquent.
        Notes.Set(analysis.Issues.Where(i => i.Severity >= IssueSeverity.Warning).Select(IssueLine.From));
    }
}
