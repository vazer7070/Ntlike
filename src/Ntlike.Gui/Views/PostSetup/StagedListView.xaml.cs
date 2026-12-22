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
        if (_dragged is { } item)
        {
            e.Handled = true;
            DragTo(item, e.GetPosition(List).Y);
        }
    }

    /// <summary>
    /// Déplace un élément jusqu'à la ligne placée à cette hauteur dans la liste. Le milieu de cette ligne doit être dépassé :
    /// deux lignes de hauteurs différentes ne s'échangent pas sans fin.
    /// </summary>
    public void DragTo(StagedItemViewModel item, double y)
    {
        if (DataContext is not StagedListViewModel list)
        {
            return;
        }

        var from = list.Items.IndexOf(item);
        var target = from;
        for (var i = 0; i < list.Items.Count; i++)
        {
            if (i == from || List.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem { IsVisible: true } row)
            {
                continue;
            }

            var middle = row.TranslatePoint(new Point(0, row.ActualHeight / 2), List).Y;
            if (i > from && y > middle)
            {
                target = i;
            }
            else if (i < from && y < middle)
            {
                target = i;
                break;
            }
        }

        if (target != from)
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
        if (DataContext is not StagedListViewModel list)
        {
            return;
        }

        // « Tout sélectionner » et une plage prennent aussi les éléments masqués par la recherche.
        var selected = List.SelectedItems.OfType<StagedItemViewModel>().ToList();
        var hidden = selected.Where(i => !i.IsMatch).ToList();
        if (hidden.Count > 0 && hidden.Count < selected.Count)
        {
            hidden.ForEach(List.SelectedItems.Remove);
            return;
        }

        list.Select(selected);
        if (selected is [var single])
        {
            List.ScrollIntoView(single);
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
