using System.Windows.Controls;
using System.Windows.Input;
using Ntlike.App.ViewModels.Linux.Files;

namespace Ntlike.Gui.Views.Linux.Files;

public partial class LinuxRemovalListView : UserControl
{
    public LinuxRemovalListView()
    {
        InitializeComponent();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is LinuxRemovalListViewModel list)
        {
            list.Selection = Lines.SelectedItems.OfType<LinuxRemovalRow>().ToList();
        }
    }

    /// <summary>Dans une case ouverte, Alt+Haut et Alt+Bas ne déplacent pas la ligne : la saisie serait perdue et la grille resterait en édition.</summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox && Keyboard.Modifiers == ModifierKeys.Alt && (e.Key == Key.System ? e.SystemKey : e.Key) is Key.Up or Key.Down)
        {
            e.Handled = true;
        }
    }
}
