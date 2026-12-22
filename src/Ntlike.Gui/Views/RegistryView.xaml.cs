using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Registry;

namespace Ntlike.Gui.Views;

public partial class RegistryView : UserControl
{
    public RegistryView()
    {
        InitializeComponent();
    }

    /// <summary>En quittant le champ, la clé saisie ou collée prend sa forme courte (HKLM\…).</summary>
    private void OnKeyLostFocus(object sender, RoutedEventArgs e) =>
        ((sender as FrameworkElement)?.DataContext as RegistryOperationViewModel)?.NormalizeKey();

    /// <summary>Place le curseur dans la clé de l'opération ajoutée (la commande s'exécute après l'événement Click).</summary>
    private void OnAddOperationClick(object sender, RoutedEventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (Find<TextBox>(OperationEditor, "KeyBox") is { } box)
            {
                box.Focus();
                box.CaretIndex = box.Text.Length;
            }
        });

    /// <summary>La sélection d'un arbre ou de plusieurs lignes ne se lie pas : elle est transmise à l'explorateur.</summary>
    private void OnNodeSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (DataContext is RegistryViewModel page && e.NewValue is RegistryTreeNode node)
        {
            page.Browser.SelectedNode = node;
        }
    }

    private void OnValuesSelected(object sender, SelectionChangedEventArgs e)
    {
        e.Handled = true;
        if (DataContext is RegistryViewModel page)
        {
            page.Browser.Selection = Values.SelectedItems.OfType<RegistryValueRow>().ToList();
        }
    }

    private void OnValueDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is RegistryViewModel page && e.OriginalSource is FrameworkElement { DataContext: RegistryValueRow } && page.Browser.EditValueCommand.CanExecute(null))
        {
            page.Browser.EditValueCommand.Execute(null);
        }
    }

    private static T? Find<T>(DependencyObject parent, string name)
        where T : FrameworkElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T element && element.Name == name)
            {
                return element;
            }

            if (Find<T>(child, name) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
