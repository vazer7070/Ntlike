using System.Windows.Controls;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Linux.Tuning;

namespace Ntlike.Gui.Views.Linux;

public partial class LinuxSettingsView : UserControl
{
    public LinuxSettingsView()
    {
        InitializeComponent();
    }

    /// <summary>La sélection multiple d'un tableau ne se lie pas : elle est transmise à la page.</summary>
    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(sender, e.OriginalSource) && DataContext is LinuxSettingsViewModel page)
        {
            page.Selection = Settings.SelectedItems.OfType<LinuxSettingRow>().ToList();
        }
    }
}
