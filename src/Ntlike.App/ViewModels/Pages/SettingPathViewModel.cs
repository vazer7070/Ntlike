using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Registry;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>
/// Chemin d'un fichier ou d'un dossier de la page « Paramètres système » : saisie, choix dans l'Explorateur et contrôle en
/// arrière-plan.
/// </summary>
public sealed partial class SettingPathViewModel : CheckedInput
{
    private readonly IDialogService _dialogs;
    private readonly PresetPathResolver _paths;
    private readonly Action<string?> _write;
    private readonly Func<string, CancellationToken, Task<SettingCheck>> _check;
    private readonly string? _filter;
    private string _path = string.Empty;

    /// <param name="example">Exemple affiché dans le champ vide.</param>
    /// <param name="filter">Filtre de fichiers, ou null pour choisir un dossier.</param>
    /// <param name="write">Écrit le chemin dans le preset (null si le champ est vide).</param>
    /// <param name="check">Contrôle d'un chemin non vide.</param>
    internal SettingPathViewModel(
        ICheckedInputOwner owner,
        string label,
        string example,
        string? filter,
        IDialogService dialogs,
        PresetPathResolver paths,
        Action<string?> write,
        Func<string, CancellationToken, Task<SettingCheck>> check)
        : base(owner)
    {
        Label = label;
        Example = example;
        _filter = filter;
        _dialogs = dialogs;
        _paths = paths;
        _write = write;
        _check = check;
    }

    public override string Label { get; }

    /// <summary>Exemple affiché dans le champ vide.</summary>
    public string Example { get; }

    /// <summary>Texte du champ. Le preset reçoit le chemin sans espaces ni guillemets autour, ou null si le champ est vide.</summary>
    public string Path
    {
        get => _path;
        set
        {
            if (SetProperty(ref _path, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasPath));
                _write(PresetPathResolver.Clean(_path));
                Owner.OnInputEdited(this);
            }
        }
    }

    public bool HasPath => !string.IsNullOrWhiteSpace(_path);

    /// <summary>Choisit le fichier ou le dossier ; son chemin est relatif au preset (<c>{preset}</c>) quand il est rangé à côté de lui.</summary>
    [RelayCommand]
    private void Browse()
    {
        var start = _paths.TryResolve(PresetPathResolver.Clean(_path)) is { } current
            ? Core.Utilities.WinPath.GetDirectoryName(current)
            : _paths.PresetDirectory;
        var chosen = _filter is null ? _dialogs.OpenFolder(Label, start) : _dialogs.OpenFile(Label, _filter, start);
        if (chosen is not null)
        {
            Path = _paths.ToPortablePath(chosen);
        }
    }

    /// <summary>Affiche la valeur du preset sans la réécrire.</summary>
    internal void Load(string? path)
    {
        _path = path ?? string.Empty;
        OnPropertyChanged(nameof(Path));
        OnPropertyChanged(nameof(HasPath));
    }

    private protected override Task<SettingCheck> RunCheckAsync(CancellationToken cancellationToken) =>
        PresetPathResolver.Clean(_path) is { } path ? _check(path, cancellationToken) : Task.FromResult(SettingCheck.None);
}
