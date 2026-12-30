using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services.Conversion;
using Ntlike.App.ViewModels.Conversion;
using Ntlike.Gui.Dialogs;
using Ntlike.Gui.Views.Conversion;

namespace Ntlike.Gui.Infrastructure;

/// <summary>Fenêtre « Convertir ».</summary>
public sealed class WpfConversionDialog(IServiceProvider services) : IConversionDialog
{
    public void Show(ConversionStart start)
    {
        ArgumentNullException.ThrowIfNull(start);
        var viewModel = services.GetRequiredService<ConversionViewModel>();
        var dialog = new ConversionDialog(viewModel);
        dialog.PlaceOver(Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow);
        dialog.Loaded += async (_, _) =>
        {
            await viewModel.LoadAsync(start);
            if (start.Change == EditionChange.Rename)
            {
                dialog.EditName();
            }
        };
        dialog.ShowDialog();
    }
}
