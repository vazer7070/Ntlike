using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ntlike.App.Services.Source;
using Ntlike.Core.Presets;

namespace Ntlike.Gui.Dialogs;

/// <summary>Choix d'un modèle livré avec NTLike et du nom du nouveau preset.</summary>
public partial class PresetTemplateDialog : Window
{
    /// <summary>Vrai dès que l'utilisateur a saisi un nom : changer de modèle ne le remplace plus.</summary>
    private bool _nameEdited;
    private bool _settingName;

    private PresetTemplateDialog(IReadOnlyList<PresetTemplateInfo> templates)
    {
        InitializeComponent();
        TemplateList.ItemsSource = templates;
        TemplateList.SelectedIndex = 0;
        Loaded += (_, _) =>
        {
            // Le focus sur l'élément (et non sur la liste) permet de parcourir les modèles avec les flèches dès l'ouverture.
            if (TemplateList.ItemContainerGenerator.ContainerFromIndex(TemplateList.SelectedIndex) is ListBoxItem item)
            {
                item.Focus();
            }
        };
    }

    /// <summary>Affiche la boîte ; null si l'utilisateur annule.</summary>
    public static PresetTemplateChoice? Choose(Window? owner, IReadOnlyList<PresetTemplateInfo> templates)
    {
        ArgumentNullException.ThrowIfNull(templates);
        var dialog = new PresetTemplateDialog(templates);
        dialog.PlaceOver(owner);
        return dialog.ShowDialog() == true && dialog.TemplateList.SelectedItem is PresetTemplateInfo template
            ? new PresetTemplateChoice(template.Id, dialog.NameField.Text.Trim())
            : null;
    }

    private void OnTemplateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_nameEdited && TemplateList.SelectedItem is PresetTemplateInfo template)
        {
            _settingName = true;
            NameField.Text = template.Name;
            _settingName = false;
        }

        UpdateCreateButton();
    }

    private void OnNameChanged(object sender, TextChangedEventArgs e)
    {
        // Un nom effacé redevient celui du modèle choisi ensuite.
        _nameEdited = !_settingName && NameField.Text.Trim().Length > 0;
        UpdateCreateButton();
    }

    private void UpdateCreateButton() =>
        CreateButton.IsEnabled = TemplateList.SelectedItem is not null && NameField.Text.Trim().Length > 0;

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Un double-clic dans la barre de défilement ne choisit rien.
        for (var element = e.OriginalSource as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is ListBoxItem)
            {
                Accept();
                return;
            }
        }
    }

    private void OnCreate(object sender, RoutedEventArgs e) => Accept();

    private void Accept()
    {
        if (CreateButton.IsEnabled)
        {
            DialogResult = true;
        }
    }
}
