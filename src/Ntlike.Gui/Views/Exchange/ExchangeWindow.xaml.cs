using System.Windows;
using Ntlike.App.ViewModels.Exchange;

namespace Ntlike.Gui.Views.Exchange;

/// <summary>Cadre des fenêtres d'import, de comparaison, de versions et de copie ; elle se ferme quand le choix est fait.</summary>
public partial class ExchangeWindow : Window
{
    public ExchangeWindow(ExchangeWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
        viewModel.CloseRequested += (_, _) => Close();
    }
}
