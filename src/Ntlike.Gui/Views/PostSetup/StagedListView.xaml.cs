using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ntlike.App.ViewModels.PostSetup;

namespace Ntlike.Gui.Views.PostSetup;

/// <summary>
/// Liste à réordonner. Le glisser suit la souris capturée, sans glisser-déposer OLE : celui-ci est coupé quand NTLike a les droits
/// d'administrateur (<see cref="Infrastructure.ElevatedFileDrop"/>).
/// </summary>
public partial class StagedListView : UserControl
{
    private StagedItemViewModel? _dragged;

    public StagedListView()
    {
        InitializeComponent();
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not StagedListViewModel list || !IsGrip(e.OriginalSource as DependencyObject, out var item))
        {
            return;
        }

        list.Selected = item;
        _dragged = item;
        List.CaptureMouse();
        e.Handled = true;
    }

    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragged is not { } item || DataContext is not StagedListViewModel list)
        {
            return;
        }

        e.Handled = true;
        var from = list.Items.IndexOf(item);
        var target = -1;
        for (var i = 0; i < list.Items.Count; i++)
        {
            if (List.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem row || i == from)
            {
                continue;
            }

            // Le milieu de la ligne doit être dépassé : deux lignes de hauteurs différentes ne s'échangent pas sans fin.
            var y = e.GetPosition(row).Y;
            if (i > from && y > row.ActualHeight / 2)
            {
                target = i;
            }
            else if (i < from && y < row.ActualHeight / 2)
            {
                target = i;
                break;
            }
        }

        if (target >= 0)
        {
            list.MoveTo(item, list.Items[target]);
            List.ScrollIntoView(item);
        }
    }

    private void OnPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragged is not null)
        {
            e.Handled = true;
            List.ReleaseMouseCapture();
        }
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e) => _dragged = null;

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (List.SelectedItem is { } item)
        {
            List.ScrollIntoView(item);
        }
    }

    private static bool IsGrip(DependencyObject? source, out StagedItemViewModel item)
    {
        for (; source is not null and not ListBoxItem; source = VisualTreeHelper.GetParent(source))
        {
            if (source is Border { Name: "Grip", DataContext: StagedItemViewModel dragged })
            {
                item = dragged;
                return true;
            }
        }

        item = null!;
        return false;
    }
}
