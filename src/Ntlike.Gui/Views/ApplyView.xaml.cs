using System.Windows.Controls;

namespace Ntlike.Gui.Views;

/// <summary>Appliquer : vérification, plan, export et exécution.</summary>
public partial class ApplyView : UserControl
{
    private bool _followOutput = true;

    public ApplyView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Suit la fin de la sortie, sauf si l'utilisateur est remonté pour lire : un défilement sans nouvelle ligne vient de lui.
    /// </summary>
    private void OnOutputScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is not ScrollViewer viewer)
        {
            return;
        }

        if (e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0)
        {
            _followOutput = viewer.VerticalOffset >= viewer.ScrollableHeight - 1;
        }
        else if (_followOutput)
        {
            viewer.ScrollToEnd();
        }
    }

    /// <summary>Garde visible l'étape en cours, puis l'étape en échec.</summary>
    private void OnRunStepSelected(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: { } step } list)
        {
            list.ScrollIntoView(step);
        }
    }

    private void OnPlanTextChanged(object sender, TextChangedEventArgs e) => (sender as TextBox)?.ScrollToHome();
}
