using System.Windows.Controls;
using Ntlike.App.ViewModels.Remove;

namespace Ntlike.Gui.Views.Remove;

public partial class ProtectionListView : UserControl
{
    public ProtectionListView()
    {
        InitializeComponent();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is ProtectionListViewModel list)
        {
            list.Selection = Functions.SelectedItems.OfType<ProtectionRow>().ToList();
        }
    }
}
