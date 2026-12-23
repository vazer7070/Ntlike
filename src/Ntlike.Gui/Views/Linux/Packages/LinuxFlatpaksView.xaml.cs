using System.Windows.Controls;
using Ntlike.App.ViewModels.Linux.Packages;

namespace Ntlike.Gui.Views.Linux.Packages;

public partial class LinuxFlatpaksView : UserControl
{
    public LinuxFlatpaksView()
    {
        InitializeComponent();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is LinuxBundleListViewModel list)
        {
            list.Selection = Items.SelectedItems.OfType<LinuxBundleRow>().ToList();
        }
    }
}
