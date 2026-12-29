using System.Windows;
using System.Windows.Controls;
using Ntlike.App.ViewModels.Conversion;

namespace Ntlike.Gui.Views.Conversion;

/// <summary>Constructions à faire l'une après l'autre.</summary>
public partial class BuildQueueView : UserControl
{
    public BuildQueueView()
    {
        InitializeComponent();
    }

    // Le menu contextuel n'est pas dans l'arbre de la page : une liaison n'y trouverait pas la commande.
    private void OnToggleErrors(object sender, RoutedEventArgs e) =>
        (DataContext as BuildQueueViewModel)?.ToggleErrorsCommand.Execute((sender as FrameworkElement)?.DataContext);
}
