using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Ntlike.App.ViewModels.Integrate;

namespace Ntlike.Gui.Infrastructure;

/// <summary>
/// Grille d'une <see cref="ContentListViewModel"/> (<c>infra:ContentGrid.List="{Binding List}"</c>) : lui donne la sélection, garde
/// une sélection multiple quand on clique sur la case d'une de ses lignes, et ne trie pas une liste groupée.
/// </summary>
public static class ContentGrid
{
    public static readonly DependencyProperty ListProperty = DependencyProperty.RegisterAttached(
        "List", typeof(ContentListViewModel), typeof(ContentGrid), new PropertyMetadata(null, OnListChanged));

    public static ContentListViewModel? GetList(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (ContentListViewModel?)element.GetValue(ListProperty);
    }

    public static void SetList(DependencyObject element, ContentListViewModel? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(ListProperty, value);
    }

    private static void OnListChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not DataGrid grid)
        {
            return;
        }

        grid.SelectionChanged -= OnSelectionChanged;
        grid.PreviewMouseLeftButtonDown -= OnMouseDown;
        if (e.NewValue is not ContentListViewModel list)
        {
            return;
        }

        grid.SelectionChanged += OnSelectionChanged;
        grid.PreviewMouseLeftButtonDown += OnMouseDown;
        ApplyGrouping(grid, list);

        // Référence faible : la liste survit à la vue.
        PropertyChangedEventManager.AddHandler(list, (_, _) => ApplyGrouping(grid, list), nameof(ContentListViewModel.IsGrouped));
    }

    private static void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Les listes déroulantes d'une ligne lèvent le même événement.
        if (sender is DataGrid grid && ReferenceEquals(e.OriginalSource, grid) && GetList(grid) is { } list)
        {
            list.Selection = grid.SelectedItems.OfType<ContentRow>().ToList();
        }
    }

    /// <summary>Un tri séparerait les lignes de leur groupe.</summary>
    private static void ApplyGrouping(DataGrid grid, ContentListViewModel list)
    {
        grid.CanUserSortColumns = !list.IsGrouped;
        if (!list.IsGrouped)
        {
            return;
        }

        grid.Items.SortDescriptions.Clear();
        foreach (var column in grid.Columns)
        {
            column.SortDirection = null;
        }
    }

    private static void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGrid { SelectedItems.Count: > 1 } && Keyboard.Modifiers == ModifierKeys.None
            && Find<CheckBox>(e.OriginalSource as DependencyObject) is { IsEnabled: true } box
            && Find<DataGridRow>(box) is { IsSelected: true })
        {
            box.SetCurrentValue(ToggleButton.IsCheckedProperty, box.IsChecked != true);
            e.Handled = true;
        }
    }

    private static T? Find<T>(DependencyObject? element)
        where T : DependencyObject
    {
        while (element is not null and not T)
        {
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }

        return element as T;
    }
}

/// <summary>Fichiers et dossiers déposés depuis l'Explorateur.</summary>
internal static class FileDrop
{
    /// <summary>À appeler pendant le survol : curseur « copier » pour des fichiers, « interdit » sinon.</summary>
    public static void Accept(DragEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>Chemins déposés.</summary>
    public static IReadOnlyList<string> Take(DragEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        e.Handled = true;
        return e.Data.GetData(DataFormats.FileDrop) as string[] ?? [];
    }
}
