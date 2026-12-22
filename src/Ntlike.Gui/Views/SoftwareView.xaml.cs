using System.Windows;
using System.Windows.Controls;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Gui.Infrastructure;

namespace Ntlike.Gui.Views;

public partial class SoftwareView : UserControl
{
    public SoftwareView()
    {
        InitializeComponent();
    }

    private void OnDragOver(object sender, DragEventArgs e) => FileDrop.Accept(e);

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (DataContext is SoftwareViewModel page && FileDrop.Take(e) is { Count: > 0 } paths)
        {
            await page.AddFilesAsync(paths);
        }
    }
}
