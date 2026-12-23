using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Ntlike.App.ViewModels.Linux.Look;

namespace Ntlike.Gui.Views.Linux.Look;

public partial class LinuxDconfCatalogView : UserControl
{
    public LinuxDconfCatalogView()
    {
        InitializeComponent();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is LinuxDconfCatalogViewModel catalog)
        {
            catalog.Selection = Keys.SelectedItems.OfType<LinuxDconfRow>().ToList();
        }
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Un double clic sur l'en-tête trie seulement.
        if (e.OriginalSource is FrameworkElement { DataContext: LinuxDconfRow } && DataContext is LinuxDconfCatalogViewModel catalog && catalog.AddCommand.CanExecute(null))
        {
            catalog.AddCommand.Execute(null);
        }
    }
}
