using System.Windows.Controls;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Linux.Units;

namespace Ntlike.Gui.Views.Linux;

public partial class LinuxServicesView : UserControl
{
    public LinuxServicesView()
    {
        InitializeComponent();
    }

    /// <summary>La sélection multiple d'un tableau ne se lie pas : elle est transmise à la page.</summary>
    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(sender, e.OriginalSource) && DataContext is LinuxServicesViewModel page)
        {
            page.Selection = Units.SelectedItems.OfType<LinuxUnitRow>().ToList();
        }
    }
}
