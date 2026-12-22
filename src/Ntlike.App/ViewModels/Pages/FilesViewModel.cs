using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Registry;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Inventory;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Fichiers : explorateur de l'image montée, chemins à retirer, fichiers à copier.</summary>
public sealed partial class FilesViewModel : PageViewModel
{
    private const int RemovalsTab = 1;

    private readonly ImagePathMatcher _paths;
    private bool _isActive;

    public FilesViewModel(
        ProjectSession session,
        IImageInventory inventory,
        RemovalCatalogs catalogs,
        ImagePathMatcher paths,
        ImageFileExtractor extractor,
        FileCopyChecker checker,
        PresetSectionValidator validator,
        PresetPathResolver presetPaths,
        IDialogService dialogs,
        BusyService busy,
        ActivityLog log,
        IMessenger messenger)
        : base(session)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        Copies = new FileCopyListViewModel(session, dialogs, presetPaths, checker, OnChanged);
        Explorer = new FileExplorerViewModel(
            session, inventory, catalogs, paths, extractor, dialogs, busy, log, new ImageStatusViewModel(session, messenger), Copies, OnChanged);
        Removals = new PatternListViewModel(
        [
            new PatternSource("Fichiers", "components.removePaths", () => Session.Preset.Components.RemovePaths, @"Windows\Web\Wallpaper\*", CountAsync)
            {
                Normalize = path => PathRemovals.Normalize(path, Session.Mounted?.MountDirectory),
            },
        ], validator, OnChanged)
        {
            EmptyText = "Aucun chemin",
        };
        session.PresetReplaced += (_, _) => Refresh();
        session.PropertyChanged += OnSessionPropertyChanged;
        messenger.Register<FilesViewModel, ImageContentsChanged>(this, static (page, _) => page.OnImageChanged());
        Refresh();
    }

    public override string Title => "Fichiers";

    public override string Glyph => "\uE8B7";

    public override NavGroup Group => NavGroup.Remove;

    public override int Order => 30;

    /// <summary>Onglet : 0 image, 1 à retirer, 2 à copier.</summary>
    [ObservableProperty]
    private int _selectedTab;

    public FileExplorerViewModel Explorer { get; }

    public PatternListViewModel Removals { get; }

    public FileCopyListViewModel Copies { get; }

    public override async Task OnActivatedAsync()
    {
        _isActive = true;
        if (!Session.IsMounted && SelectedTab == 0)
        {
            SelectedTab = RemovalsTab;
        }

        Refresh();
        await Explorer.OpenAsync();
    }

    public override void OnDeactivated()
    {
        _isActive = false;
        Explorer.Cancel();
        Removals.Cancel();
        Copies.Cancel();
    }

    partial void OnSelectedTabChanged(int value) => Removals.IsVisible = value == RemovalsTab;

    private void Refresh()
    {
        Copies.Reload();
        Explorer.Refresh();
        Removals.Refresh();
    }

    private void OnChanged()
    {
        Session.MarkDirty();
        Explorer.Refresh();
        Removals.Refresh();
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProjectSession.Mounted))
        {
            OnImageChanged();
        }
    }

    private void OnImageChanged()
    {
        Explorer.Invalidate();
        Copies.OnImageChanged();
        Removals.Refresh();
        if (_isActive)
        {
            _ = Explorer.OpenAsync();
        }
    }

    private async Task<int?> CountAsync(string pattern, CancellationToken cancellationToken) =>
        Session.Mounted is { } image ? (await _paths.MatchAsync(image.MountDirectory, pattern, cancellationToken)).Count : null;
}
