using System.Windows.Controls;
using Ntlike.App.ViewModels.Linux.Rows;
using Ntlike.App.ViewModels.Shared;

namespace Ntlike.Gui.Views.Linux.Rows;

public partial class RowNamesBox : UserControl
{
    public RowNamesBox()
    {
        InitializeComponent();
    }

    /// <summary>La liste sert de menu : une valeur choisie s'ajoute aussitôt.</summary>
    private void OnPicked(object sender, SelectionChangedEventArgs e)
    {
        e.Handled = true;
        if (sender is ComboBox { SelectedItem: Choice<string> choice } box)
        {
            box.SelectedIndex = -1;
            if (DataContext is RowNames names)
            {
                names.Text = string.Empty;
                names.Add([choice.Value]);
            }
        }
    }
}
