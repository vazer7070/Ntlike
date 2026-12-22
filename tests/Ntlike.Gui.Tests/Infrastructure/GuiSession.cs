using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Gui.Infrastructure;

namespace Ntlike.Gui.Tests.Infrastructure;

/// <summary>Résultat de l'affichage d'une page.</summary>
/// <param name="Errors">Vue absente, erreurs de liaison, exceptions, erreurs montrées à l'utilisateur : font échouer les tests.</param>
/// <param name="LayoutProblems">Textes ou contrôles coupés à la taille demandée.</param>
internal sealed record PageReport(string Page, IReadOnlyList<string> Errors, IReadOnlyList<string> LayoutProblems);

/// <summary>
/// Fenêtre principale réelle de NTLike, branchée sur des doublures (DISM, fichiers, boîtes de dialogue, réglages).
/// Toutes les méthodes s'appellent sur le fil de l'interface (<see cref="WpfHost.Run(Action)"/>).
/// </summary>
internal sealed class GuiSession : IDisposable
{
    private const double MaximumHeight = 6000;

    private readonly BindingErrorListener _listener;
    private readonly List<string> _exceptions = [];
    private readonly MainWindow _window;

    public GuiSession(GuiScenario scenario, Size size)
    {
        _listener = BindingErrorListener.Attach();
        Application.Current.DispatcherUnhandledException += OnUnhandledException;

        var dism = SampleImage.CreateDism();
        Host = new TestHost(services =>
        {
            services.AddSingleton<IUiDispatcher, WpfDispatcher>();
            services.AddSingleton<IDismService>(dism);
            services.AddSingleton<IFileSystem>(SampleImage.CreateFiles());
            services.AddSingleton<IHostEnvironment>(new HostEnvironment(() => true));
        });
        scenario.Prepare(Host, dism);

        _window = new MainWindow(Host.Get<AppLifetime>())
        {
            DataContext = Host.Main,
            WindowStartupLocation = WindowStartupLocation.Manual,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            Left = 0,
            Top = 0,
            MinWidth = 0,
            MinHeight = 0,
            Width = size.Width,
            Height = size.Height,
        };
        _window.Show();
        _ = Host.Main.InitializeAsync();
        WpfHost.Pump(TimeSpan.FromMilliseconds(150));
    }

    public TestHost Host { get; }

    /// <summary>Affiche une page, attend la fin de ses chargements et relève les erreurs.</summary>
    public PageReport Show(PageViewModel page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var name = page.GetType().Name;
        Host.Main.SelectedPage = page;
        WpfHost.Pump(TimeSpan.FromMilliseconds(120));

        var errors = new List<string>();
        if (!WpfHost.PumpWhile(() => page.IsBusy || Host.Main.Busy.IsBusy, TimeSpan.FromSeconds(10)))
        {
            errors.Add("la page est toujours occupée après 10 s");
        }

        var view = FindView(page);
        if (view is null)
        {
            errors.Add($"vue introuvable : {ViewLocator.ViewTypeNameFor(page.GetType())}");
        }

        errors.AddRange(_exceptions);
        _exceptions.Clear();
        errors.AddRange(_listener.TakeErrors());
        errors.AddRange(Host.Main.Log.Entries.Where(e => e.Level == LogLevel.Error).Select(e => "journal : " + e.Message));
        Host.Main.Log.Clear();
        errors.AddRange(Host.Dialogs.Messages.Where(m => m.Kind == "error").Select(m => $"message d'erreur : {m.Title} — {m.Message}"));
        Host.Dialogs.Messages.Clear();
        return new PageReport(name, errors, LayoutAudit.Inspect((FrameworkElement)_window.Content));
    }

    /// <summary>Enregistre la fenêtre en PNG.</summary>
    /// <param name="wholePage">Agrandit la fenêtre pour montrer toute la page au lieu de sa partie visible.</param>
    /// <returns>Faux si <paramref name="wholePage"/> est demandé pour une page qui tient déjà dans la fenêtre (rien n'est écrit).</returns>
    public bool Capture(string path, bool wholePage = false)
    {
        var height = _window.Height;
        if (wholePage)
        {
            var hidden = HiddenHeight();
            if (hidden < 1)
            {
                return false;
            }

            _window.Height = Math.Min(height + hidden + 1, MaximumHeight);
            WpfHost.Pump(TimeSpan.FromMilliseconds(120));
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(_window.ActualWidth), (int)Math.Ceiling(_window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(_window);
            var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
            using var stream = File.Create(path);
            encoder.Save(stream);
            return true;
        }
        finally
        {
            if (wholePage)
            {
                _window.Height = height;
                WpfHost.Pump(TimeSpan.FromMilliseconds(50));
            }
        }
    }

    public void Dispose()
    {
        // Sans contexte de données, la fenêtre se ferme sans demande de confirmation ni nettoyage.
        _window.DataContext = null;
        _window.Close();
        WpfHost.Pump(TimeSpan.FromMilliseconds(50));
        Application.Current.DispatcherUnhandledException -= OnUnhandledException;
        _listener.Dispose();
        Host.Dispose();
    }

    private FrameworkElement? FindView(PageViewModel page)
    {
        var type = ViewLocator.FindViewType(page.GetType());
        return type is null ? null : LayoutAudit.VisibleElements(_window).FirstOrDefault(type.IsInstanceOfType);
    }

    /// <summary>Hauteur masquée du premier défilement vertical de la page affichée.</summary>
    private double HiddenHeight()
    {
        var view = Host.Main.SelectedPage is { } page ? FindView(page) : null;
        return view is null
            ? 0
            : LayoutAudit.VisibleElements(view).OfType<ScrollViewer>()
                .Where(s => s.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled)
                .Select(s => s.ScrollableHeight)
                .FirstOrDefault();
    }

    private void OnUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        _exceptions.Add("exception : " + e.Exception);
        e.Handled = true;
    }
}
