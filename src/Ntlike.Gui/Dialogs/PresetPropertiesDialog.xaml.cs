using System.Windows;
using System.Windows.Controls;
using Ntlike.App.Services.Source;

namespace Ntlike.Gui.Dialogs;

/// <summary>Nom, auteur et description du preset courant.</summary>
public partial class PresetPropertiesDialog : Window
{
    private PresetPropertiesDialog(PresetProperties current)
    {
        InitializeComponent();
        NameField.Text = current.Name;
        AuthorField.Text = current.Author ?? string.Empty;
        DescriptionField.Text = current.Description ?? string.Empty;
        DetailsText.Text = current.Details ?? string.Empty;
        DetailsText.Visibility = string.IsNullOrEmpty(current.Details) ? Visibility.Collapsed : Visibility.Visible;
        CheckName();
        Loaded += (_, _) =>
        {
            NameField.Focus();
            NameField.SelectAll();
        };
    }

    /// <summary>Affiche la boîte ; null si l'utilisateur annule.</summary>
    public static PresetProperties? Edit(Window? owner, PresetProperties current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var dialog = new PresetPropertiesDialog(current);
        dialog.PlaceOver(owner);
        return dialog.ShowDialog() == true
            ? new PresetProperties(dialog.NameField.Text, dialog.DescriptionField.Text, dialog.AuthorField.Text)
            : null;
    }

    private void OnNameChanged(object sender, TextChangedEventArgs e) => CheckName();

    private void CheckName()
    {
        var isValid = !string.IsNullOrWhiteSpace(NameField.Text);
        OkButton.IsEnabled = isValid;
        NameError.Visibility = isValid ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
