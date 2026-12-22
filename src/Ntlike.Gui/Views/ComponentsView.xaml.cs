using System.Windows;
using System.Windows.Controls;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Remove;

namespace Ntlike.Gui.Views;

public partial class ComponentsView : UserControl
{
    public ComponentsView()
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
        if (DataContext is ComponentsViewModel page)
        {
            page.Selection = Items.SelectedItems.OfType<ComponentRow>().ToList();
        }
    }
}
