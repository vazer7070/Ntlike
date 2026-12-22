using System.Windows.Controls;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Registry;

namespace Ntlike.Gui.Views;

public partial class TweaksView : UserControl
{
    public TweaksView()
    {
        InitializeComponent();
    }

    /// <summary>La sélection multiple d'un tableau ne se lie pas : elle est transmise à la page.</summary>
    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(sender, e.OriginalSource) && DataContext is TweaksViewModel page)
        {
            page.Selection = Tweaks.SelectedItems.OfType<TweakRow>().ToList();
        }
    }
}
