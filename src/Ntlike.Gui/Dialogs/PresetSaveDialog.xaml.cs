using System.Windows;
using Ntlike.App.Services.Source;

namespace Ntlike.Gui.Dialogs;

/// <summary>Mise en garde avant d'écrire un fichier de preset : propriétés inconnues perdues, secrets en clair.</summary>
public partial class PresetSaveDialog : Window
{
    private PresetSaveChoice _choice = PresetSaveChoice.Cancel;

    private PresetSaveDialog(PresetSaveWarning warning)
    {
        InitializeComponent();
        TitleText.Text = warning.ReplacesFile ? "Remplacer ce fichier de preset ?" : "Écrire ce fichier de preset ?";
        PathText.Text = warning.Path;
        ReasonList.ItemsSource = warning.Reasons;

        // Le choix par défaut ne perd jamais rien : un autre fichier s'il y en a un à préserver, sinon l'annulation.
        SaveAsButton.Visibility = warning.ReplacesFile ? Visibility.Visible : Visibility.Collapsed;
        var defaultButton = warning.ReplacesFile ? SaveAsButton : CancelButton;
        defaultButton.IsDefault = true;
        Loaded += (_, _) => defaultButton.Focus();
    }

    /// <summary>Affiche la boîte et renvoie la décision de l'utilisateur.</summary>
    public static PresetSaveChoice Confirm(Window? owner, PresetSaveWarning warning)
    {
        ArgumentNullException.ThrowIfNull(warning);
        var dialog = new PresetSaveDialog(warning);
        dialog.PlaceOver(owner);
        return dialog.ShowDialog() == true ? dialog._choice : PresetSaveChoice.Cancel;
    }

    private void OnSaveAs(object sender, RoutedEventArgs e) => Close(PresetSaveChoice.SaveAs);

    private void OnSave(object sender, RoutedEventArgs e) => Close(PresetSaveChoice.Save);

    private void Close(PresetSaveChoice choice)
    {
        _choice = choice;
        DialogResult = true;
    }
}
