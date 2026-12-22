using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Files;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Copie d'un fichier ou d'un dossier de l'ordinateur de construction vers l'image.</summary>
public sealed partial class FileCopyViewModel : CheckedInput
{
    private const string AllFiles = "Tous les fichiers (*.*)|*.*";

    private readonly ProjectSession _session;
    private readonly IDialogService _dialogs;
    private readonly PresetPathResolver _paths;
    private readonly SystemSettingsInspector _inspector;
    private string _source;
    private string _destination;

    internal FileCopyViewModel(
        ICheckedInputOwner owner,
        FileCopy copy,
        ProjectSession session,
        IDialogService dialogs,
        PresetPathResolver paths,
        SystemSettingsInspector inspector)
        : base(owner)
    {
        Copy = copy;
        _session = session;
        _dialogs = dialogs;
        _paths = paths;
        _inspector = inspector;
        _source = copy.Source ?? string.Empty;
        _destination = copy.Destination ?? string.Empty;
    }

    /// <summary>
    /// Dossiers de destination courants. Le « \ » final signifie « dans ce dossier, sous le même nom » ; sans lui, le chemin est
    /// celui du fichier ou du dossier créé.
    /// </summary>
    public static IReadOnlyList<Choice<string>> CommonDestinations { get; } =
    [
        new(@"ProgramData\", "Données communes des applications"),
        new(@"ProgramData\Microsoft\Windows\Start Menu\Programs\", "Menu Démarrer de tous les utilisateurs"),
        new(@"Users\Public\Desktop\", "Bureau de tous les utilisateurs"),
        new(@"Users\Default\", "Profil par défaut, recopié pour chaque nouveau compte"),
        new(@"Windows\Web\Wallpaper\", "Fonds d'écran de Windows"),
    ];

    /// <summary>Dossiers proposés dans la liste de la destination.</summary>
    public IReadOnlyList<Choice<string>> Destinations => CommonDestinations;

    /// <summary>Élément du preset.</summary>
    internal FileCopy Copy { get; }

    public override string Label => WinPath.GetFileName(PresetPathResolver.Clean(_source) ?? string.Empty) is { Length: > 0 } name
        ? $"copie de {name}"
        : "copie sans source";

    /// <summary>La copie est faite (sinon elle reste dans la liste, sans effet).</summary>
    public bool IsEnabled
    {
        get => Copy.Enabled;
        set
        {
            if (Copy.Enabled != value)
            {
                Copy.Enabled = value;
                OnPropertyChanged();
                Owner.OnInputEdited(this);
            }
        }
    }

    /// <summary>Fichier ou dossier à copier (jetons et chemins relatifs au preset acceptés).</summary>
    public string Source
    {
        get => _source;
        set
        {
            if (SetProperty(ref _source, value ?? string.Empty))
            {
                Copy.Source = PresetPathResolver.Clean(_source) ?? string.Empty;
                Owner.OnInputEdited(this);
            }
        }
    }

    /// <summary>Destination relative à la racine de l'image.</summary>
    public string Destination
    {
        get => _destination;
        set
        {
            if (SetProperty(ref _destination, value ?? string.Empty))
            {
                Copy.Destination = PresetPathResolver.Clean(_destination) ?? string.Empty;
                Owner.OnInputEdited(this);
            }
        }
    }

    /// <summary>Vrai si une image est montée : la destination peut être choisie dans ses dossiers.</summary>
    public bool CanBrowseImage => _session.IsMounted;

    private protected override bool IsActive => Copy.Enabled;

    [RelayCommand]
    private void BrowseFile() => SetSource(_dialogs.OpenFile("Fichier à copier dans l'image", AllFiles, StartDirectory));

    [RelayCommand]
    private void BrowseFolder() => SetSource(_dialogs.OpenFolder("Dossier à copier dans l'image", StartDirectory));

    /// <summary>Choisit le dossier de destination dans l'image montée.</summary>
    [RelayCommand(CanExecute = nameof(CanBrowseImage))]
    private void BrowseDestination()
    {
        if (_session.Mounted?.MountDirectory is not { } root
            || _dialogs.OpenFolder("Dossier de destination dans l'image montée", root) is not { } folder)
        {
            return;
        }

        // Chemin rendu relatif à l'image ; un dossier choisi ailleurs est refusé avec l'explication de NTLike.
        if (WinPath.IsUnder(folder, root) && ImageDestinations.TryNormalize(folder, root, out _) is { } relative)
        {
            Destination = relative + WinPath.Separator;
        }
        else
        {
            _dialogs.ShowWarning("Destination", $"Choisissez un dossier de l'image montée : « {folder} » n'est pas un sous-dossier de {root}.");
        }
    }

    /// <summary>L'image a été montée ou démontée.</summary>
    internal void NotifyImageChanged()
    {
        OnPropertyChanged(nameof(CanBrowseImage));
        BrowseDestinationCommand.NotifyCanExecuteChanged();
    }

    private protected override Task<SettingCheck> RunCheckAsync(CancellationToken cancellationToken) => Copy.Enabled
        ? _inspector.CheckCopyAsync(Copy.Source, Copy.Destination, cancellationToken)
        : Task.FromResult(new SettingCheck([], "Désactivée : cette copie ne sera pas faite."));

    private string? StartDirectory => _paths.TryResolve(Copy.Source) is { } current ? WinPath.GetDirectoryName(current) : _paths.PresetDirectory;

    private void SetSource(string? path)
    {
        if (path is not null)
        {
            Source = _paths.ToPortablePath(path);
        }
    }
}
