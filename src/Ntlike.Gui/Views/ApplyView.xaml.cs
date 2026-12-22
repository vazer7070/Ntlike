using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Ntlike.Gui.Views;

/// <summary>Appliquer : vérification, plan, export, exécution et historique.</summary>
public partial class ApplyView : UserControl
{
    private bool _followOutput = true;

    public ApplyView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Suit la fin de la sortie, sauf si l'utilisateur est remonté pour lire ; revenir à la fin reprend le suivi.
    /// </summary>
    private void OnOutputScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is not ScrollViewer viewer)
        {
            return;
        }

        if (viewer.VerticalOffset >= viewer.ScrollableHeight - 1)
        {
            _followOutput = true;
        }
        else if (e.VerticalChange < 0 && e.ExtentHeightChange >= 0 && e.ViewportHeightChange == 0 && e.ViewportWidthChange == 0)
        {
            _followOutput = false;
        }
        else if (_followOutput)
        {
            // De nouveau si besoin : les lignes n'ont pas toutes la même hauteur, le premier défilement peut s'arrêter avant la fin.
            viewer.ScrollToEnd();
        }
    }

    /// <summary>La sortie s'ouvre à sa fin, une fois ses lignes mesurées.</summary>
    private void OnOutputVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is ListBox { IsVisible: true } list)
        {
            _followOutput = true;
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (list.Items.Count > 0)
                {
                    list.ScrollIntoView(list.Items[^1]);
                }
            });
        }
    }

    /// <summary>Garde visible l'étape en cours, puis l'étape en échec.</summary>
    private void OnRunStepSelected(object sender, SelectionChangedEventArgs e) => ShowSelectedStep(sender);

    /// <summary>L'onglet est affiché après le début de l'exécution : l'étape en cours est peut-être plus bas.</summary>
    private void OnRunStepsLoaded(object sender, RoutedEventArgs e) => ShowSelectedStep(sender);

    private static void ShowSelectedStep(object sender)
    {
        if (sender is ListBox { SelectedItem: { } step } list)
        {
            list.ScrollIntoView(step);
        }
    }

    private void OnPlanTextChanged(object sender, TextChangedEventArgs e) => (sender as TextBox)?.ScrollToHome();
}
