using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Registry;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Remove;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Contenu du support d'installation : explorateur, fichiers ajoutés, retraits, édition et clé.</summary>
public sealed partial class MediaViewModel : AdditionPageViewModel
{
    private const int FilesTab = 1;
    private const int RemovalsTab = 2;

    private readonly AdditionServices _services;
    private readonly ImagePathMatcher _paths;

    /// <summary>Onglet : 0 support, 1 ajouts, 2 retraits, 3 édition et clé.</summary>
    [ObservableProperty]
    private int _selectedTab;

    public MediaViewModel(AdditionServices services, IImageInventory inventory, ImagePathMatcher paths, PresetSectionValidator validator)
        : base(services.Session)
    {
        _services = services;
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        Files = new AdditionListViewModel(
            "Ajouts", "Aucun fichier ajouté", AdditionSource.Of(() => Session.Preset.Media.Files, f => new MediaFileViewModel(f, services)), OnFilesChanged)
        {
            NameHeader = "Source",
            KindHeader = "Destination",
            Actions = [new("Ajouter", new RelayCommand(() => Files!.Add([new MediaFile()]))), new("Fichiers…", AddFilesCommand), new("Dossier…", AddFolderCommand)],
            AddPaths = Add,
        };
        Explorer = new MediaExplorerViewModel(services, inventory, Files, OnRemovalsChanged);
        Removals = new PatternListViewModel(
        [
            new PatternSource("Support", "media.removePaths", () => Session.Preset.Media.RemovePaths, @"sources\fr-fr\*.txt", CountAsync)
            {
                Normalize = path => MediaRemovals.Normalize(path, Session.MediaRoot),
            },
        ], validator, OnRemovalsChanged)
        {
            EmptyText = "Aucun retrait",
        };
        Setup = new MediaSetupViewModel(services);
        Lists = [Files];
        Attach(Setup);
        Load();
    }

    public override string Title => "Support";

    public override string Glyph => "\uE88E";

    public override NavGroup Group => NavGroup.Finish;

    public override int Order => 20;

    /// <summary>La source choisie n'a pas de support, ou null.</summary>
    public FieldIssue? SourceIssue => Session.SourcePath is { Length: > 0 } source
        && new BuildRequest { SourcePath = source, WorkspaceRoot = string.Empty }.ResolveSourceKind() is not (SourceKind.Iso or SourceKind.MediaFolder)
            ? new FieldIssue(IssueSeverity.Warning, "Ignoré : la source est une image seule.")
            : null;

    public MediaExplorerViewModel Explorer { get; }

    public AdditionListViewModel Files { get; }

    public PatternListViewModel Removals { get; }

    public string RemovalsHeader => Session.Preset.Media.RemovePaths.Count is > 0 and var count ? $"Retraits ({count})" : "Retraits";

    public MediaSetupViewModel Setup { get; }

    internal override Task Inspection => Task.WhenAll(base.Inspection, Explorer.Loading, Removals.Completion);

    protected override IReadOnlyList<AdditionListViewModel> Lists { get; }

    protected override IReadOnlyList<InspectedViewModel> Singles => [Setup];

    public override async Task OnActivatedAsync()
    {
        if (!Explorer.HasMedia && SelectedTab == 0)
        {
            SelectedTab = FilesTab;
        }

        // Le contenu du support n'attend pas l'examen des fichiers ajoutés.
        var opening = Explorer.OpenAsync();
        await base.OnActivatedAsync();
        await opening;
    }

    public override void OnDeactivated()
    {
        base.OnDeactivated();
        Explorer.Cancel();
        Removals.Cancel();
    }

    protected override void Load()
    {
        base.Load();
        Setup.Reload();
        ShowRemovals();
        Explorer.Refresh();
    }

    protected override void OnSessionChanged()
    {
        base.OnSessionChanged();
        OnPropertyChanged(nameof(SourceIssue));
        if (Explorer.ReadRoot != Explorer.MediaRoot)
        {
            Explorer.Invalidate();
            Removals.Refresh();
            if (IsActive)
            {
                _ = Explorer.OpenAsync();
            }
        }
    }

    partial void OnSelectedTabChanged(int value) => Removals.IsVisible = value == RemovalsTab;

    private void OnFilesChanged()
    {
        OnChanged();
        Explorer.Refresh();
    }

    private void OnRemovalsChanged()
    {
        OnChanged();
        ShowRemovals();
        Explorer.Refresh();
    }

    private void ShowRemovals()
    {
        OnPropertyChanged(nameof(RemovalsHeader));
        Removals.Refresh();
    }

    [RelayCommand]
    private void AddFiles() => Add(_services.Dialogs.OpenFiles("Fichiers à copier", AdditionServices.AllFiles, _services.Paths.PresetDirectory));

    [RelayCommand]
    private void AddFolder()
    {
        if (_services.Dialogs.OpenFolder("Dossier à copier", _services.Paths.PresetDirectory) is { } folder)
        {
            Add([folder]);
        }
    }

    private void Add(IReadOnlyList<string> paths) => Files.Add(MediaExplorerViewModel.MediaFiles(_services, paths, string.Empty));

    private async Task<int?> CountAsync(string pattern, CancellationToken cancellationToken) =>
        Explorer.MediaRoot is { } root ? (await _paths.MatchAsync(root, pattern, cancellationToken)).Count : null;
}
