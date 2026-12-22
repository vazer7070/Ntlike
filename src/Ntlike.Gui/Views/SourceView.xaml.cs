using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ntlike.App.ViewModels.Pages;

namespace Ntlike.Gui.Views;

public partial class SourceView : UserControl
{
    public SourceView()
    {
        InitializeComponent();

        // Coller un fichier copié dans l'Explorateur (ou un chemin, y compris entre guillemets) charge la source.
        CommandManager.AddPreviewCanExecuteHandler(this, OnPreviewCanPaste);
        CommandManager.AddPreviewExecutedHandler(this, OnPreviewPaste);
    }

    private SourceViewModel? ViewModel => DataContext as SourceViewModel;

    // ----- Glisser-déposer : événements « Preview », car la zone de saisie du chemin refuse les fichiers d'elle-même. -----

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var accepted = e.Data.GetDataPresent(DataFormats.FileDrop);
        if (!accepted)
        {
            return;
        }

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        DropOverlay.Visibility = Visibility.Visible;
    }

    private void OnDragLeave(object sender, DragEventArgs e) => DropOverlay.Visibility = Visibility.Collapsed;

    private async void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.DropAsync(paths);
        }
    }

    private void OnPreviewCanPaste(object sender, CanExecuteRoutedEventArgs e)
    {
        if (e.Command == ApplicationCommands.Paste && ReadCopiedFiles().Count > 0)
        {
            e.CanExecute = true;
            e.Handled = true;
        }
    }

    private async void OnPreviewPaste(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command == ApplicationCommands.Paste && ReadCopiedFiles() is { Count: > 0 } files && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.DropAsync(files);
        }
    }

    private static List<string> ReadCopiedFiles()
    {
        try
        {
            return Clipboard.ContainsFileDropList() ? Clipboard.GetFileDropList().OfType<string>().ToList() : [];
        }
        catch (ExternalException)
        {
            // Presse-papiers verrouillé par une autre application.
            return [];
        }
    }

    // ----- Clavier et molette -----

    private void OnPathKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !PathBox.IsDropDownOpen && ViewModel?.LoadCommand is { } load && load.CanExecute(null))
        {
            e.Handled = true;
            load.Execute(null);
        }
    }

    /// <summary>La grille absorberait la molette même sans rien à faire défiler : la page défile alors à sa place.</summary>
    private void OnGridMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || FindScrollViewer(EditionsGrid) is { ScrollableHeight: > 0 })
        {
            return;
        }

        e.Handled = true;
        PageScroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = EditionsGrid });
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as ScrollViewer ?? FindScrollViewer(child)) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
