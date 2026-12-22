using System.Windows.Controls;
using Ntlike.App.ViewModels.Remove;

namespace Ntlike.Gui.Views.Remove;

public partial class PatternListView : UserControl
{
    public PatternListView()
    {
        InitializeComponent();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is PatternListViewModel list)
        {
            list.Selection = Patterns.SelectedItems.OfType<PatternRow>().ToList();
        }
    }
}
