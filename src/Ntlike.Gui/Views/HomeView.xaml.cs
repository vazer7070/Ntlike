using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Ntlike.App.ViewModels.Pages;

namespace Ntlike.Gui.Views;

public partial class HomeView : UserControl
{
    public HomeView()
    {
        InitializeComponent();
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return;
        }

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        Highlight(true);
    }

    private void OnDragLeave(object sender, DragEventArgs e) => Highlight(false);

    private void OnDrop(object sender, DragEventArgs e)
    {
        Highlight(false);
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths && DataContext is HomeViewModel viewModel)
        {
            e.Handled = true;
            viewModel.Drop(paths);
        }
    }

    private void Highlight(bool isOver)
    {
        DropFrame.Fill = (Brush)FindResource(isOver ? "AccentLightBrush" : "SurfaceBrush");
        DropFrame.Stroke = (Brush)FindResource(isOver ? "AccentBrush" : "BorderStrongBrush");
    }
}
