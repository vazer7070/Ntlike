using System.Windows;
using System.Windows.Controls;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Gui.Infrastructure;

namespace Ntlike.Gui.Views;

public partial class DriversView : UserControl
{
    public DriversView()
    {
        InitializeComponent();
    }

    private void OnDragOver(object sender, DragEventArgs e) => FileDrop.Accept(e);

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (DataContext is DriversViewModel page && FileDrop.Take(e) is { Count: > 0 } paths)
        {
            page.AddPaths(paths);
        }
    }
}
