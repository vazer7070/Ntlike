using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services.Usb;
using Ntlike.App.ViewModels.Usb;
using Ntlike.Gui.Dialogs;
using Ntlike.Gui.Views.Usb;

namespace Ntlike.Gui.Infrastructure;

/// <summary>Boîte « Clé USB ».</summary>
public sealed class WpfUsbKeyDialog(IServiceProvider services) : IUsbKeyDialog
{
    public void Show(string? source, string? name = null)
    {
        var viewModel = services.GetRequiredService<UsbKeyViewModel>();
        var dialog = new UsbKeyDialog(viewModel);
        dialog.PlaceOver(Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow);
        dialog.Loaded += async (_, _) => await viewModel.LoadAsync(source, name);
        dialog.ShowDialog();
    }
}
