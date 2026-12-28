using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Ntlike.App.ViewModels.Linux.Packages;

namespace Ntlike.Gui.Views.Linux.Packages;

public partial class LinuxPackageSearchView : UserControl
{
    public LinuxPackageSearchView()
    {
        InitializeComponent();
    }

    /// <summary>À l'ouverture, la saisie commence aussitôt.</summary>
    private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            Dispatcher.BeginInvoke(
                DispatcherPriority.Input,
                () =>
                {
                    Query.Focus();
                    Query.SelectAll();
                });
        }
    }

    /// <summary>Un double clic sur une ligne l'ajoute ; sur sa case, il ne fait que la cocher.</summary>
    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is TextBlock { DataContext: LinuxAvailablePackageRow row } && DataContext is LinuxPackageSearchViewModel search)
        {
            search.AddRowCommand.Execute(row);
        }
    }

    /// <summary>La barre d'espace coche les lignes sélectionnées.</summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && sender is DataGrid { SelectedItems.Count: > 0 } grid)
        {
            var rows = grid.SelectedItems.OfType<LinuxAvailablePackageRow>().ToList();
            var isChecked = !rows.TrueForAll(r => r.IsChecked);
            rows.ForEach(r => r.IsChecked = isChecked);
            e.Handled = true;
        }
    }
}
