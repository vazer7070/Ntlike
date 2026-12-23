using System.Windows;
using System.Windows.Controls;
using Ntlike.App.ViewModels.Integrate;

namespace Ntlike.Gui.Views.Integrate;

public partial class DriverPackSearchView : UserControl
{
    public DriverPackSearchView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => ShowChecks();
    }

    /// <summary>Une colonne n'a pas de contexte de données : les cases sont montrées d'ici.</summary>
    private void ShowChecks() => CheckColumn.Visibility = DataContext is DriverPackSearchViewModel { IsMultiple: true } ? Visibility.Visible : Visibility.Collapsed;
}
