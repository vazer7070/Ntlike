using System.Windows;
using System.Windows.Controls;
using Ntlike.App.ViewModels.Linux.Files;
using Ntlike.Gui.Infrastructure;

namespace Ntlike.Gui.Views.Linux.Files;

public partial class LinuxExplorerView : UserControl
{
    public LinuxExplorerView()
    {
        InitializeComponent();
    }

    private LinuxExplorerViewModel? Explorer => DataContext as LinuxExplorerViewModel;

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, Files) && Explorer is { } explorer)
        {
            explorer.Selection = Files.SelectedItems.OfType<LinuxFileRow>().ToList();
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
