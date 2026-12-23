using System.Windows.Controls;
using Ntlike.App.ViewModels.Linux.Rows;
using Ntlike.App.ViewModels.Shared;

namespace Ntlike.Gui.Views.Linux.Rows;

public partial class RowSuggestionBox : UserControl
{
    public RowSuggestionBox()
    {
        InitializeComponent();
    }

    /// <summary>La liste sert de menu : elle se vide après chaque choix, et le champ reste libre.</summary>
    private void OnPicked(object sender, SelectionChangedEventArgs e)
    {
        e.Handled = true;
        if (sender is ComboBox { SelectedItem: Choice<string> choice } box)
        {
            box.SelectedIndex = -1;
            if (DataContext is RowSuggestion suggestion)
            {
                suggestion.Field.Text = choice.Value;
            }
        }
    }
}
