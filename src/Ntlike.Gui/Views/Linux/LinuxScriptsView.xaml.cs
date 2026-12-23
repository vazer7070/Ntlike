using System.Windows;
using System.Windows.Controls;
using Ntlike.App.ViewModels.Linux;
using Ntlike.Gui.Infrastructure;

namespace Ntlike.Gui.Views.Linux;

public partial class LinuxScriptsView : UserControl
{
    public LinuxScriptsView()
    {
        InitializeComponent();
    }

    private void OnDragOver(object sender, DragEventArgs e) => FileDrop.Accept(e);

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (DataContext is LinuxScriptsViewModel page && FileDrop.Take(e) is { Count: > 0 } paths)
        {
            page.AddFiles(paths);
        }
    }
}
