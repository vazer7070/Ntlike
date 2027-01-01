using Ntlike.Core.Linux.Hosts.Wsl;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App;
using Ntlike.App.Services;
using Ntlike.App.Services.Conversion;
using Ntlike.App.Services.History;
using Ntlike.App.Services.Exchange;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Source;
using Ntlike.App.Services.Usb;
using Ntlike.App.ViewModels;
using Ntlike.Core.Dism;
using Ntlike.Core.Import;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Gui.Infrastructure;
using Ntlike.Platform.Windows;
using Ntlike.Platform.Windows.Mounts;
using Ntlike.Platform.Windows.Registry;
using Ntlike.Platform.Windows.Wsl;

namespace Ntlike.Gui;

public partial class App : Application
{
    private readonly Action<IServiceCollection>? _replace;
    private readonly IReadOnlyList<string>? _files;

    public App()
    {
    }

    /// <summary>Programme complet pour un essai, avec ses propres dossiers et des réponses prévues aux boîtes de dialogue.</summary>
    /// <param name="replace">Remplace des services.</param>
    /// <param name="files">Fichiers ouverts au démarrage, au lieu de ceux de la ligne de commande.</param>
    internal App(Action<IServiceCollection> replace, IReadOnlyList<string> files)
    {
        _replace = replace;
        _files = files;
    }

    public static IServiceProvider Services { get; private set; } = null!;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        FrenchBindings.Apply();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        MainViewModel viewModel;
        try
        {
            viewModel = ShowMainWindow();
        }
        catch (Exception exception)
        {
            // Sans fenêtre principale, le processus resterait ouvert et invisible.
            MessageBox.Show($"NTLike n'a pas pu démarrer :\n\n{exception.Message}", "NTLike", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        // « Ouvrir avec NTLike » ou relance en administrateur : le preset ou l'image passé en argument est ouvert d'abord.
        viewModel.OpenStartupFile(_files ?? e.Args);
        await viewModel.InitializeAsync();
    }

    private MainViewModel ShowMainWindow()
    {
        Services = CreateServices(_replace);
        var viewModel = Services.GetRequiredService<MainViewModel>();
        var window = new MainWindow(Services.GetRequiredService<AppLifetime>()) { DataContext = viewModel };
        MainWindow = window;
        window.Show();
        Services.GetRequiredService<AssistantLinkService>().Start();
        return viewModel;
    }

    /// <summary>Services de l'application.</summary>
    /// <param name="replace">Services qui remplacent les précédents, pour un essai.</param>
    internal static ServiceProvider CreateServices(Action<IServiceCollection>? replace = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IUiDispatcher, WpfDispatcher>();
        services.AddSingleton<IDialogService, WpfDialogService>();
        services.AddSingleton<IClipboardService, WpfClipboardService>();
        services.AddSingleton(provider => WindowsToolStatusProvider.CreateLocator(() => provider.GetRequiredService<AppSettings>().AdkRoot));
        services.AddSingleton<IToolLocator>(provider => provider.GetRequiredService<WindowsToolLocator>());
        services.AddSingleton<IToolStatusProvider, WindowsToolStatusProvider>();
        services.AddSingleton<IPresetDialogs, WpfPresetDialogs>();
        services.AddSingleton<IUsbKeyDialog, WpfUsbKeyDialog>();
        services.AddSingleton<IConversionDialog, WpfConversionDialog>();
        services.AddSingleton<IDriverPackPicker, WpfDriverPackPicker>();
        services.AddSingleton<IExchangeWindows, WpfExchangeWindows>();
        services.AddSingleton<ComputerRegistryRead>(_ => LiveRegistryReader.ReadAsync);
        services.AddSingleton<ISecretProtector, DpapiSecretProtector>();
        services.AddSingleton<IRegistryEditor, NativeRegistryEditor>();
        services.AddSingleton<IMountHolders, WindowsMountHolders>();
        services.AddSingleton<IWslMachine, WindowsWslMachine>();
        services.AddSingleton<IHostEnvironment>(_ => new HostEnvironment(Elevation.IsElevated));
        services.AddNtlikeApp();
        replace?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            $"Une erreur inattendue s'est produite :\n\n{e.Exception.Message}",
            "NTLike",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }
}
