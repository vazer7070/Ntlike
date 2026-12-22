using System.Windows.Controls;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Registry;

namespace Ntlike.Gui.Views;

public partial class ServicesView : UserControl
{
    public ServicesView()
    {
        InitializeComponent();
    }

    /// <summary>La sélection multiple d'un tableau ne se lie pas : elle est transmise à la page.</summary>
    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(sender, e.OriginalSource) && DataContext is ServicesViewModel page)
        {
            page.Selection = Services.SelectedItems.OfType<ServiceRow>().ToList();
        }
    }
}
