using System.Windows;
using Ntlike.App.ViewModels.Integrate;

namespace Ntlike.Gui.Views.Integrate;

/// <summary>Choix d'un pack de pilotes ; elle se ferme quand il est fait.</summary>
public partial class DriverPackPickerDialog : Window
{
    public DriverPackPickerDialog(DriverPackPickerViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
        viewModel.Chosen += (_, _) => Close();
    }
}
