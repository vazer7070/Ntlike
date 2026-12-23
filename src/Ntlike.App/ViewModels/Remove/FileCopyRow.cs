using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Registry;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Remove;

/// <summary>Copie d'un fichier ou d'un dossier dans l'image (<c>settings.files</c>).</summary>
public sealed partial class FileCopyRow : ObservableObject
{
    private const string AllFiles = "Tous les fichiers (*.*)|*.*";

    private readonly ProjectSession _session;
    private readonly IDialogService _dialogs;
    private readonly PresetPathResolver _paths;
    private readonly Action _changed;
    private readonly TypedTexts _typed = new();

    internal FileCopyRow(FileCopy copy, ProjectSession session, IDialogService dialogs, PresetPathResolver paths, Action changed)
    {
        Copy = copy;
        _session = session;
        _dialogs = dialogs;
        _paths = paths;
        _changed = changed;
        Targets = new ImageTargetsViewModel(() => copy.Targets, v => copy.Targets = v, () =>
        {
            OnPropertyChanged(nameof(TargetText));
            changed();
        });
    }

    internal FileCopy Copy { get; }

    /// <summary>
    /// Dossiers courants. Avec <c>\</c> à la fin, la source est copiée sous son nom dans ce dossier ; sans lui, le chemin est celui
    /// du fichier ou du dossier créé.
    /// </summary>
    public IReadOnlyList<Choice<string>> Destinations { get; } =
    [
        new(@"ProgramData\", "Données des applications"),
        new(@"ProgramData\Microsoft\Windows\Start Menu\Programs\", "Menu Démarrer"),
        new(@"Users\Public\Desktop\", "Bureau"),
        new(@"Users\Default\", "Profil par défaut"),
        new(@"Windows\System32\", "Système"),
        new(@"Windows\Web\Wallpaper\", "Fonds d'écran"),
    ];

    public ImageTargetsViewModel Targets { get; }

    public string TargetText => Targets.Summary;

    public bool IsEnabled
    {
        get => Copy.Enabled;
        set => Set(Copy.Enabled, value, v => Copy.Enabled = v, nameof(IsEnabled));
    }

    /// <summary>Remplacer un fichier déjà présent dans l'image.</summary>
    public bool Overwrite
    {
        get => Copy.Overwrite;
        set => Set(Copy.Overwrite, value, v => Copy.Overwrite = v, nameof(Overwrite));
    }

    public string Source
    {
        get => _typed.Show(Copy.Source);
        set => Set(Copy.Source, _typed.Keep(value, PresetPathResolver.Clean(value) ?? string.Empty), v => Copy.Source = v, nameof(Source));
    }

    public string Destination
    {
        get => _typed.Show(Copy.Destination);
        set => Set(Copy.Destination, _typed.Keep(value, PresetPathResolver.Clean(value) ?? string.Empty), v => Copy.Destination = v, nameof(Destination));
    }

    /// <summary>Chemin créé dans l'image, ou null s'il n'est pas connu.</summary>
    internal string? ImagePath
    {
        get
        {
            var path = PathRemovals.Normalize(Copy.Destination, _session.Mounted?.MountDirectory);
            if (Copy.Destination.TrimEnd().EndsWith('\\') || Copy.Destination.TrimEnd().EndsWith('/'))
            {
                path = WinPath.Combine(path, WinPath.GetFileName(Copy.Source.TrimEnd('\\', '/')));
            }

            return path.Length == 0 || path.Contains('{') || path.Contains(':') ? null : path;
        }
    }

    [ObservableProperty]
    private ValidationIssue? _issue;

    [RelayCommand]
    private void BrowseFile() => SetSource(_dialogs.OpenFile("Fichier à copier", AllFiles, StartDirectory));

    [RelayCommand]
    private void BrowseFolder() => SetSource(_dialogs.OpenFolder("Dossier à copier", StartDirectory));

    private bool CanBrowseImage() => _session.IsMounted;

    [RelayCommand(CanExecute = nameof(CanBrowseImage))]
    private void BrowseDestination()
    {
        if (_session.Mounted?.MountDirectory is { } root && _dialogs.OpenFolder("Destination dans l'image", root) is { } folder && WinPath.IsUnder(folder, root))
        {
            Destination = PathRemovals.Normalize(folder, root) is { Length: > 0 } path ? path + '\\' : WinPath.GetFileName(Copy.Source);
        }
    }

    internal void OnImageChanged() => BrowseDestinationCommand.NotifyCanExecuteChanged();

    private string? StartDirectory => _paths.TryResolve(Copy.Source) is { } current ? WinPath.GetDirectoryName(current) : _paths.PresetDirectory;

    private void SetSource(string? path)
    {
        if (path is not null)
        {
            Source = _paths.ToPortablePath(path);
        }
    }

    private void Set<T>(T current, T value, Action<T> set, string property)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            set(value);
            OnPropertyChanged(property);
            _changed();
        }
    }
}
