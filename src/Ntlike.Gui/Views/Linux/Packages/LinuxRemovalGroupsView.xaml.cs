using System.Windows.Controls;
using Ntlike.App.ViewModels.Linux.Packages;

namespace Ntlike.Gui.Views.Linux.Packages;

public partial class LinuxRemovalGroupsView : UserControl
{
    public LinuxRemovalGroupsView()
    {
        InitializeComponent();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is LinuxRemovalGroupsViewModel list)
        {
            list.Selection = Items.SelectedItems.OfType<LinuxRemovalGroupRow>().ToList();
        }
    }
}
