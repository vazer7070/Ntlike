using System.Windows.Controls;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Remove;

namespace Ntlike.Gui.Views;

public partial class TasksView : UserControl
{
    public TasksView()
    {
        InitializeComponent();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is TasksViewModel page)
        {
            page.Selection = Tasks.SelectedItems.OfType<TaskRow>().ToList();
        }
    }
}
