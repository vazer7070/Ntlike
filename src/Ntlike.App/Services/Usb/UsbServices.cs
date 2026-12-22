using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.App.ViewModels.Usb;
using Ntlike.Core.Media.Usb;

namespace Ntlike.App.Services.Usb;

/// <summary>Boîte « Clé USB », ouverte par les pages « Sortie », « Appliquer » et « Télécharger ».</summary>
public interface IUsbKeyDialog
{
    /// <summary>Affiche la boîte et attend sa fermeture ; une création en cours continue après elle.</summary>
    /// <param name="source">ISO ou dossier proposé, ou null.</param>
    /// <param name="name">Nom de l'image, dont l'étiquette est tirée ; null = étiquette de l'ISO du preset.</param>
    void Show(string? source, string? name = null);
}

/// <summary>Aucune boîte (hôte sans interface).</summary>
public sealed class NoUsbKeyDialog : IUsbKeyDialog
{
    public void Show(string? source, string? name = null)
    {
    }
}

/// <summary>Services de la clé USB ; l'interface WPF fournit <see cref="IUsbKeyDialog"/>.</summary>
[AppServiceModule]
public static class UsbServices
{
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IUsbDiskReader, UsbDiskReader>();
        services.TryAddSingleton<IUsbKeyDialog, NoUsbKeyDialog>();
        services.TryAddTransient<UsbKeyViewModel>();
    }
}
