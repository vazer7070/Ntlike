using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Files;
using Ntlike.Core.Languages;
using Ntlike.Core.Languages.Files;
using Ntlike.Core.Languages.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>
/// Fichiers des langues et des fonctionnalités à la demande (<c>languages.sources</c>, <c>languages.download</c>) : sources, ce qui
/// manque, et ce qui permet de l'obtenir. Partagé par les pages « Langues » et « Ajouts ».
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Integrate.LanguageFilesView</c>.</remarks>
public sealed partial class LanguageFilesViewModel : ObservableObject
{
    internal const string FileFilter = "Images ISO (*.iso)|*.iso|Tous les fichiers (*.*)|*.*";

    private readonly ProjectSession _session;
    private readonly IDialogService _dialogs;
    private readonly DownloadQueue _queue;
    private readonly LanguageFileStore _store;
    private readonly List<string> _sources = [];
    private IReadOnlyList<PlannedLanguageDownload> _waiting = [];

    public LanguageFilesViewModel(ProjectSession session, IDialogService dialogs, DownloadQueue queue, LanguageFileStore store)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        Sources = new PathListEditorViewModel(ReadSources, OnSourcesChanged, dialogs, () => IntegrationPaths.FromSession(session).PresetDirectory)
        {
            FileFilter = FileFilter,
            DialogTitle = "ISO de langues et de fonctionnalités",
            Header = "Sources",
            EmptyText = "Aucune source",
        };
        queue.Items.CollectionChanged += OnQueueChanged;
        SyncDownloads();
    }

    /// <summary>Dossiers et ISO du preset : <c>features.capabilitySource</c> s'il en porte un, puis <c>languages.sources</c>.</summary>
    public PathListEditorViewModel Sources { get; }

    /// <summary>Remarques sur les sources.</summary>
    public IssueListViewModel Issues { get; } = new();

    /// <summary>Supports de la file des téléchargements.</summary>
    public ObservableCollection<DownloadItem> Downloads { get; } = [];

    /// <summary>« Fichiers à fournir : … », ou null.</summary>
    [ObservableProperty]
    private string? _missing;

    /// <summary>Où les trouver.</summary>
    [ObservableProperty]
    private string? _missingDetail;

    /// <summary>Source déjà employée qui peut convenir, ou null.</summary>
    [ObservableProperty]
    private string? _known;

    /// <summary>Appelé après chaque modification du preset.</summary>
    internal Action Changed { get; set; } = () => { };

    /// <summary>La construction télécharge ce qui manque.</summary>
    public bool Download
    {
        get => Options.Download;
        set
        {
            if (Options.Download != value)
            {
                Options.Download = value;
                OnPropertyChanged();
                OnChanged();
            }
        }
    }

    /// <summary>Au moins un support manquant a une adresse publique.</summary>
    public bool CanDownload => _waiting.Count > 0;

    private LanguageOptions Options => _session.Preset.Languages;

    internal void Reload()
    {
        Sources.Reload();
        OnPropertyChanged(nameof(Download));
        SyncDownloads();
    }

    /// <summary>Affiche ce qui manque.</summary>
    internal void Apply(LanguageAnalysis analysis)
    {
        var needs = analysis.Needs;
        var absent = Options.Download ? [] : needs.Downloads.Where(d => !d.IsPresent).ToList();
        _waiting = [.. absent.Where(d => !IsQueued(d.Media))];
        string[] names = [.. absent.Select(d => d.Media.Name), .. needs.ToProvide.Select(LanguageNeeds.Label)];
        Missing = names.Length == 0 ? null : $"Fichiers à fournir : {names[0]}{(names.Length > 1 ? $" et {names.Length - 1} de plus" : string.Empty)}";
        MissingDetail = string.Join(Environment.NewLine, names.Skip(1).Concat(needs.Issues.Where(i => i.Path is "languages.sources").Select(i => i.Detail).OfType<string>().Distinct())) is { Length: > 0 } detail ? detail : null;
        Known = analysis.Known is [var known, ..] ? known : null;
        if (!Options.Download && needs.Downloads.FirstOrDefault(d => d.IsPresent && !Holds(d.Path)) is { } received)
        {
            Known = received.Path;
        }

        Issues.Set(needs.Issues.Where(i => i.Path?.StartsWith("languages.sources[", StringComparison.Ordinal) == true || i.Path == "features.capabilitySource").Select(IssueLine.From));
        OnPropertyChanged(nameof(CanDownload));
        DownloadMissingCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void ChooseFile() => Add(_dialogs.OpenFiles(Sources.DialogTitle, FileFilter, IntegrationPaths.FromSession(_session).PresetDirectory));

    [RelayCommand]
    private void ChooseFolder()
    {
        if (_dialogs.OpenFolder(Sources.DialogTitle, IntegrationPaths.FromSession(_session).PresetDirectory) is { Length: > 0 } folder)
        {
            Add([folder]);
        }
    }

    /// <summary>Emploie une source déjà connue de NTLike.</summary>
    [RelayCommand]
    private void UseKnown()
    {
        if (Known is { } path)
        {
            Add([path]);
        }
    }

    /// <summary>Télécharge maintenant les supports qui manquent.</summary>
    [RelayCommand(CanExecute = nameof(CanDownload))]
    private void DownloadMissing()
    {
        foreach (var download in _waiting)
        {
            _queue.Add(new LanguageFileDownload(_store, download.Media, download.Path, () => Received(download)));
        }

        _waiting = [];
        OnPropertyChanged(nameof(CanDownload));
        DownloadMissingCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void Pause(DownloadItem? item)
    {
        if (item is not null)
        {
            _queue.Pause(item);
        }
    }

    [RelayCommand]
    private void Resume(DownloadItem? item)
    {
        if (item is not null)
        {
            _queue.Resume(item);
        }
    }

    [RelayCommand]
    private void CancelDownload(DownloadItem? item)
    {
        if (item is not null)
        {
            _queue.Cancel(item);
        }
    }

    /// <summary>Un support reçu entre dans le preset ; un programme .NET Framework 3.5 y a son propre champ.</summary>
    private void Received(PlannedLanguageDownload download)
    {
        if (!download.Media.Content.Contains(LanguageMediaContent.NetFx3))
        {
            Add([download.Path]);
        }
        else if (string.IsNullOrWhiteSpace(_session.Preset.Features.NetFx3Installer))
        {
            _session.Preset.Features.NetFx3Installer = download.Path;
            OnChanged();
        }
    }

    private void Add(IReadOnlyList<string> paths)
    {
        // Une autre page peut avoir changé la liste du preset.
        Sources.Reload();
        Sources.AddRange([.. paths.Where(p => !Holds(p))]);
    }

    private List<string> ReadSources()
    {
        _sources.Clear();
        if (CapabilitySource is { } own)
        {
            _sources.Add(own);
        }

        _sources.AddRange(Options.Sources);
        return _sources;
    }

    private void OnSourcesChanged()
    {
        var listed = _sources.ToList();
        if (CapabilitySource is { } own && !listed.Remove(own))
        {
            _session.Preset.Features.CapabilitySource = null;
        }

        Options.Sources.Clear();
        Options.Sources.AddRange(listed);
        OnChanged();
    }

    private string? CapabilitySource => _session.Preset.Features.CapabilitySource is { } own && !string.IsNullOrWhiteSpace(own) ? own : null;

    private bool Holds(string path) => ReadSources().Any(s => WinPath.EqualsPath(IntegrationPaths.FromSession(_session).Resolve(s) ?? s, path));

    private bool IsQueued(LanguageMedia media) => _queue.Items.Any(i => i.Job is LanguageFileDownload job && job.Media.Id == media.Id);

    private void OnChanged() => Changed();

    private void OnQueueChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncDownloads();

    private void SyncDownloads()
    {
        var items = _queue.Items.Where(i => i.Job is LanguageFileDownload).ToList();
        foreach (var gone in Downloads.Except(items).ToList())
        {
            Downloads.Remove(gone);
        }

        foreach (var added in items.Except(Downloads).ToList())
        {
            Downloads.Add(added);
        }
    }
}
