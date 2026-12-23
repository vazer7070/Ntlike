using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Remove;
using Ntlike.Core.Linux.Files;
using Ntlike.Core.Linux.Images;

namespace Ntlike.App.ViewModels.Linux.Files;

/// <summary>Listes de <c>linux.files</c> que l'explorateur complète.</summary>
internal sealed record LinuxFileLists(AdditionListViewModel Write, AdditionListViewModel Copy, AdditionListViewModel Edit, AdditionListViewModel Links, AdditionListViewModel Permissions)
{
    public IReadOnlyList<AdditionListViewModel> All => [Write, Copy, Edit, Links, Permissions];
}

/// <summary>Texte d'un fichier de l'image, ou raison de son absence.</summary>
public sealed record LinuxFilePreview(string Path, string? Text, string? Message);

/// <summary>
/// Explorateur du système que l'image contient : dossiers lus à l'ouverture, recherche dans toute l'image, choix du preset affichés à
/// leur place.
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Files.LinuxExplorerView</c>.</remarks>
public sealed partial class LinuxExplorerViewModel : ObservableObject
{
    private const int MaxResults = 2000;

    private readonly AdditionServices _services;
    private readonly LinuxContents _contents;
    private readonly LinuxFileExtractor _extractor;
    private readonly BusyService _busy;
    private readonly ActivityLog _log;
    private readonly LinuxFileLists _lists;
    private readonly Action _changed;
    private readonly Action<AdditionListViewModel> _show;
    private readonly Dictionary<string, LinuxFileRow> _rows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<LinuxEntry>> _folders = new(StringComparer.Ordinal);
    private readonly LatestTask _previewing = new();
    private readonly LatestTask _searching = new();
    private List<LinuxFileRow>? _results;
    private Names _names = new(new Dictionary<int, string>(), new Dictionary<int, string>());
    private int _readings;
    private int _version;

    /// <summary>Version dont la racine est en cours de lecture : celle d'avant un changement de système ne compte pas.</summary>
    private int _opening = -1;
    private long _unique;

    /// <param name="changed">Appelé après chaque modification des retraits.</param>
    /// <param name="show">Montre l'onglet d'une liste, après un ajout à compléter.</param>
    internal LinuxExplorerViewModel(
        AdditionServices services, LinuxContents contents, LinuxFileExtractor extractor, BusyService busy, ActivityLog log, LinuxFileLists lists, Action changed, Action<AdditionListViewModel> show)
    {
        _services = services;
        _contents = contents;
        _extractor = extractor;
        _busy = busy;
        _log = log;
        _lists = lists;
        _changed = changed;
        _show = show;
        contents.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(LinuxContents.Target))
            {
                Invalidate();
                _ = OpenAsync();
            }
        };
    }

    /// <summary>Lignes visibles : arborescence, ou résultats de la recherche.</summary>
    public BulkCollection<LinuxFileRow> Rows { get; } = [];

    /// <summary>Système dont les fichiers sont montrés.</summary>
    public LinuxContents Contents => _contents;

    public bool HasSeveralTargets => _contents.Targets.Count > 1;

    /// <summary>Lignes sélectionnées, fournies par la vue.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand), nameof(KeepCommand), nameof(RestoreCommand), nameof(ToggleSelectionCommand), nameof(ReplaceCommand), nameof(EditTextCommand), nameof(ExtractCommand), nameof(SetRightsCommand))]
    private IReadOnlyList<LinuxFileRow> _selection = [];

    /// <summary>Ligne à montrer.</summary>
    [ObservableProperty]
    private LinuxFileRow? _current;

    /// <summary>Chemin à ouvrir s'il commence par « / », sinon nom cherché dans toute l'image.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GoCommand))]
    private string _query = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CloseSearchCommand))]
    private bool _isSearching;

    [ObservableProperty]
    private bool _isBusy;

    /// <summary>Lecture impossible ou chemin introuvable, ou null.</summary>
    [ObservableProperty]
    private string? _error;

    /// <summary>« 3 lignes de retrait, 2 ajouts », ou nombre de résultats.</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>L'image a été ouverte et se lit.</summary>
    [ObservableProperty]
    private bool _isReadable;

    /// <summary>Texte à la place de la liste, ou null.</summary>
    [ObservableProperty]
    private string? _emptyText = "Aucune image";

    /// <summary>Le texte du fichier choisi est montré à côté.</summary>
    [ObservableProperty]
    private bool _showsPreview = true;

    [ObservableProperty]
    private LinuxFilePreview? _preview;

    /// <summary>Fin des lectures en cours.</summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    /// <summary>Fin de l'ouverture des dossiers qui mènent à une ligne.</summary>
    internal Task Navigation { get; private set; } = Task.CompletedTask;

    internal Task Previewing => _previewing.Completion;

    private List<string> RemoveLines => _services.Session.Preset.Linux.Files.Remove;

    private LinuxFileOptions Files => _services.Session.Preset.Linux.Files;

    /// <summary>Lit la racine si nécessaire.</summary>
    public async Task OpenAsync()
    {
        OnPropertyChanged(nameof(HasSeveralTargets));
        Refresh();
        if (_contents.Target is null)
        {
            EmptyText = "Aucune image";
            return;
        }

        if (!_folders.ContainsKey("/") && _opening != _version)
        {
            _opening = _version;
            Loading = LoadAsync("/");
        }

        await Loading;
    }

    /// <summary>L'image ou le système montré a changé.</summary>
    public void Invalidate()
    {
        _version++;
        _previewing.Cancel();
        _searching.Cancel();
        _folders.Clear();
        _rows.Clear();
        _results = null;
        IsSearching = false;
        IsReadable = false;
        Preview = null;
        Error = null;
        Refresh();
    }

    internal void Cancel()
    {
        _previewing.Cancel();
        _searching.Cancel();
    }

    /// <summary>Applique les choix du preset aux lignes affichées.</summary>
    public void Refresh()
    {
        var changes = new Changes(Files);
        Rows.ReplaceAll(_results ?? (_folders.Count > 0 ? Visible("/", 0, changes) : []));
        var lines = RemoveLines.ToList();
        var rules = new LinuxPathRules(lines);
        foreach (var row in Rows)
        {
            row.Change = changes.Of(row.Path, row.IsInImage);
            row.SetVerdict(rules.Evaluate(row.Path), lines);
        }

        var added = _lists.All.Sum(l => l.Count);
        Summary = _results is { } results
            ? results.Count >= MaxResults ? $"Plus de {MaxResults} résultats" : RemoveText.Count(results.Count, "résultat", "résultats")
            : $"{RemoveText.Count(lines.Count(l => !LinuxPathRules.IsKeep(l)), "retrait", "retraits")}, {RemoveText.Count(added, "changement", "changements")}";
    }

    /// <summary>« root:root », ou les numéros si leurs noms sont inconnus.</summary>
    internal string OwnerOf(LinuxEntry entry) => $"{_names.Users.GetValueOrDefault(entry.Owner) ?? entry.Owner.ToString(System.Globalization.CultureInfo.InvariantCulture)}:"
        + (_names.Groups.GetValueOrDefault(entry.Group) ?? entry.Group.ToString(System.Globalization.CultureInfo.InvariantCulture));

    internal void Toggle(LinuxFileRow row)
    {
        var rows = Selection.Contains(row) ? Selection : [row];
        Edit(rows, row.State == LinuxPathState.Removed ? LinuxPathRules.Restore : LinuxPathRules.Remove);
    }

    internal void OnExpandedChanged(LinuxFileRow row)
    {
        if (row is { IsExpanded: true, IsInImage: true } && !_folders.ContainsKey(row.Path))
        {
            Loading = Task.WhenAll(Loading, LoadAsync(row.Path));
        }
        else
        {
            Refresh();
        }
    }

    private bool HasSelection() => Selection.Count > 0;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove() => Edit(Selection, LinuxPathRules.Remove);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Keep() => Edit(Selection, LinuxPathRules.Keep);

    /// <summary>Annule tout ce que le preset fait de la sélection.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Restore()
    {
        var paths = Selection.Select(r => r.Path).ToList();
        foreach (var list in _lists.All)
        {
            var rows = list.Items.Where(r => PathOf(r.Model) is { } path && paths.Exists(p => LinuxFileText.IsUnder(path, p))).ToList();
            if (rows.Count > 0)
            {
                list.RemoveRows(rows);
            }
        }

        Edit(Selection, LinuxPathRules.Restore);
    }

    /// <summary>Espace : retire la sélection, ou la rétablit.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ToggleSelection() => Toggle(Selection[0]);

    [RelayCommand]
    private void AddFiles() => AddCopies(_services.OpenFiles("Fichiers à ajouter", AdditionServices.AllFiles));

    [RelayCommand]
    private void AddFolder()
    {
        if (_services.OpenFolder("Dossier à ajouter") is { } folder)
        {
            AddCopies([folder]);
        }
    }

    /// <summary>Fichiers déposés dans l'explorateur.</summary>
    public void AddPaths(IReadOnlyList<string> paths) => AddCopies(paths.Select(_services.Paths.ToPortablePath).ToList());

    [RelayCommand]
    private void NewText()
    {
        _lists.Write.Add([new LinuxTextFile { Path = LinuxFileText.Join(TargetFolder(), "nouveau") }]);
        _show(_lists.Write);
    }

    private bool HasOneFile() => Selection is [{ Entry.Type: LinuxEntryType.File or LinuxEntryType.Link }];

    /// <summary>Remplace un fichier de l'image par un autre, sous le même nom et avec ses droits.</summary>
    [RelayCommand(CanExecute = nameof(HasOneFile))]
    private void Replace()
    {
        var row = Selection[0];
        if (_services.OpenFile("Remplacer " + LinuxFileText.Name(row.Path), AdditionServices.AllFiles) is not { } file)
        {
            return;
        }

        var existing = _lists.Copy.Items.Where(r => r.Model is LinuxFileCopy copy && LinuxFileModule.Destination(copy) == row.Path).ToList();
        if (existing.Count > 0)
        {
            _lists.Copy.RemoveRows(existing);
        }

        _lists.Copy.Add([new LinuxFileCopy { Source = file, Path = row.Path, Mode = row.Entry is { Type: LinuxEntryType.File } entry ? LinuxFileText.Octal(entry.Mode) : null, Owner = OwnerIds(row.Entry!) }]);
    }

    /// <summary>Copie le texte du fichier dans le preset, où il se modifie.</summary>
    [RelayCommand(CanExecute = nameof(HasOneFile))]
    private async Task EditText()
    {
        var path = Selection[0].Path;
        if (_lists.Write.Items.FirstOrDefault(r => r.Model is LinuxTextFile { Append: false } file && file.Path == path) is { } known)
        {
            _lists.Write.Search = string.Empty;
            _lists.Write.Selected = known;
            _show(_lists.Write);
            return;
        }

        var version = _version;
        var (entry, preview) = await ReadTextAsync(path, CancellationToken.None);
        if (version != _version)
        {
            return;
        }

        if (entry is null || preview.Text is null)
        {
            _services.Dialogs.ShowError("Modifier le texte", $"{LinuxFileText.Name(path)} : {preview.Message}");
            return;
        }

        _lists.Write.Add([new LinuxTextFile { Path = path, Content = preview.Text.ReplaceLineEndings("\n"), Mode = LinuxFileText.Octal(entry.Mode), Owner = OwnerIds(entry) }]);
        _show(_lists.Write);
    }

    private bool HasEntries() => Selection.Any(r => r.IsInImage);

    /// <summary>Droits et propriétaire de la sélection.</summary>
    [RelayCommand(CanExecute = nameof(HasEntries))]
    private void SetRights()
    {
        _lists.Permissions.Add(Selection.Where(r => r.IsInImage).Select(r => new LinuxFilePermission
        {
            Path = r.Path,
            Mode = r.Entry!.Type == LinuxEntryType.Link ? null : LinuxFileText.Octal(r.Entry.Mode),
            Owner = OwnerIds(r.Entry),
        }));
        _show(_lists.Permissions);
    }

    /// <summary>Copie la sélection vers un dossier de cet ordinateur.</summary>
    [RelayCommand(CanExecute = nameof(HasEntries), IncludeCancelCommand = true)]
    private async Task Extract(CancellationToken cancellationToken)
    {
        var paths = Topmost(Selection.Where(r => r.IsInImage).Select(r => r.Path)).ToList();
        if (_services.Dialogs.OpenFolder("Extraire vers") is not { } destination)
        {
            return;
        }

        try
        {
            var existing = _extractor.FindExisting(paths, destination);
            if (existing.Count > 0 && !_services.Dialogs.Confirm("Extraire", $"Remplacer {(existing.Count == 1 ? existing[0] : $"{existing.Count} éléments existants")} ?"))
            {
                return;
            }

            using var operation = _busy.Begin("Extraction…");
            var progress = new Progress<int>(n => _busy.Report(null, $"Extraction : {RemoveText.Count(n, "fichier", "fichiers")}"));
            var result = await _contents.ReadAsync($"files:extract:{++_unique}", (root, token) => new Extraction(_extractor.Extract(root, paths, destination, progress, token)), cancellationToken);
            if (result is null)
            {
                return;
            }

            _log.Success($"{RemoveText.Count(result.Value.Copied, "fichier extrait", "fichiers extraits")} dans {destination}");
            if (result.Value.Skipped.Count > 0)
            {
                _log.Warning($"{RemoveText.Count(result.Value.Skipped.Count, "lien ou périphérique non extrait", "liens ou périphériques non extraits")} : {string.Join(", ", result.Value.Skipped.Take(5))}");
            }
        }
        catch (OperationCanceledException)
        {
            _log.Info("Extraction annulée");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("Extraire", RemoveText.Of(ex));
        }
    }

    private bool CanGo() => !string.IsNullOrWhiteSpace(Query);

    /// <summary>Ouvre les dossiers jusqu'au chemin saisi, ou cherche le nom.</summary>
    [RelayCommand(CanExecute = nameof(CanGo))]
    private Task Go() => Query.TrimStart().StartsWith('/') ? GoToAsync(LinuxFileText.Clean(Query)) : _searching.Start(token => SearchAsync(Query.Trim(), token));

    [RelayCommand(CanExecute = nameof(IsSearching))]
    private void CloseSearch()
    {
        _searching.Cancel();
        var path = Selection is [var row] ? row.Path : null;
        _results = null;
        IsSearching = false;
        Query = string.Empty;
        Refresh();

        // Le résultat choisi reste visible, à sa place.
        if (path is not null)
        {
            Navigation = GoToAsync(path);
        }
    }

    internal async Task GoToAsync(string path, int links = 0)
    {
        _searching.Cancel();
        _results = null;
        IsSearching = false;
        Error = null;
        Refresh();
        var version = _version;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        LinuxFileRow? row = null;
        for (var i = 0; i < parts.Length; i++)
        {
            var current = "/" + string.Join('/', parts[..(i + 1)]);
            row = Rows.FirstOrDefault(r => r.Path == current);
            if (row is null)
            {
                Error = $"Introuvable : {current}";
                return;
            }

            // « /bin/ls » : le dossier est un lien, son contenu est ailleurs.
            if (row.Entry is { Type: LinuxEntryType.Link, LinkTarget: { } target } && i < parts.Length - 1 && links < 20)
            {
                var folder = target.StartsWith('/') ? target : LinuxFileText.Join(LinuxFileText.Parent(current), target);
                await GoToAsync(Normalize(folder + "/" + string.Join('/', parts[(i + 1)..])), links + 1);
                return;
            }

            if (row.CanExpand && !row.IsExpanded && i < parts.Length - 1)
            {
                row.IsExpanded = true;
                await Loading;
                if (version != _version)
                {
                    return;
                }
            }
        }

        Current = row;
    }

    private async Task SearchAsync(string text, CancellationToken cancellationToken)
    {
        BeginReading();
        try
        {
            Error = null;
            var index = await _contents.ReadAsync(
                "files:index",
                (root, token) =>
                {
                    var all = new List<(string Path, LinuxEntry Entry)>();
                    foreach (var item in root.Walk("/"))
                    {
                        token.ThrowIfCancellationRequested();
                        all.Add(item);
                    }

                    return all;
                },
                cancellationToken);
            if (index is null)
            {
                return;
            }

            var found = await Task.Run(
                () => index.Where(i => LinuxPathRules.HasWildcards(text) ? LinuxPathRules.IsMatch("/**/" + text, i.Path) : i.Entry.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
                    .TakeWhile(_ => !cancellationToken.IsCancellationRequested).Take(MaxResults).OrderBy(i => i.Path, StringComparer.Ordinal).ToList(),
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            IsSearching = true;
            _results = found.ConvertAll(i => new LinuxFileRow(this, i.Path, 0, showsPath: true) { Entry = i.Entry });
            EmptyText = _results.Count == 0 ? "Aucun résultat" : null;
            Refresh();
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            Error = RemoveText.Of(ex);
        }
        finally
        {
            EndReading();
        }
    }

    private async Task LoadAsync(string folder)
    {
        var version = _version;
        BeginReading();
        try
        {
            Error = null;
            var names = await _contents.ReadAsync("files:owners", (root, _) => new Names(LinuxFileText.Names(root.ReadText("/etc/passwd")), LinuxFileText.Names(root.ReadText("/etc/group"))));
            var content = await _contents.ReadAsync("files:" + folder, (root, _) => root.List(folder));
            if (version != _version)
            {
                return;
            }

            if (content is null || names is null)
            {
                EmptyText = "Cette image s'installe à partir de paquets";
                return;
            }

            _names = names;
            _folders[folder] = content;
            IsReadable = true;
            EmptyText = null;
            Refresh();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (version == _version)
            {
                Error = RemoveText.Of(ex);
                EmptyText = null;
                if (_rows.GetValueOrDefault(folder) is { } row)
                {
                    row.IsExpanded = false;
                }
            }
        }
        finally
        {
            if (folder == "/" && version == _version)
            {
                _opening = -1;
            }

            EndReading();
        }
    }

    private async Task<(LinuxEntry? Entry, LinuxFilePreview Preview)> ReadTextAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var read = await _contents.ReadAsync(
                $"files:text:{++_unique}",
                (root, token) =>
                {
                    if (root.Find(path) is not { Type: LinuxEntryType.File } entry)
                    {
                        return new Content(null, null, "pas un fichier");
                    }

                    if (entry.Size > LinuxFileText.MaxText)
                    {
                        return new Content(entry, null, "trop grand pour être affiché");
                    }

                    using var stream = root.OpenRead(path);
                    using var memory = new MemoryStream();
                    stream.CopyTo(memory);
                    token.ThrowIfCancellationRequested();
                    return LinuxFileText.Decode(memory.ToArray()) is { } text ? new Content(entry, text, null) : new Content(entry, null, "fichier binaire");
                },
                cancellationToken);
            return (read?.Entry, new LinuxFilePreview(path, read?.Text, read is null ? "illisible" : read.Message));
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            return (null, new LinuxFilePreview(path, null, RemoveText.Of(ex)));
        }
    }

    private void AddCopies(IReadOnlyList<string> sources)
    {
        if (sources.Count > 0)
        {
            var folder = TargetFolder();
            _lists.Copy.Add(sources.Select(s => new LinuxFileCopy { Source = s, Path = folder == "/" ? "/" + LinuxFileText.HostName(s) : folder + "/" }));
        }
    }

    /// <summary>Dossier qui reçoit les ajouts : celui de la première ligne sélectionnée, sinon la racine.</summary>
    private string TargetFolder() => Selection switch
    {
        [] => "/",
        [{ Entry.Type: LinuxEntryType.Directory } or { IsNewFolder: true }, ..] => Selection[0].Path,
        _ => LinuxFileText.Parent(Selection[0].Path),
    };

    /// <summary>Numéros : les noms pourraient manquer au moment où le fichier est écrit.</summary>
    private string OwnerIds(LinuxEntry entry) => _names.Users.ContainsKey(entry.Owner) && _names.Groups.ContainsKey(entry.Group) ? OwnerOf(entry) : $"{entry.Owner}:{entry.Group}";

    private void Edit(IReadOnlyList<LinuxFileRow> rows, Func<List<string>, string, bool> edit)
    {
        var changed = false;
        foreach (var path in Topmost(rows.Where(r => r.IsInImage).Select(r => r.Path)))
        {
            changed |= edit(RemoveLines, path);
        }

        if (changed)
        {
            _changed();
        }
    }

    /// <summary>Chemins dont aucun dossier parent n'est dans la liste.</summary>
    private static IEnumerable<string> Topmost(IEnumerable<string> paths)
    {
        var all = paths.ToList();
        return all.Where(p => !all.Exists(o => o != p && LinuxFileText.IsUnder(p, o)));
    }

    private static string? PathOf(object model) => model switch
    {
        LinuxTextFile file => file.Path,
        LinuxFileCopy copy => LinuxFileModule.Destination(copy),
        LinuxFileEdit edit => edit.Path,
        LinuxFileLink link => link.Path,
        LinuxFilePermission permission => permission.Path,
        _ => null,
    };

    private static string Normalize(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != "."))
        {
            if (part != "..")
            {
                parts.Add(part);
            }
            else if (parts.Count > 0)
            {
                parts.RemoveAt(parts.Count - 1);
            }
        }

        return "/" + string.Join('/', parts);
    }

    private List<LinuxFileRow> Visible(string folder, int level, Changes changes)
    {
        var rows = new List<LinuxFileRow>();
        var entries = _folders.GetValueOrDefault(folder) ?? [];
        var added = changes.In(folder);
        var names = entries.Select(e => LinuxFileText.Join(folder, e.Name)).ToHashSet(StringComparer.Ordinal);
        foreach (var (path, entry) in entries.OrderBy(e => e.Type != LinuxEntryType.Directory).Select(e => (LinuxFileText.Join(folder, e.Name), (LinuxEntry?)e))
            .Concat(added.Where(p => !names.Contains(p)).Select(p => (p, (LinuxEntry?)null))))
        {
            if (!_rows.TryGetValue(path, out var row))
            {
                _rows.Add(path, row = new LinuxFileRow(this, path, level, showsPath: false));
            }

            row.Entry = entry;
            row.IsNewFolder = entry is null && changes.IsFolder(path);
            rows.Add(row);
            if (row is { CanExpand: true, IsExpanded: true })
            {
                rows.AddRange(Visible(path, level + 1, changes));
            }
        }

        return rows;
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

    partial void OnSelectionChanged(IReadOnlyList<LinuxFileRow> value) => ShowPreview();

    partial void OnShowsPreviewChanged(bool value) => ShowPreview();

    private void ShowPreview()
    {
        _previewing.Cancel();
        if (!ShowsPreview || Selection is not [{ Entry.Type: LinuxEntryType.File or LinuxEntryType.Link } row])
        {
            Preview = null;
            return;
        }

        _ = _previewing.Start(async token =>
        {
            var (_, preview) = await ReadTextAsync(row.Path, token);
            token.ThrowIfCancellationRequested();
            Preview = preview;
        });
    }

    private sealed record Names(IReadOnlyDictionary<int, string> Users, IReadOnlyDictionary<int, string> Groups);

    private sealed record Content(LinuxEntry? Entry, string? Text, string? Message);

    private sealed record Extraction((int Copied, IReadOnlyList<string> Skipped) Value);

    /// <summary>Ce que les listes du preset font des chemins de l'image.</summary>
    private sealed class Changes
    {
        private readonly Dictionary<string, string> _exact = new(StringComparer.Ordinal);
        private readonly HashSet<string> _written = new(StringComparer.Ordinal);
        private readonly List<(string Path, string Change)> _patterns = [];

        public Changes(LinuxFileOptions files)
        {
            foreach (var permission in files.Permissions)
            {
                Mark(permission.Path, "Droits", isNew: false);
            }

            foreach (var edit in files.Edit)
            {
                Mark(edit.Path, "Modifié", isNew: false);
            }

            foreach (var link in files.Links)
            {
                Mark(link.Path, "Lien", isNew: true);
            }

            foreach (var copy in files.Copy)
            {
                Mark(LinuxFileModule.Destination(copy), "Remplacé", isNew: true);
            }

            foreach (var file in files.Write)
            {
                Mark(file.Path, file.Append ? "Complété" : "Modifié", isNew: true);
            }
        }

        public string? Of(string path, bool exists) =>
            _exact.TryGetValue(path, out var change) ? exists || change == "Lien" ? change : "Ajouté"
            : _patterns.LastOrDefault(p => LinuxPathRules.IsMatch(p.Path, path)).Change;

        /// <summary>Éléments d'un dossier que le preset crée, dossiers intermédiaires compris.</summary>
        public IReadOnlyList<string> In(string folder)
        {
            var prefix = folder == "/" ? "/" : folder + "/";
            return _written.Where(p => p.StartsWith(prefix, StringComparison.Ordinal) && p.Length > prefix.Length)
                .Select(p => p.IndexOf('/', prefix.Length) is var end and > 0 ? p[..end] : p)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        }

        public bool IsFolder(string path) => _written.Any(p => p.StartsWith(path + "/", StringComparison.Ordinal));

        private void Mark(string path, string change, bool isNew)
        {
            var clean = path.Length > 1 ? path.TrimEnd('/') : path;
            if (clean is not ['/', _, ..])
            {
                return;
            }

            if (LinuxPathRules.HasWildcards(clean))
            {
                _patterns.Add((clean, change));
                return;
            }

            _exact[clean] = change;
            if (isNew)
            {
                _written.Add(clean);
            }
        }
    }
}
