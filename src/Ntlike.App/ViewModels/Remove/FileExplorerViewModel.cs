using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Remove;

/// <summary>
/// Explorateur de l'image montée : dossiers lus à l'ouverture, retraits et copies du preset affichés à leur place.
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Remove.FileExplorerView</c>.</remarks>
public sealed partial class FileExplorerViewModel : ObservableObject, IFileOwner
{
    private const string AllFiles = "Tous les fichiers (*.*)|*.*";

    private readonly ProjectSession _session;
    private readonly IImageInventory _inventory;
    private readonly RemovalCatalogs _catalogs;
    private readonly ImagePathMatcher _paths;
    private readonly ImageFileExtractor _extractor;
    private readonly IDialogService _dialogs;
    private readonly BusyService _busy;
    private readonly ActivityLog _log;
    private readonly FileCopyListViewModel _copies;
    private readonly Action _changed;
    private readonly Dictionary<string, FileRow> _rows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<ImageFileInfo>> _folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly LatestTask _measuring = new();
    private CancellationTokenSource _reading = new();
    private int _readings;
    private bool _isStale = true;
    private ServiceNeeds? _services;

    /// <param name="copies">Copies du preset, complétées par les ajouts faits ici.</param>
    /// <param name="changed">Appelé après chaque modification des retraits.</param>
    public FileExplorerViewModel(
        ProjectSession session,
        IImageInventory inventory,
        RemovalCatalogs catalogs,
        ImagePathMatcher paths,
        ImageFileExtractor extractor,
        IDialogService dialogs,
        BusyService busy,
        ActivityLog log,
        ImageStatusViewModel imageStatus,
        FileCopyListViewModel copies,
        Action changed)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        _catalogs = catalogs ?? throw new ArgumentNullException(nameof(catalogs));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _extractor = extractor ?? throw new ArgumentNullException(nameof(extractor));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _busy = busy ?? throw new ArgumentNullException(nameof(busy));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        ImageStatus = imageStatus ?? throw new ArgumentNullException(nameof(imageStatus));
        _copies = copies ?? throw new ArgumentNullException(nameof(copies));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
    }

    public ImageStatusViewModel ImageStatus { get; }

    /// <summary>Lignes visibles, dans l'ordre de l'arborescence.</summary>
    public BulkCollection<FileRow> Rows { get; } = [];

    /// <summary>Lignes sélectionnées, fournies par la vue.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    [NotifyCanExecuteChangedFor(nameof(KeepCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleSelectionCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReplaceCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExtractCommand))]
    [NotifyCanExecuteChangedFor(nameof(MeasureCommand))]
    private IReadOnlyList<FileRow> _selection = [];

    /// <summary>Ligne à montrer (chemin saisi).</summary>
    [ObservableProperty]
    private FileRow? _current;

    /// <summary>Chemin à ouvrir, relatif à l'image ou complet.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GoToCommand))]
    private string _address = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    /// <summary>Lecture impossible ou chemin introuvable, ou null.</summary>
    [ObservableProperty]
    private string? _error;

    /// <summary>« 3 chemins retirés, 2 copies ».</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>Fin des lectures de dossiers en cours.</summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    /// <summary>Fin des mesures en cours.</summary>
    internal Task Measuring => _measuring.Completion;

    private List<string> RemovePaths => _session.Preset.Components.RemovePaths;

    private IReadOnlyList<BundlePatterns> BundlePaths => RemovalCatalogs.PatternsOf(_catalogs.Active(_session.Preset), b => b.RemovePaths);

    /// <summary>Lit la racine de l'image si nécessaire.</summary>
    public async Task OpenAsync()
    {
        Refresh();
        if (_isStale)
        {
            _isStale = false;
            Loading = LoadAsync([string.Empty]);
        }

        await Loading;
        await LoadServicesAsync(_reading.Token);
    }

    /// <summary>Services de l'image, dont une fonction protégée garde les fichiers.</summary>
    private async Task LoadServicesAsync(CancellationToken cancellationToken)
    {
        var options = _session.Preset.Components;
        if (_services is not null || _session.Mounted is not { } image || (options.Protect.Count == 0 && options.Level == RemovalLevel.Unlimited))
        {
            return;
        }

        try
        {
            var dependencies = await _session.Contents.GetDependenciesAsync(image, cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _services = dependencies.Services;
            Refresh();
        }
        catch (OperationCanceledException)
        {
            // La page est quittée.
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Error ??= $"Services de l'image illisibles : {ex.Message}";
        }
    }

    /// <summary>L'image a changé : ce qui a été lu est oublié.</summary>
    public void Invalidate()
    {
        Cancel();
        _folders.Clear();
        _rows.Clear();
        _services = null;
        _isStale = true;
        Error = null;
        Refresh();
    }

    public void Cancel()
    {
        _measuring.Cancel();
        _reading.Cancel();
        _reading = new CancellationTokenSource();
        if (_readings > 0)
        {
            _isStale = !_folders.ContainsKey(string.Empty);
        }
    }

    /// <summary>Applique les retraits et les copies du preset aux lignes affichées.</summary>
    public void Refresh()
    {
        var own = RemovePaths;
        var bundles = BundlePaths;
        Rows.ReplaceAll(_session.IsMounted ? Visible(string.Empty, 0) : []);
        var rules = new RemovalRules(own, bundles);
        var outcome = new RemovalOutcome(_session.Preset, _catalogs.Bundles, _services);
        foreach (var row in Rows)
        {
            row.SetVerdict(outcome.Apply(PathRemovals.Evaluate(row.Path, rules), row.Path));
        }

        var removed = rules.Removed.Count;
        var copies = _copies.Rows.Count(r => r.IsEnabled);
        Summary = $"{RemoveText.Count(removed, "chemin retiré", "chemins retirés")}, {RemoveText.Count(copies, "copie", "copies")}";
    }

    [RelayCommand]
    private Task Reload()
    {
        var expanded = _rows.Values.Where(r => r.IsExpanded).Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folders = _folders.Keys.Where(f => f.Length == 0 || expanded.Contains(f)).Append(string.Empty).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Cancel();
        _folders.Clear();
        _isStale = false;
        return Loading = LoadAsync(folders);
    }

    private bool HasSelection() => Selection.Count > 0;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove() => Edit(Selection, (list, path, bundles) => PathRemovals.Remove(list, path, bundles, Siblings), removesCopies: true);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Keep() => Edit(Selection, PathRemovals.Keep, removesCopies: false);

    /// <summary>Annule le retrait, l'ajout ou le remplacement.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Restore() => Edit(Selection, PathRemovals.Restore, removesCopies: true);

    /// <summary>Espace : retire la sélection, ou la rétablit si elle l'est déjà.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ToggleSelection() => ((IFileOwner)this).Toggle(Selection[0]);

    [RelayCommand]
    private void AddFiles() => _copies.Add(_copies.CopiesTo(TargetFolder(), _dialogs.OpenFiles("Fichiers à ajouter", AllFiles)));

    [RelayCommand]
    private void AddFolder()
    {
        if (_dialogs.OpenFolder("Dossier à ajouter") is { } folder)
        {
            _copies.Add(_copies.CopiesTo(TargetFolder(), [folder]));
        }
    }

    private bool CanReplace() => Selection is [{ IsFolder: false, Info: not null }];

    /// <summary>Remplace un fichier de l'image par un autre, sous le même nom.</summary>
    [RelayCommand(CanExecute = nameof(CanReplace))]
    private void Replace()
    {
        var row = Selection[0];
        if (_dialogs.OpenFile("Remplacer " + row.Name, AllFiles) is not { } file)
        {
            return;
        }

        if (row.Copy is { } existing)
        {
            _copies.RemoveRows([existing]);
        }

        var copy = _copies.CopiesTo(string.Empty, [file])[0];
        copy.Destination = row.Path;
        _copies.Add([copy]);
    }

    private bool CanExtract() => Selection.Any(r => r.Info is not null);

    /// <summary>Copie la sélection vers un dossier de cet ordinateur.</summary>
    [RelayCommand(CanExecute = nameof(CanExtract), IncludeCancelCommand = true)]
    private async Task Extract(CancellationToken cancellationToken)
    {
        if (_session.Mounted is not { } image || _dialogs.OpenFolder("Extraire vers") is not { } destination)
        {
            return;
        }

        var paths = Topmost(Selection.Where(r => r.Info is not null)).Select(r => r.Path).ToList();
        try
        {
            var existing = _extractor.FindExisting(paths, destination);
            if (existing.Count > 0 && !_dialogs.Confirm("Extraire", $"Remplacer {(existing.Count == 1 ? existing[0] : $"{existing.Count} éléments existants")} ?"))
            {
                return;
            }

            using var operation = _busy.Begin("Extraction…");
            var progress = new Progress<(int Done, int Total)>(p => _busy.Report(100.0 * p.Done / Math.Max(p.Total, 1), $"Extraction : {p.Done} sur {p.Total}"));
            var (count, links) = await _extractor.ExtractAsync(image.MountDirectory, paths, destination, progress, cancellationToken);
            var left = links == 0 ? string.Empty : $", {RemoveText.Count(links, "lien laissé", "liens laissés")}";
            _log.Success($"{RemoveText.Count(count, "fichier extrait", "fichiers extraits")} dans {destination}{left}");
        }
        catch (OperationCanceledException)
        {
            _log.Info("Extraction annulée");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _dialogs.ShowError("Extraire", RemoveText.Of(ex));
        }
    }

    private bool CanMeasure() => Selection.Any(r => r is { CanExpand: true, Info: not null });

    /// <summary>Calcule la taille des dossiers sélectionnés.</summary>
    [RelayCommand(CanExecute = nameof(CanMeasure))]
    private Task Measure()
    {
        if (_session.Mounted is not { } image)
        {
            return Task.CompletedTask;
        }

        var folders = Selection.Where(r => r is { CanExpand: true, Info: not null }).ToList();
        return _measuring.Start(async token =>
        {
            foreach (var row in folders)
            {
                BeginReading();
                try
                {
                    row.Size = await _paths.MeasureFolderAsync(image.MountDirectory, row.Path, token);
                }
                finally
                {
                    EndReading();
                }
            }
        });
    }

    private bool CanGoTo() => !string.IsNullOrWhiteSpace(Address);

    /// <summary>Ouvre les dossiers jusqu'au chemin saisi.</summary>
    [RelayCommand(CanExecute = nameof(CanGoTo))]
    private async Task GoTo()
    {
        if (_session.Mounted is not { } image)
        {
            return;
        }

        Error = null;
        var parts = PathRemovals.Normalize(Address, image.MountDirectory).Split('\\', StringSplitOptions.RemoveEmptyEntries);
        FileRow? row = null;
        for (var i = 0; i < parts.Length; i++)
        {
            var path = string.Join('\\', parts[..(i + 1)]);
            row = Rows.FirstOrDefault(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
            if (row is null)
            {
                Error ??= $"Introuvable : {path}";
                return;
            }

            if (row.CanExpand && !row.IsExpanded && i < parts.Length - 1)
            {
                row.IsExpanded = true;
                await Loading;
            }
        }

        Current = row;
    }

    void IFileOwner.Toggle(FileRow row)
    {
        var rows = Selection.Contains(row) ? Selection : [row];
        if (row.IsAsked)
        {
            Edit(rows, PathRemovals.Restore, removesCopies: false);
        }
        else
        {
            Edit(rows, (list, path, bundles) => PathRemovals.Remove(list, path, bundles, Siblings), removesCopies: true);
        }
    }

    void IFileOwner.OnExpandedChanged(FileRow row)
    {
        if (row is { IsExpanded: true, Info: not null } && !_folders.ContainsKey(row.Path))
        {
            Loading = Task.WhenAll(Loading, LoadAsync([row.Path]));
        }
        else
        {
            Refresh();
        }
    }

    /// <param name="removesCopies">Une copie du preset vers la ligne ou son contenu est retirée ; ce qui n'existe pas dans l'image n'est pas écrit.</param>
    private void Edit(IReadOnlyList<FileRow> rows, Func<List<string>, string, IReadOnlyList<BundlePatterns>, bool> edit, bool removesCopies)
    {
        var bundles = BundlePaths;
        var targets = Topmost(rows).ToList();
        var changed = false;
        foreach (var row in targets.Where(r => r.Info is not null))
        {
            changed |= edit(RemovePaths, row.Path, bundles);
        }

        var copies = removesCopies
            ? _copies.Rows.Where(c => c.ImagePath is { } path && targets.Any(r => WinPath.IsUnder(path, r.Path))).ToList()
            : [];
        if (changed)
        {
            _changed();
        }

        _copies.RemoveRows(copies);
    }

    /// <summary>Lignes dont aucun dossier parent n'est sélectionné.</summary>
    private static IEnumerable<FileRow> Topmost(IEnumerable<FileRow> rows)
    {
        var paths = rows.ToDictionary(r => r.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var row in paths.Values)
        {
            var parent = ImagePathMatcher.ParentOf(row.Path);
            while (parent.Length > 0 && !paths.ContainsKey(parent))
            {
                parent = ImagePathMatcher.ParentOf(parent);
            }

            if (parent.Length == 0)
            {
                yield return row;
            }
        }
    }

    private IReadOnlyList<string> Siblings(string path) =>
        _folders.GetValueOrDefault(ImagePathMatcher.ParentOf(path))?.Select(f => f.RelativePath).ToList() ?? [];

    /// <summary>Dossier qui reçoit les ajouts : celui de la première ligne sélectionnée, sinon la racine.</summary>
    private string TargetFolder() => Selection switch
    {
        [] => string.Empty,
        [{ CanExpand: true } folder, ..] => folder.Path,
        [var file, ..] => ImagePathMatcher.ParentOf(file.Path),
    };

    private async Task LoadAsync(IReadOnlyList<string> folders)
    {
        if (_session.Mounted is not { } image)
        {
            Refresh();
            return;
        }

        var token = _reading.Token;
        BeginReading();
        try
        {
            Error = null;
            foreach (var folder in folders)
            {
                try
                {
                    var content = await _inventory.ListFolderAsync(image.MountDirectory, folder, token);
                    token.ThrowIfCancellationRequested();
                    _folders[folder] = content;
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                {
                    Error = RemoveText.Of(ex);
                    _isStale |= folder.Length == 0;
                    if (_rows.GetValueOrDefault(folder) is { } row)
                    {
                        row.IsExpanded = false;
                    }
                }
            }

            Refresh();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Page quittée ou image changée ; un dossier fermé se relit à la prochaine ouverture.
            foreach (var folder in folders.Where(f => !_folders.ContainsKey(f)))
            {
                if (_rows.GetValueOrDefault(folder) is { } row)
                {
                    row.IsExpanded = false;
                }
            }
        }
        finally
        {
            EndReading();
        }
    }

    private void BeginReading()
    {
        _readings++;
        IsBusy = true;
    }

    private void EndReading()
    {
        _readings--;
        IsBusy = _readings > 0;
    }

    /// <summary>Lignes d'un dossier : contenu de l'image, puis ce que le preset y ajoute.</summary>
    private List<FileRow> Visible(string folder, int level)
    {
        var rows = new List<FileRow>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var added = AddedTo(folder);
        foreach (var item in _folders.GetValueOrDefault(folder) ?? [])
        {
            names.Add(item.RelativePath);
            AddRow(item.RelativePath, item);
        }

        foreach (var path in added.Keys.Where(p => !names.Contains(p)))
        {
            AddRow(path, null);
        }

        return rows;

        void AddRow(string path, ImageFileInfo? info)
        {
            if (!_rows.TryGetValue(path, out var row))
            {
                _rows.Add(path, row = new FileRow(this, path, level));
            }

            if (!Equals(row.Info, info))
            {
                row.Info = info;
            }

            var isKnown = added.TryGetValue(path, out var copy);
            row.Copy = copy;
            row.IsReplaced = copy?.Overwrite == true;
            row.IsNewFolder = info is null && isKnown && copy is null;
            rows.Add(row);
            if (row is { CanExpand: true, IsExpanded: true })
            {
                rows.AddRange(Visible(path, level + 1));
            }
        }
    }

    /// <summary>Éléments d'un dossier créés par les copies actives : la copie, ou null pour un dossier intermédiaire.</summary>
    private SortedDictionary<string, FileCopyRow?> AddedTo(string folder)
    {
        var result = new SortedDictionary<string, FileCopyRow?>(StringComparer.OrdinalIgnoreCase);
        var prefix = folder.Length == 0 ? string.Empty : folder + '\\';
        foreach (var copy in _copies.Rows.Where(r => r.IsEnabled && r.Copy.Targets.HasFlag(ImageTargets.Install)))
        {
            if (copy.ImagePath is not { } path || path.Length <= prefix.Length || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var end = path.IndexOf('\\', prefix.Length);
            var item = end < 0 ? path : path[..end];
            if (end < 0 || !result.ContainsKey(item))
            {
                result[item] = end < 0 ? copy : null;
            }
        }

        return result;
    }
}
