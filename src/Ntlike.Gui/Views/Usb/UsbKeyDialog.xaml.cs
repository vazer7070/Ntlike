using System.Windows;
using Ntlike.App.ViewModels.Usb;

namespace Ntlike.Gui.Views.Usb;

/// <summary>Création d'une clé USB ; la fermer ne l'interrompt pas.</summary>
public partial class UsbKeyDialog : Window
{
    public UsbKeyDialog(UsbKeyViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
        Closed += (_, _) => viewModel.Close();
    }
}
