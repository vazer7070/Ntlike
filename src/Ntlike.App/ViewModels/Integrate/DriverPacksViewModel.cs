using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Registry;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Onglet « Par modèle » : packs des constructeurs cherchés, téléchargés et ajoutés au preset (<c>drivers.packs</c>).</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Integrate.DriverPacksView</c>.</remarks>
public sealed partial class DriverPacksViewModel : ObservableObject
{
    private readonly ProjectSession _session;
    private readonly DriverPackDownloader _downloader;
    private readonly PresetSectionValidator _validator;
    private readonly ActivityLog _log;
    private readonly LatestTask _storeReading = new();
    private IReadOnlyList<StoredDriverPack> _stored = [];
    private bool _isActive;

    /// <summary>L'onglet est affiché.</summary>
    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    private DriverPackItem? _selectedItem;

    public DriverPacksViewModel(ProjectSession session, DriverPackSearchViewModel search, DriverPackDownloader downloader, PresetSectionValidator validator, DriverShelfViewModel shelf, ActivityLog log)
    {
        ArgumentNullException.ThrowIfNull(search);
        ArgumentNullException.ThrowIfNull(shelf);
        _session = session;
        _downloader = downloader;
        _validator = validator;
        _log = log;
        Search = search;
        Shelf = shelf;
        shelf.Deleted += (_, _) => ReadStore();
        search.IsMultiple = true;
        search.FreeChosen = AddFree;
        search.Shown += (_, _) => OnListChanged();
        _downloader.Queue.Items.CollectionChanged += OnQueueChanged;
        SyncDownloads();
        Reload();
    }

    public DriverPackSearchViewModel Search { get; }

    /// <summary>Packs gardés sur le disque.</summary>
    public DriverShelfViewModel Shelf { get; }

    /// <summary>Packs du preset.</summary>
    public ObservableCollection<DriverPackItem> Items { get; } = [];

    /// <summary>Packs de la file des téléchargements.</summary>
    public ObservableCollection<DownloadItem> Downloads { get; } = [];

    /// <summary>Fin de la lecture du dossier des pilotes.</summary>
    internal Task StoreReading => _storeReading.Completion;

    private List<DriverPackReference> Packs => _session.Preset.Drivers.Packs;

    private string Root => DriverPackStore.DefaultRoot(IntegrationPaths.FromSession(_session).WorkspaceRoot);

    /// <summary>La page est affichée.</summary>
    internal void Activate()
    {
        _isActive = true;
        Reload();
        LoadIfShown();
    }

    internal void Deactivate()
    {
        _isActive = false;
        Search.Deactivate();
    }

    /// <summary>Relit le preset.</summary>
    internal void Reload()
    {
        var selected = SelectedItem?.Model;
        Items.Clear();
        foreach (var model in Packs.Where(p => p is not null))
        {
            Items.Add(new DriverPackItem(model, Edited));
        }

        SelectedItem = Items.FirstOrDefault(i => ReferenceEquals(i.Model, selected)) ?? Items.FirstOrDefault();
        Check();
        MarkRows();
    }

    partial void OnIsSelectedChanged(bool value) => LoadIfShown();

    private void LoadIfShown()
    {
        if (_isActive && IsSelected)
        {
            _ = Search.ActivateAsync();
            ReadStore();
            _ = Shelf.ReadAsync();
        }
    }

    // ----- Liste -----

    private void OnListChanged()
    {
        foreach (var row in Search.Rows)
        {
            row.PropertyChanged -= OnRowChanged;
            row.PropertyChanged += OnRowChanged;
        }

        MarkRows();
        SyncDownloads();
        AddCheckedCommand.NotifyCanExecuteChanged();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DriverPackRow.IsChecked))
        {
            AddCheckedCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Signale les packs du preset et ceux déjà téléchargés.</summary>
    private void MarkRows()
    {
        foreach (var row in Search.Rows)
        {
            row.IsInPreset = Find(Search.Reference(row)) is not null;
            row.IsStored = DriverPackStore.Find(_stored, row.Pack) is not null;
        }
    }

    private Task ReadStore() => _storeReading.Start(async token =>
    {
        var root = Root;
        var stored = await Task.Run(() => DriverPackStore.Read(root), token);
        token.ThrowIfCancellationRequested();
        _stored = stored;
        MarkRows();
    });

    private bool HasChecked => Search.Rows.Any(r => r.IsChecked);

    /// <summary>Ajoute les packs cochés au preset et les télécharge.</summary>
    [RelayCommand(CanExecute = nameof(HasChecked))]
    private void AddChecked()
    {
        foreach (var row in Search.Rows.Where(r => r.IsChecked).ToList())
        {
            Add(Search.Reference(row), row.Pack);
            row.IsChecked = false;
        }

        MarkRows();
    }

    private void AddFree(DriverPackReference reference)
    {
        if (DriverPackResolver.FromAddress(reference) is { } pack)
        {
            Add(reference, pack);
        }
    }

    private void Add(DriverPackReference reference, DriverPack pack)
    {
        if (Find(reference) is { } existing)
        {
            SelectedItem = existing;
        }
        else
        {
            Packs.Add(reference);
            var item = new DriverPackItem(reference, Edited);
            Items.Add(item);
            SelectedItem = item;
            Edited();
        }

        if (DriverPackStore.Find(_stored, pack) is null)
        {
            WorkspaceFolders.Prepare(Root, IntegrationPaths.FromSession(_session).WorkspaceRoot);
            _downloader.Add(Root, pack, () =>
            {
                _log.Success($"Pack de pilotes prêt : {pack.FullName}.");
                ReadStore();
                _ = Shelf.ReadAsync();
            });
            SyncDownloads();
        }
    }

    /// <summary>Élément du preset qui demande le même pack.</summary>
    private DriverPackItem? Find(DriverPackReference reference) => Items.FirstOrDefault(i =>
        Same(i.Model.Manufacturer, reference.Manufacturer)
        && Same(i.Model.Model, reference.Model)
        && Same(i.Model.Address, reference.Address)
        && DriverPackOs.Parse(i.Model.OsVersion) == DriverPackOs.Parse(reference.OsVersion));

    private static bool Same(string? left, string? right) => (left ?? string.Empty).Trim().Equals((right ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);

    // ----- Preset -----

    private bool HasItem => SelectedItem is not null;

    /// <summary>Ajoute un pack à remplir.</summary>
    [RelayCommand]
    private void AddEmpty()
    {
        var reference = new DriverPackReference();
        Packs.Add(reference);
        var item = new DriverPackItem(reference, Edited);
        Items.Add(item);
        SelectedItem = item;
        Edited();
    }

    [RelayCommand(CanExecute = nameof(HasItem))]
    private void Remove()
    {
        if (SelectedItem is not { } item)
        {
            return;
        }

        var index = Items.IndexOf(item);
        Packs.Remove(item.Model);
        Items.Remove(item);
        SelectedItem = Items.Count == 0 ? null : Items[Math.Min(index, Items.Count - 1)];
        Edited();
    }

    private void Edited()
    {
        _session.MarkDirty();
        Check();
        MarkRows();
    }

    private void Check()
    {
        var issues = _validator.Validate("drivers.packs");
        foreach (var item in Items)
        {
            var path = $"drivers.packs[{Packs.IndexOf(item.Model)}]";
            var own = issues.Where(i => i.Path!.StartsWith(path, StringComparison.Ordinal)).Select(IssueLine.From);
            item.SetIssues(item.Enabled && IntegrationText.UnprocessedTargets(item.Model.Targets, _session.Preset.BootImage) is { } notice
                ? own.Append(new IssueLine(Core.Validation.IssueSeverity.Warning, notice))
                : own);
        }
    }

    // ----- Téléchargements -----

    [RelayCommand]
    private void Pause(DownloadItem? item)
    {
        if (item is not null)
        {
            _downloader.Queue.Pause(item);
        }
    }

    [RelayCommand]
    private void Resume(DownloadItem? item)
    {
        if (item is not null)
        {
            _downloader.Queue.Resume(item);
        }
    }

    [RelayCommand]
    private void CancelDownload(DownloadItem? item)
    {
        if (item is not null)
        {
            _downloader.Queue.Cancel(item);
        }
    }

    private void OnQueueChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncDownloads();

    private void SyncDownloads()
    {
        var items = _downloader.Queue.Items.Where(i => i.Job is DriverPackDownload).ToList();
        foreach (var gone in Downloads.Except(items).ToList())
        {
            Downloads.Remove(gone);
        }

        foreach (var added in items.Except(Downloads).ToList())
        {
            Downloads.Add(added);
        }

        foreach (var row in Search.Rows)
        {
            row.Follow(items.FirstOrDefault(i => ((DriverPackDownload)i.Job!).Pack.IsSameArchive(row.Pack)));
        }
    }
}
