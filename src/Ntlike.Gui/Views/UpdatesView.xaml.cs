using System.Windows;
using System.Windows.Controls;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Gui.Infrastructure;

namespace Ntlike.Gui.Views;

public partial class UpdatesView : UserControl
{
    public UpdatesView()
    {
        InitializeComponent();
    }

    private void OnDragOver(object sender, DragEventArgs e) => FileDrop.Accept(e);

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (DataContext is UpdatesViewModel page && FileDrop.Take(e) is { Count: > 0 } paths)
        {
            page.AddPaths(paths);
        }
    }
}
