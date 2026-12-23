using System.Windows;
using System.Windows.Controls;
using Ntlike.App.ViewModels.Linux.Packages;

namespace Ntlike.Gui.Views.Linux.Packages;

public partial class LinuxInstalledView : UserControl
{
    public LinuxInstalledView()
    {
        InitializeComponent();
    }

    private void OnSelectAll(object sender, RoutedEventArgs e)
    {
        Items.Focus();
        Items.SelectAll();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is LinuxInstalledViewModel list)
        {
            list.Selection = Items.SelectedItems.OfType<LinuxPackageRow>().ToList();
        }
    }
}
