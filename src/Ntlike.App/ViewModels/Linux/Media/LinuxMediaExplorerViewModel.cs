using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux.Files;
using Ntlike.App.ViewModels.Remove;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Linux.Media;

/// <summary>Fichier ou dossier du support, ou élément que le preset y ajoute.</summary>
public sealed partial class LinuxMediaRow : ObservableObject
{
    private readonly LinuxMediaExplorerViewModel _owner;

    /// <summary>Case « Retirer » : null si une partie seulement du contenu est retirée.</summary>
    private bool? _isRemoved = false;

    internal LinuxMediaRow(LinuxMediaExplorerViewModel owner, LinuxMediaEntry entry, bool isInImage)
    {
        _owner = owner;
        Entry = entry;
        IsInImage = isInImage;
        Name = LinuxFileText.Name(entry.Path);
        Folder = LinuxFileText.Parent(entry.Path);
        Level = entry.Path.Count(c => c == '/') - 1;
    }

    public LinuxMediaEntry Entry { get; }

    public string Path => Entry.Path;

    public string Name { get; }

    /// <summary>Dossier, montré à côté d'un résultat de recherche.</summary>
    public string Folder { get; }

    public int Level { get; }

    public bool IsInImage { get; }

    public string Icon => Entry.IsFolder ? "\uE8B7" : "\uE8A5";

    public long? Size => Entry.IsFolder || !IsInImage ? null : Entry.Size;

    [ObservableProperty]
    private bool _isExpanded;

    /// <summary>« Ajouté » ou « Remplacé », ou null.</summary>
    [ObservableProperty]
    private string? _choice;

    public bool? IsRemoved
    {
        get => _isRemoved;
        set
        {
            _owner.Toggle(this);
            OnPropertyChanged();
        }
    }

    internal void SetRemoved(bool? value)
    {
        if (_isRemoved != value)
        {
            _isRemoved = value;
            OnPropertyChanged(nameof(IsRemoved));
        }
    }

    partial void OnIsExpandedChanged(bool value) => _owner.Refresh();
}

/// <summary>Contenu du support : arborescence de l'ISO, retraits et ajouts du preset à leur place, recherche.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Media.LinuxMediaExplorerView</c>.</remarks>
public sealed partial class LinuxMediaExplorerViewModel : ObservableObject
{
    private const int MaxResults = 2000;

    private readonly AdditionServices _services;
    private readonly LinuxMediaRead _read;
    private readonly AdditionListViewModel _copies;
    private readonly Func<string, bool> _isFile;
    private readonly Action _changed;
    private readonly LatestTask _reading = new();
    private IReadOnlyList<LinuxMediaEntry> _entries = [];
    private Dictionary<string, LinuxMediaRow> _rows = new(StringComparer.Ordinal);
    private string? _source;

    /// <param name="copies">Copies du preset, complétées par les ajouts faits ici.</param>
    /// <param name="isFile">Vrai si ce chemin de l'ordinateur est un fichier.</param>
    /// <param name="changed">Appelé après chaque modification des retraits.</param>
    internal LinuxMediaExplorerViewModel(AdditionServices services, LinuxMediaRead read, AdditionListViewModel copies, Func<string, bool> isFile, Action changed)
    {
        (_services, _read, _copies, _isFile, _changed) = (services, read, copies, isFile, changed);
    }

    /// <summary>Lignes visibles : arborescence, ou résultats de la recherche.</summary>
    public BulkCollection<LinuxMediaRow> Rows { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand), nameof(RestoreCommand), nameof(ToggleSelectionCommand), nameof(ReplaceCommand))]
    private IReadOnlyList<LinuxMediaRow> _selection = [];

    /// <summary>Partie d'un nom ou d'un chemin ; vide, l'arborescence est montrée.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearching))]
    private string _search = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string? _error;

    /// <summary>Texte à la place de la liste, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReadable))]
    private string? _emptyText = "Aucune image";

    /// <summary>« 990 éléments, 3 retirés (120 Mo) ».</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    public bool IsReadable => _entries.Count > 0;

    public bool IsSearching => Search.Trim().Length > 0;

    /// <summary>Fin de la lecture en cours.</summary>
    internal Task Loading => _reading.Completion;

    private List<string> Lines => _services.Session.Preset.Linux.Media.Remove;

    /// <summary>Lit le support, s'il ne l'a pas encore été.</summary>
    public Task OpenAsync()
    {
        var source = _services.Session.LinuxImage is null ? null : _services.Session.SourcePath;
        if (source == _source)
        {
            Refresh();
            return Loading;
        }

        _entries = [];
        _rows = new(StringComparer.Ordinal);
        _source = null;
        Error = null;
        Refresh();
        if (string.IsNullOrWhiteSpace(source))
        {
            _reading.Cancel();
            EmptyText = "Aucune image";
            return Task.CompletedTask;
        }

        return _reading.Start(async token =>
        {
            IsBusy = true;
            EmptyText = null;
            try
            {
                var entries = await Task.Run(() => _read(source, token), token);
                token.ThrowIfCancellationRequested();
                (_entries, _source) = (entries, source);
                EmptyText = entries.Count == 0 ? "Aucun fichier" : null;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                EmptyText = "Image introuvable";
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                Error = RemoveText.Of(ex);
            }
            finally
            {
                IsBusy = false;
            }

            OnPropertyChanged(nameof(IsReadable));
            Refresh();
        });
    }

    internal void Cancel() => _reading.Cancel();

    /// <summary>Applique les choix du preset aux lignes affichées.</summary>
    public void Refresh()
    {
        var rules = new LinuxMediaRules(Lines);
        var copies = Copies();
        var known = _entries.Select(e => e.Path).ToHashSet(StringComparer.Ordinal);
        var all = _entries.Concat(copies.SelectMany(c => Added(c.Path)).DistinctBy(e => e.Path, StringComparer.Ordinal).Where(e => !known.Contains(e.Path)))
            .OrderBy(e => e.Path.Replace('/', '\0'), StringComparer.Ordinal).ToList();
        var rows = new Dictionary<string, LinuxMediaRow>(StringComparer.Ordinal);
        foreach (var entry in all)
        {
            var row = _rows.TryGetValue(entry.Path, out var old) && old.Entry == entry ? old : new LinuxMediaRow(this, entry, known.Contains(entry.Path)) { IsExpanded = old?.IsExpanded == true };
            row.Choice = !row.IsInImage ? "Ajouté" : copies.Exists(c => c.Path == entry.Path) ? "Remplacé" : null;
            rows.Add(entry.Path, row);
        }

        _rows = rows;
        var (removed, size) = Mark(rules);
        var search = Search.Trim();
        Rows.ReplaceAll(search.Length > 0
            ? rows.Values.Where(r => r.Path.Contains(search, StringComparison.OrdinalIgnoreCase)).Take(MaxResults).ToList()
            : rows.Values.Where(IsShown).ToList());
        Summary = _entries.Count == 0 ? string.Empty
            : RemoveText.Count(_entries.Count, "élément", "éléments") + (removed == 0 ? string.Empty : $", {RemoveText.Count(removed, "retiré", "retirés")} ({FrenchFormat.Size(size)})");
    }

    internal void Toggle(LinuxMediaRow row) => Edit(Selection.Contains(row) ? Selection : [row], remove: row.IsRemoved != true);

    partial void OnSearchChanged(string value) => Refresh();

    private bool HasSelection() => Selection.Count > 0;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove() => Edit(Selection, remove: true);

    /// <summary>Annule le retrait, l'ajout ou le remplacement.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Restore() => Edit(Selection, remove: false);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ToggleSelection() => Toggle(Selection[0]);

    [RelayCommand]
    private void AddFiles() => AddPaths(_services.OpenFiles("Fichiers à ajouter", AdditionServices.AllFiles));

    [RelayCommand]
    private void AddFolder()
    {
        if (_services.OpenFolder("Dossier à ajouter") is { } folder)
        {
            AddPaths([folder]);
        }
    }

    /// <summary>Ajoute des fichiers et des dossiers dans le dossier sélectionné, sous leur nom.</summary>
    public void AddPaths(IReadOnlyList<string> paths)
    {
        var folder = Selection switch
        {
            [] => "/",
            [{ Entry.IsFolder: true } row, ..] => row.Path,
            [var row, ..] => row.Folder,
        };
        if (folder != "/" && _rows.GetValueOrDefault(folder) is { } parent)
        {
            parent.IsExpanded = true;
        }

        _copies.Add(paths.Select(p => new LinuxMediaCopy { Source = _services.Paths.ToPortablePath(p), Path = folder.TrimEnd('/') + "/" + LinuxFileText.HostName(p) }));
    }

    private bool CanReplace() => Selection is [{ IsInImage: true, Entry.IsFolder: false }];

    /// <summary>Remplace un fichier du support par un autre, sous le même nom.</summary>
    [RelayCommand(CanExecute = nameof(CanReplace))]
    private void Replace()
    {
        var row = Selection[0];
        if (_services.OpenFile("Remplacer " + row.Name, AdditionServices.AllFiles) is { } file)
        {
            Forget([row.Path]);
            _copies.Add([new LinuxMediaCopy { Source = file, Path = row.Path }]);
        }
    }

    private void Edit(IReadOnlyList<LinuxMediaRow> rows, bool remove)
    {
        // Les lignes sont relues pendant la modification.
        var paths = rows.Select(r => (r.Path, r.IsInImage)).ToList();
        foreach (var (path, _) in paths.Where(p => p.IsInImage))
        {
            if (remove)
            {
                LinuxMediaRules.Remove(Lines, path);
            }
            else
            {
                LinuxMediaRules.Restore(Lines, path);
            }
        }

        Forget(paths.Select(p => p.Path).ToList());
        _changed();
    }

    /// <summary>Une copie vers l'élément retiré, ou rétabli, n'a plus lieu d'être.</summary>
    private void Forget(IReadOnlyList<string> paths)
    {
        var gone = Copies().Where(c => paths.Any(p => LinuxFileText.IsUnder(c.Path, p))).Select(c => c.Copy).ToHashSet();
        var copies = _copies.Items.Where(i => i.Model is LinuxMediaCopy copy && gone.Contains(copy)).ToList();
        if (copies.Count > 0)
        {
            _copies.RemoveRows(copies);
        }
    }

    /// <summary>Copies du preset, à leur place sur le support.</summary>
    private List<(string Path, LinuxMediaCopy Copy)> Copies()
    {
        var copies = _services.Session.Preset.Linux.Media.Copy;
        return LinuxMediaModule.Destinations(copies, _entries.Where(e => e.IsFolder).Select(e => e.Path), c => _services.Paths.TryResolve(c.Source) is { } source && _isFile(source))
            .Zip(copies, (path, copy) => (Path: path, Copy: copy)).Where(c => c.Path.Length > 1).ToList();
    }

    /// <summary>La copie et les dossiers qui y mènent.</summary>
    private static IEnumerable<LinuxMediaEntry> Added(string path)
    {
        for (var end = path.IndexOf('/', 1); end > 0; end = path.IndexOf('/', end + 1))
        {
            yield return new LinuxMediaEntry(path[..end], true, 0);
        }

        yield return new LinuxMediaEntry(path, false, 0);
    }

    /// <summary>État de chaque ligne ; un dossier suit ses fichiers.</summary>
    /// <returns>Fichiers retirés et leur taille.</returns>
    private (int Count, long Size) Mark(LinuxMediaRules rules)
    {
        var totals = new Dictionary<string, (int Files, int Removed)>(StringComparer.Ordinal);
        var removed = 0;
        var size = 0L;
        foreach (var row in _rows.Values.Where(r => r is { IsInImage: true, Entry.IsFolder: false }))
        {
            var isRemoved = row.Choice is null && rules.IsRemoved(row.Path);
            row.SetRemoved(isRemoved);
            removed += isRemoved ? 1 : 0;
            size += isRemoved ? row.Entry.Size : 0;
            for (var folder = row.Folder; folder.Length > 1; folder = LinuxFileText.Parent(folder))
            {
                var (files, gone) = totals.GetValueOrDefault(folder);
                totals[folder] = (files + 1, gone + (isRemoved ? 1 : 0));
            }
        }

        foreach (var row in _rows.Values.Where(r => r is { IsInImage: true, Entry.IsFolder: true }))
        {
            row.SetRemoved(totals.TryGetValue(row.Path, out var total) ? total.Removed == 0 ? false : total.Removed == total.Files ? true : null : rules.IsRemoved(row.Path));
        }

        return (removed, size);
    }

    /// <summary>Tous les dossiers qui mènent à la ligne sont ouverts.</summary>
    private bool IsShown(LinuxMediaRow row)
    {
        for (var folder = row.Folder; folder.Length > 1; folder = LinuxFileText.Parent(folder))
        {
            if (_rows.GetValueOrDefault(folder) is not { IsExpanded: true })
            {
                return false;
            }
        }

        return true;
    }
}
