using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;

namespace Ntlike.App.ViewModels.Shared;

/// <summary>
/// Éditeur d'une liste de chemins du preset (fichiers ou dossiers), avec boutons « Parcourir ».
/// Les chemins peuvent contenir les jetons <c>{media}</c>, <c>{preset}</c>, <c>{workspace}</c>... résolus à la construction du plan.
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Shared.PathListEditorView</c>.</remarks>
public sealed partial class PathListEditorViewModel : StringListEditorViewModel
{
    private readonly IDialogService _dialogs;
    private readonly Func<string?>? _initialDirectory;

    /// <param name="list">Accesseur de la liste du preset.</param>
    /// <param name="changed">Appelé après chaque modification.</param>
    /// <param name="dialogs">Boîtes de dialogue (sélection de fichiers et de dossiers).</param>
    /// <param name="initialDirectory">Dossier proposé à l'ouverture des boîtes de dialogue (facultatif).</param>
    /// <param name="validate">Validation supplémentaire d'un chemin (facultative).</param>
    public PathListEditorViewModel(
        Func<List<string>> list,
        Action changed,
        IDialogService dialogs,
        Func<string?>? initialDirectory = null,
        Func<string, string?>? validate = null)
        : base(list, changed, value => ValidatePath(value) ?? validate?.Invoke(value))
    {
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _initialDirectory = initialDirectory;
    }

    /// <summary>Filtre des fichiers proposés (format des boîtes de dialogue Windows).</summary>
    public string FileFilter { get; init; } = "Tous les fichiers (*.*)|*.*";

    /// <summary>Autorise l'ajout de fichiers.</summary>
    public bool AllowFiles { get; init; } = true;

    /// <summary>Autorise l'ajout de dossiers.</summary>
    public bool AllowFolders { get; init; } = true;

    /// <summary>Titre des boîtes de dialogue.</summary>
    public string DialogTitle { get; init; } = "Ajouter";

    [RelayCommand]
    private void BrowseFiles()
    {
        if (!AllowFiles)
        {
            return;
        }

        var files = _dialogs.OpenFiles(DialogTitle, FileFilter, _initialDirectory?.Invoke());
        AddRange(files);
    }

    [RelayCommand]
    private void BrowseFolder()
    {
        if (!AllowFolders)
        {
            return;
        }

        var folder = _dialogs.OpenFolder(DialogTitle, _initialDirectory?.Invoke());
        if (folder is not null)
        {
            AddRange([folder]);
        }
    }

    /// <summary>Validation commune des chemins Windows (avec jetons) : caractères interdits, guillemets.</summary>
    public static string? ValidatePath(string value)
    {
        if (value.Any(char.IsControl))
        {
            return "caractère de contrôle interdit.";
        }

        if (value.IndexOfAny(['"', '<', '>', '|']) >= 0)
        {
            return "caractère interdit dans un chemin (\" < > |).";
        }

        return null;
    }

    protected override string Normalize(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();

        // Chemins collés depuis l'Explorateur (« Copier en tant que chemin d'accès ») : guillemets englobants retirés.
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            trimmed = trimmed[1..^1].Trim();
        }

        return trimmed;
    }
}
