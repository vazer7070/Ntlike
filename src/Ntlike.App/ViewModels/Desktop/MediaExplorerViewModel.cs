using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels.Remove;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Explorateur du support d'installation : dossiers lus à l'ouverture, retraits et ajouts du preset à leur place.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Desktop.MediaExplorerView</c>.</remarks>
public sealed partial class MediaExplorerViewModel : ObservableObject, IMediaRowOwner
{
    private readonly AdditionServices _services;
    private readonly IImageInventory _inventory;
    private readonly AdditionListViewModel _files;
    private readonly Action _changed;
    private readonly Dictionary<string, MediaRow> _rows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<ImageFileInfo>> _folders = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource _reading = new();
    private int _readings;

    /// <param name="files">Fichiers ajoutés, complétés par les ajouts faits ici.</param>
    /// <param name="changed">Appelé après chaque modification des retraits.</param>
    public MediaExplorerViewModel(AdditionServices services, IImageInventory inventory, AdditionListViewModel files, Action changed)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        ReadRoot = MediaRoot;
    }

    /// <summary>Lignes visibles, dans l'ordre de l'arborescence.</summary>
    public BulkCollection<MediaRow> Rows { get; } = [];

    /// <summary>Lignes sélectionnées, fournies par la vue.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand), nameof(RestoreCommand), nameof(ToggleSelectionCommand), nameof(ReplaceCommand))]
    private IReadOnlyList<MediaRow> _selection = [];

    [ObservableProperty]
    private bool _isBusy;

    /// <summary>Lecture impossible, ou null.</summary>
    [ObservableProperty]
    private string? _error;

    /// <summary>Un support complet est ouvert.</summary>
    public bool HasMedia => MediaRoot is not null;

    public string? MediaRoot => string.IsNullOrWhiteSpace(_services.Session.MediaRoot) ? null : _services.Session.MediaRoot;

    /// <summary>Support dont le contenu est affiché.</summary>
    internal string? ReadRoot { get; private set; }

    /// <summary>Fin des lectures en cours.</summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    private ProjectSession Session => _services.Session;

    private List<string> RemovePaths => Session.Preset.Media.RemovePaths;

    /// <summary>Lit la racine du support si nécessaire.</summary>
    public Task OpenAsync()
    {
        Refresh();
        if (HasMedia && !_folders.ContainsKey(string.Empty))
        {
            Loading = LoadAsync([string.Empty]);
        }

        return Loading;
    }

    /// <summary>Le support a changé : ce qui a été lu est oublié.</summary>
    public void Invalidate()
    {
        Cancel();
        _folders.Clear();
        _rows.Clear();
        ReadRoot = MediaRoot;
        Error = null;
        OnPropertyChanged(nameof(HasMedia));
        OnPropertyChanged(nameof(MediaRoot));
        Refresh();
    }

    public void Cancel()
    {
        _reading.Cancel();
        _reading = new CancellationTokenSource();
    }

    /// <summary>Applique les retraits et les ajouts du preset aux lignes affichées.</summary>
    public void Refresh()
    {
        Rows.ReplaceAll(HasMedia ? Visible(string.Empty, 0) : []);
        foreach (var row in Rows)
        {
            row.SetRemoved(row.Info is null ? false
                : MediaRemovals.IsRemoved(RemovePaths, row.Path) ? true
                : MediaRemovals.IsPartlyRemoved(RemovePaths, row.Path) ? null : false);
        }

        AddFilesCommand.NotifyCanExecuteChanged();
        AddFolderCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Relit les dossiers ouverts.</summary>
    [RelayCommand]
    private Task Reload()
    {
        var folders = _rows.Values.Where(r => r is { IsExpanded: true, Info: not null }).Select(r => r.Path).Prepend(string.Empty).ToList();
        Cancel();
        _folders.Clear();
        return Loading = HasMedia ? LoadAsync(folders) : Task.CompletedTask;
    }

    private bool HasSelection() => Selection.Count > 0;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove() => Edit(Selection, remove: true);

    /// <summary>Annule le retrait, l'ajout ou le remplacement.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Restore() => Edit(Selection, remove: false);

    /// <summary>Espace : inverse le choix de la sélection.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ToggleSelection() => ((IMediaRowOwner)this).Toggle(Selection[0]);

    [RelayCommand(CanExecute = nameof(HasMedia))]
    private void AddFiles() => AddPaths(_services.Dialogs.OpenFiles("Fichiers à ajouter", AdditionServices.AllFiles));

    [RelayCommand(CanExecute = nameof(HasMedia))]
    private void AddFolder()
    {
        if (_services.Dialogs.OpenFolder("Dossier à ajouter") is { } folder)
        {
            AddPaths([folder]);
        }
    }

    /// <summary>Ajoute des fichiers et des dossiers dans le dossier sélectionné, sous leur nom.</summary>
    public void AddPaths(IReadOnlyList<string> paths)
    {
        var folder = TargetFolder();
        _files.Add(MediaFiles(_services, paths, folder.Length == 0 ? string.Empty : folder + '\\'));
        Refresh();
    }

    private bool CanReplace() => Selection is [{ Info: { IsDirectory: false } }];

    /// <summary>Remplace un fichier du support par un autre, sous le même nom.</summary>
    [RelayCommand(CanExecute = nameof(CanReplace))]
    private void Replace()
    {
        var row = Selection[0];
        if (_services.OpenFile("Remplacer " + row.Name, AdditionServices.AllFiles) is not { } file)
        {
            return;
        }

        if (row.Copy is { } copy)
        {
            copy.Source.Text = file;
        }
        else
        {
            _files.Add([new MediaFile { Source = file, Destination = row.Path }]);
        }

        Refresh();
    }

    void IMediaRowOwner.Toggle(MediaRow row) => Edit(Selection.Contains(row) ? Selection : [row], remove: row.IsRemoved != true);

    void IMediaRowOwner.OnExpandedChanged(MediaRow row)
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

    /// <summary>
    /// Copies vers un dossier du support : un fichier garde son nom, un dossier aussi (la destination le nomme, car à la racine son
    /// contenu serait fusionné).
    /// </summary>
    internal static IEnumerable<MediaFile> MediaFiles(AdditionServices services, IEnumerable<string> paths, string folder) => paths.Select(p => new MediaFile
    {
        Source = services.Paths.ToPortablePath(p),
        Destination = folder.Length == 0 ? Ntlike.Core.Utilities.WinPath.GetFileName(p.TrimEnd('\\', '/')) : folder,
    });

    private void Edit(IReadOnlyList<MediaRow> rows, bool remove)
    {
        var paths = rows.Where(r => r.Info is not null).Select(r => r.Path).ToList();
        var changed = false;
        foreach (var path in paths)
        {
            changed |= remove ? MediaRemovals.Remove(RemovePaths, path) : MediaRemovals.Restore(RemovePaths, path, Children);
        }

        // Une copie vers l'élément retiré, ou rétabli, n'a plus lieu d'être.
        var copies = rows.Select(r => r.Copy).OfType<MediaFileViewModel>().Distinct().ToList();
        if (copies.Count > 0)
        {
            _files.RemoveRows(copies);
        }

        if (changed)
        {
            _changed();
        }
        else
        {
            Refresh();
        }
    }

    private IReadOnlyList<string> Children(string folder) => _folders.GetValueOrDefault(folder)?.Select(f => f.RelativePath).ToList() ?? [];

    /// <summary>Dossier qui reçoit les ajouts : celui de la première ligne sélectionnée, sinon la racine.</summary>
    private string TargetFolder() => Selection switch
    {
        [] => string.Empty,
        [{ CanExpand: true } folder, ..] => folder.Path,
        [var file, ..] => ImagePathMatcher.ParentOf(file.Path),
    };

    private async Task LoadAsync(IReadOnlyList<string> folders)
    {
        if (MediaRoot is not { } root)
        {
            return;
        }

        var token = _reading.Token;
        _readings++;
        IsBusy = true;
        try
        {
            Error = null;
            foreach (var folder in folders)
            {
                try
                {
                    var content = await _inventory.ListFolderAsync(root, folder, token);
                    token.ThrowIfCancellationRequested();
                    _folders[folder] = content;
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                {
                    Error = $"Lecture impossible : {ex.Message}";
                    Close(folder);
                }
            }

            Refresh();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Page quittée ou support changé : un dossier fermé se relit à la prochaine ouverture.
            foreach (var folder in folders.Where(f => !_folders.ContainsKey(f)))
            {
                Close(folder);
            }
        }
        finally
        {
            _readings--;
            IsBusy = _readings > 0;
        }
    }

    private void Close(string folder)
    {
        if (_rows.GetValueOrDefault(folder) is { } row)
        {
            row.IsExpanded = false;
        }
    }

    /// <summary>Lignes d'un dossier : contenu du support, puis ce que le preset y ajoute.</summary>
    private List<MediaRow> Visible(string folder, int level)
    {
        var rows = new List<MediaRow>();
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
                _rows.Add(path, row = new MediaRow(this, path, level));
            }

            var isKnown = added.TryGetValue(path, out var copy);
            row.Info = info;
            row.Copy = copy;
            row.IsNewFolder = info is null && isKnown && copy is null;
            rows.Add(row);
            if (row is { CanExpand: true, IsExpanded: true })
            {
                rows.AddRange(Visible(path, level + 1));
            }
        }
    }

    /// <summary>Éléments d'un dossier créés par les copies actives : la copie, ou null pour un dossier intermédiaire.</summary>
    private SortedDictionary<string, MediaFileViewModel?> AddedTo(string folder)
    {
        var result = new SortedDictionary<string, MediaFileViewModel?>(StringComparer.OrdinalIgnoreCase);
        var prefix = folder.Length == 0 ? string.Empty : folder + '\\';
        foreach (var copy in _files.Items.Cast<MediaFileViewModel>().Where(c => c.IsEnabled))
        {
            if (copy.MediaPath is not { } path || path.Length <= prefix.Length || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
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
