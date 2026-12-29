using System.Windows.Controls;
using System.Windows.Input;

namespace Ntlike.Gui.Views.Exchange;

/// <summary>Différences entre deux presets, partie par partie.</summary>
public partial class DifferencesView : UserControl
{
    public DifferencesView() => InitializeComponent();

    private void OnRowSelected(object sender, SelectionChangedEventArgs e)
    {
        if (sender is DataGrid { SelectedItem: { } row } grid)
        {
            grid.ScrollIntoView(row);
        }
    }

    /// <summary>Entrée ne valide pas la fenêtre pendant une recherche.</summary>
    private void OnSearchKeyDown(object sender, KeyEventArgs e) => e.Handled = e.Key == Key.Enter;
}
