using System.Windows;
using System.Windows.Controls;
using Ntlike.App.ViewModels.Linux;
using Ntlike.Gui.Infrastructure;

namespace Ntlike.Gui.Views.Linux;

public partial class LinuxSoftwareView : UserControl
{
    public LinuxSoftwareView()
    {
        InitializeComponent();
    }

    private void OnDragOver(object sender, DragEventArgs e) => FileDrop.Accept(e);

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (DataContext is LinuxSoftwareViewModel page && FileDrop.Take(e) is { Count: > 0 } paths)
        {
            await page.AddFilesAsync(paths);
        }
    }
}
