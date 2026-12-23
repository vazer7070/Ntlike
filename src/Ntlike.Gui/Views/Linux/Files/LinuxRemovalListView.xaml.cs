using System.Windows.Controls;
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
}
