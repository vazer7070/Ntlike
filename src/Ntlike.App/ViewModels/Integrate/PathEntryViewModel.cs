using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Shared;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>
/// Saisie libre d'un chemin à ajouter à une liste : fichier, dossier, jeton (<c>{preset}</c>…) ou chemin qui n'existe pas encore.
/// Seul un chemin impossible sous Windows est refusé.
/// </summary>
/// <param name="add">Ajoute un chemin nettoyé à la liste.</param>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Integrate.PathEntryView</c>.</remarks>
public sealed partial class PathEntryViewModel(Action<string> add) : ObservableObject
{
    /// <summary>Exemple affiché dans le champ vide.</summary>
    public string? Placeholder { get; init; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    private string _text = string.Empty;

    [ObservableProperty]
    private string? _error;

    partial void OnTextChanged(string value) => Error = null;

    private bool HasText() => !string.IsNullOrWhiteSpace(Text);

    [RelayCommand(CanExecute = nameof(HasText))]
    private void Add()
    {
        foreach (var path in StringListEditorViewModel.SplitLines(Text).Select(IntegrationPaths.Clean).Where(p => p.Length > 0))
        {
            if (PathListEditorViewModel.ValidatePath(path) is { } error)
            {
                (Text, Error) = (path, IntegrationText.Capitalize(error));
                return;
            }

            add(path);
        }

        Text = string.Empty;
    }
}
