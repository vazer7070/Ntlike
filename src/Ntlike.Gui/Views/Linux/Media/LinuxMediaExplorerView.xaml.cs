using System.Windows;
using System.Windows.Controls;
using Ntlike.App.ViewModels.Linux.Media;
using Ntlike.Gui.Infrastructure;

namespace Ntlike.Gui.Views.Linux.Media;

public partial class LinuxMediaExplorerView : UserControl
{
    public LinuxMediaExplorerView()
    {
        InitializeComponent();
    }

    private LinuxMediaExplorerViewModel? Explorer => DataContext as LinuxMediaExplorerViewModel;

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, Files) && Explorer is { } explorer)
        {
            explorer.Selection = Files.SelectedItems.OfType<LinuxMediaRow>().ToList();
        }
    }

    private void OnDragOver(object sender, DragEventArgs e) => FileDrop.Accept(e);

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (FileDrop.Take(e) is { Count: > 0 } paths)
        {
            Explorer?.AddPaths(paths);
        }
    }
}
