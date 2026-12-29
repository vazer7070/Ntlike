using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Remove;
using Ntlike.App.Services.Search;
using Ntlike.App.Services.Source;

namespace Ntlike.App.ViewModels;

/// <summary>Recherche de la barre de titre (Ctrl+F) : pages, réglages, catalogues et contenu de l'image.</summary>
public sealed partial class SearchViewModel : ObservableObject
{
    private readonly ProjectSession _session;
    private readonly RemovalCatalogs _catalogs;
    private readonly ActivityLog _log;
    private readonly IUiDispatcher _dispatcher;
    private IReadOnlyList<(string TypeName, string Title)> _pages = [];
    private Task<SearchIndex>? _index;

    /// <summary>Index complété par le contenu de l'image, long à lire la première fois.</summary>
    private Task<SearchIndex>? _imageIndex;

    public SearchViewModel(ProjectSession session, RemovalCatalogs catalogs, ActivityLog log, IUiDispatcher dispatcher)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _catalogs = catalogs ?? throw new ArgumentNullException(nameof(catalogs));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        session.Contents.Invalidated += (_, _) => _imageIndex = null;
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ProjectSession.SelectedEdition) or nameof(ProjectSession.LinuxImage))
            {
                (_index, _imageIndex) = (null, null);
            }
        };
    }

    /// <summary>L'utilisateur a choisi un résultat.</summary>
    public event EventHandler<SearchEntry>? Chosen;

    [ObservableProperty]
    private string _text = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen), nameof(IsNotFound))]
    private IReadOnlyList<SearchEntry> _results = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    private SearchEntry? _selected;

    /// <summary>La liste des résultats est ouverte.</summary>
    public bool IsOpen => Results.Count > 0 || IsNotFound;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    private bool _isNotFound;

    /// <summary>Fin de la recherche en cours.</summary>
    public Task Searching { get; private set; } = Task.CompletedTask;

    /// <summary>Pages dans lesquelles chercher : celles du système du preset.</summary>
    public void SetPages(IEnumerable<PageViewModel> pages)
    {
        var list = pages.Select(p => (p.GetType().Name, p.Title)).ToList();
        if (!list.SequenceEqual(_pages))
        {
            _pages = list;
            (_index, _imageIndex) = (null, null);
        }
    }

    [RelayCommand]
    private void Previous() => Move(-1);

    [RelayCommand]
    private void Next() => Move(1);

    private bool CanOpen() => Selected is not null;

    /// <summary>Montre le résultat choisi.</summary>
    [RelayCommand(CanExecute = nameof(CanOpen))]
    private void Open()
    {
        if (Selected is { } entry)
        {
            Close();
            Chosen?.Invoke(this, entry);
        }
    }

    [RelayCommand]
    private void Close() => Text = string.Empty;

    partial void OnTextChanged(string value) => Searching = FindAsync(value);

    private void Move(int step)
    {
        if (Results.Count > 0)
        {
            var index = Selected is null ? -1 : Results.ToList().IndexOf(Selected);
            Selected = Results[Math.Clamp(index + step, 0, Results.Count - 1)];
        }
    }

    private async Task FindAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            Show([], isNotFound: false);
            return;
        }

        var (pages, edition, linux) = (_pages, _session.SelectedEdition, _session.LinuxImage);
        if (_session.Mounted is { } image)
        {
            _imageIndex ??= Task.Run(async () => SearchIndex.Build(pages, _catalogs, await ReadImageAsync(image).ConfigureAwait(false), edition, linux));
        }

        if (_imageIndex is not { IsCompletedSuccessfully: true })
        {
            _index ??= Task.Run(() => SearchIndex.Build(pages, _catalogs, [], edition, linux));
            FindIn(await _index.ConfigureAwait(true), text);
        }

        if (_imageIndex is { } withImage)
        {
            FindIn(await withImage.ConfigureAwait(true), text);
        }
    }

    private void FindIn(SearchIndex index, string text)
    {
        if (text == Text)
        {
            var results = index.Find(text);
            var selected = Selected;
            Show(results, results.Count == 0);
            Selected = results.FirstOrDefault(r => r.Path == selected?.Path && r.Name == selected?.Name) ?? Selected;
        }
    }

    private void Show(IReadOnlyList<SearchEntry> results, bool isNotFound)
    {
        Results = results;
        Selected = results.Count > 0 ? results[0] : null;
        IsNotFound = isNotFound;
    }

    /// <summary>Contenu de l'image, lu une fois pour toutes les pages ; une liste illisible manque aux résultats.</summary>
    private async Task<List<(string Path, string Id, string? Name)>> ReadImageAsync(MountedImageState image)
    {
        var contents = _session.Contents;
        var items = new List<(string, string, string?)>();
        await Add(async () => (await contents.GetAppxAsync(image.ImageRef).ConfigureAwait(false)).Select(a => ("components.removeAppx", a.DisplayName, (string?)null))).ConfigureAwait(false);
        await Add(async () => (await contents.GetSystemAppsAsync(image).ConfigureAwait(false)).Select(a => ("components.removeSystemApps", a.FolderName, (string?)null))).ConfigureAwait(false);
        await Add(async () => (await contents.GetFeaturesAsync(image.ImageRef).ConfigureAwait(false)).Select(f => ("components.disableFeatures", f.Name, (string?)null))).ConfigureAwait(false);
        await Add(async () => (await contents.GetServicesAsync(image).ConfigureAwait(false)).Select(s => ("services.changes", s.Name, s.DisplayName))).ConfigureAwait(false);
        await Add(async () => (await contents.GetTasksAsync(image).ConfigureAwait(false)).Select(t => ("components.removeTasks", t.Path, (string?)null))).ConfigureAwait(false);
        return items;

        async Task Add(Func<Task<IEnumerable<(string, string, string?)>>> read)
        {
            try
            {
                items.AddRange(await read().ConfigureAwait(false));
            }
            catch (Exception ex) when (SourceErrors.IsExpected(ex))
            {
                _dispatcher.Post(() => _log.Warning($"Recherche dans l'image : {SourceErrors.DescribeForLog(ex)}"));
            }
        }
    }
}
