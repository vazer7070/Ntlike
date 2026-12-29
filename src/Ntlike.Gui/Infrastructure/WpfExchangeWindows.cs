using System.Windows;
using Ntlike.App.Services.Exchange;
using Ntlike.App.ViewModels.Exchange;
using Ntlike.Gui.Dialogs;
using Ntlike.Gui.Views.Exchange;

namespace Ntlike.Gui.Infrastructure;

/// <summary>Fenêtres d'import, de comparaison, de versions et de copie anonyme.</summary>
public sealed class WpfExchangeWindows : IExchangeWindows
{
    public bool Show(ExchangeWindowViewModel window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var dialog = new ExchangeWindow(window);
        dialog.PlaceOver(Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow);
        dialog.ShowDialog();
        return window.IsAccepted;
    }
}
