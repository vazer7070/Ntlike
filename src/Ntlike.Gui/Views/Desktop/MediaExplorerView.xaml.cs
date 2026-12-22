using System.Windows;
using System.Windows.Controls;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.Gui.Infrastructure;

namespace Ntlike.Gui.Views.Desktop;

public partial class MediaExplorerView : UserControl
{
    public MediaExplorerView()
    {
        InitializeComponent();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is MediaExplorerViewModel explorer)
        {
            explorer.Selection = Files.SelectedItems.OfType<MediaRow>().ToList();
        }
    }

    private void OnDragOver(object sender, DragEventArgs e) => FileDrop.Accept(e);

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (DataContext is MediaExplorerViewModel explorer && FileDrop.Take(e) is { Count: > 0 } paths)
        {
            explorer.AddPaths(paths);
        }
    }
}
