using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Presets;
using Ntlike.Gui.Dialogs;
using Ntlike.Gui.Views.Integrate;

namespace Ntlike.Gui.Infrastructure;

/// <summary>Boîte « Pack de pilotes ».</summary>
public sealed class WpfDriverPackPicker(IServiceProvider services) : IDriverPackPicker
{
    public Task<DriverPackReference?> PickAsync(DriverPackQuery? query, DriverPackReference? current = null)
    {
        var viewModel = services.GetRequiredService<DriverPackPickerViewModel>();
        var dialog = new DriverPackPickerDialog(viewModel);
        dialog.PlaceOver(Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow);
        dialog.Loaded += async (_, _) => await viewModel.LoadAsync(query, current);
        dialog.ShowDialog();
        viewModel.Search.Deactivate();
        return Task.FromResult(viewModel.Result);
    }
}
