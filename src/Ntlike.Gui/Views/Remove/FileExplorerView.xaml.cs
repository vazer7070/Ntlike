using System.Windows.Controls;
using Ntlike.App.ViewModels.Remove;

namespace Ntlike.Gui.Views.Remove;

public partial class FileExplorerView : UserControl
{
    public FileExplorerView()
    {
        InitializeComponent();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is FileExplorerViewModel explorer)
        {
            explorer.Selection = Files.SelectedItems.OfType<FileRow>().ToList();
        }
    }
}
