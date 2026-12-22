using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Shared;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>
/// Champ de chemin du preset avec boutons « Parcourir » : jetons acceptés, chemin réel affiché quand il en contient,
/// contrôle de la saisie.
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Integrate.PathFieldView</c>.</remarks>
public sealed partial class PathFieldViewModel : ObservableObject
{
    private readonly Func<string?> _get;
    private readonly Action<string?> _set;
    private readonly Action _changed;
    private readonly IDialogService _dialogs;
    private readonly Func<IntegrationPaths> _paths;
    private string _text;

    /// <param name="get">Lecture du chemin dans le preset.</param>
    /// <param name="set">Écriture dans le preset (null si le champ est vidé).</param>
    /// <param name="changed">Appelé après chaque modification (ex. <c>session.MarkDirty</c>).</param>
    public PathFieldViewModel(Func<string?> get, Action<string?> set, Action changed, IDialogService dialogs, Func<IntegrationPaths> paths)
    {
        _get = get ?? throw new ArgumentNullException(nameof(get));
        _set = set ?? throw new ArgumentNullException(nameof(set));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _text = get() ?? string.Empty;
    }

    /// <summary>Nom du champ (accessibilité et titre des boîtes de dialogue).</summary>
    public string Label { get; init; } = "Chemin";

    /// <summary>Exemple affiché dans le champ vide.</summary>
    public string? Placeholder { get; init; }

    /// <summary>Filtre des fichiers proposés ; null = pas de bouton « Fichier ».</summary>
    public string? FileFilter { get; init; }

    /// <summary>Propose le choix d'un dossier.</summary>
    public bool AllowFolder { get; init; }

    /// <summary>Contrôle propre au champ : message d'erreur, ou null. Reçoit le chemin nettoyé (éventuellement vide).</summary>
    public Func<string, string?>? Validate { get; init; }

    public bool AllowFile => FileFilter is not null;

    /// <summary>Saisie telle quelle ; le preset reçoit le chemin nettoyé (<see cref="IntegrationPaths.Clean"/>).</summary>
    public string Text
    {
        get => _text;
        set
        {
            var text = value ?? string.Empty;
            if (!SetProperty(ref _text, text))
            {
                return;
            }

            var cleaned = IntegrationPaths.Clean(text);
            if (cleaned != (_get() ?? string.Empty))
            {
                _set(cleaned.Length == 0 ? null : cleaned);
                _changed();
            }

            RefreshDerived();
        }
    }

    /// <summary>Erreur de saisie, ou null.</summary>
    public string? Error
    {
        get
        {
            var path = IntegrationPaths.Clean(_text);
            return (path.Length == 0 ? null : PathListEditorViewModel.ValidatePath(path)) is { } invalid
                ? IntegrationText.Capitalize(invalid)
                : Validate?.Invoke(path);
        }
    }

    /// <summary>Chemin réel si la saisie contient un jeton ou est relative ; null sinon.</summary>
    public string? Resolved
    {
        get
        {
            var path = IntegrationPaths.Clean(_text);
            var resolved = _paths().Resolve(path);
            return resolved is null || !path.Contains('{') ? null : resolved;
        }
    }

    /// <summary>Le chemin est dans le dossier du preset : il peut commencer par <c>{preset}</c>.</summary>
    public bool CanMakePortable => _paths().MakePortable(_text) != IntegrationPaths.Clean(_text);

    /// <summary>Relit le preset et les valeurs des jetons.</summary>
    public void Reload()
    {
        var value = _get() ?? string.Empty;
        if (value != IntegrationPaths.Clean(_text))
        {
            _text = value;
            OnPropertyChanged(nameof(Text));
        }

        RefreshDerived();
    }

    [RelayCommand]
    private void BrowseFile()
    {
        if (FileFilter is not null && _dialogs.OpenFile(Label, FileFilter, InitialDirectory()) is { Length: > 0 } file)
        {
            Text = file;
        }
    }

    [RelayCommand]
    private void BrowseFolder()
    {
        if (AllowFolder && _dialogs.OpenFolder(Label, InitialDirectory()) is { Length: > 0 } folder)
        {
            Text = folder;
        }
    }

    [RelayCommand]
    private void MakePortable() => Text = _paths().MakePortable(_text);

    private string? InitialDirectory()
    {
        var resolved = _paths().Resolve(IntegrationPaths.Clean(_text));
        return resolved is null ? _paths().PresetDirectory : Ntlike.Core.Utilities.WinPath.GetDirectoryName(resolved) ?? resolved;
    }

    private void RefreshDerived()
    {
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(Resolved));
        OnPropertyChanged(nameof(CanMakePortable));
    }
}
