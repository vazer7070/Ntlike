using System.Windows.Controls;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Shared;

namespace Ntlike.Gui.Views.Linux;

public partial class LinuxSubscriptionItemsView : UserControl
{
    public LinuxSubscriptionItemsView()
    {
        InitializeComponent();
    }

    /// <summary>La liste des modèles sert de menu : elle revient à son titre après chaque choix.</summary>
    private void OnKnownSelected(object sender, SelectionChangedEventArgs e)
    {
        e.Handled = true;
        if (sender is ComboBox { SelectedItem: Choice<string> known } box)
        {
            box.SelectedIndex = -1;
            (DataContext as LinuxSubscriptionItemsViewModel)?.Editor.AddRange([known.Value]);
        }
    }
}
