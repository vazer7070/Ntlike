using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Security;
using Ntlike.Gui.Infrastructure;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests.Infrastructure;

/// <summary>Résultat de l'affichage d'une page dans l'un de ses états.</summary>
/// <param name="Page">Nom de la page, sans le suffixe « ViewModel ».</param>
/// <param name="State">État affiché : vide à l'ouverture, sinon <c>onglet2</c>, <c>details</c>, <c>onglet2-details</c>…</param>
/// <param name="Errors">Vue absente, erreurs de liaison, exceptions, erreurs montrées à l'utilisateur : font échouer les tests.</param>
/// <param name="LayoutProblems">Textes ou contrôles coupés à la taille demandée.</param>
internal sealed record PageReport(string Page, string State, IReadOnlyList<string> Errors, IReadOnlyList<string> LayoutProblems)
{
    /// <summary>Nom de fichier de la capture, sans scénario ni taille.</summary>
    public string Name => State.Length == 0 ? Page : $"{Page}-{State}";
}

/// <summary>
/// Fenêtre principale réelle de NTLike, branchée sur des doublures (DISM, fichiers, boîtes de dialogue, réglages).
/// Toutes les méthodes s'appellent sur le fil de l'interface (<see cref="WpfHost.Run(Action)"/>).
/// </summary>
internal sealed class GuiSession : IDisposable
{
    private const double MaximumHeight = 6000;

    private readonly BindingErrorListener _listener;
    private readonly List<string> _exceptions = [];
    private readonly List<string> _logErrors = [];
    private readonly MainWindow _window;
    private readonly bool _staysBusy;

    public GuiSession(GuiScenario scenario, Size size)
    {
        _staysBusy = scenario.StaysBusy;
        _listener = BindingErrorListener.Attach();
        Application.Current.DispatcherUnhandledException += OnUnhandledException;

        var dism = SampleImage.CreateDism();
        Host = new TestHost(services =>
        {
            services.AddSingleton<ILinuxRootReader>(new FakeLinuxRootReader(_ => null));
            services.AddSingleton<IUiDispatcher, WpfDispatcher>();
            services.AddSingleton<IDismService>(dism);
            services.AddSingleton<IImageInventory>(SampleInventory.Create());
            services.AddSingleton<IFileSystem>(SampleImage.CreateFiles());
            services.AddSingleton<IHostEnvironment>(new HostEnvironment(() => true));
            services.AddSingleton<ILinuxRootReader>(new FakeLinuxRootReader(_ => LinuxRootSamples.System()));
            scenario.Services?.Invoke(services);

            // Comme sur un vrai Windows, les mots de passe peuvent être chiffrés : sans cela, leurs champs restent cachés.
            services.TryAddSingleton<ISecretProtector, FakeSecretProtector>();
        });
        Host.Main.Log.EntryAdded += (_, entry) =>
        {
            if (entry.Level == LogLevel.Error && !scenario.LogsErrors)
            {
                _logErrors.Add("journal : " + entry.Message);
            }
        };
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

    public MainWindow Window => _window;

    /// <summary>
    /// Affiche une page puis parcourt ses états, un rapport par état : ouverture, chaque onglet, puis « details » (sections repliées
    /// ouvertes, listes déroulantes dépliées une fois, premier élément sélectionné dans les listes sans sélection).
    /// La fenêtre reste dans l'état décrit jusqu'à la demande du rapport suivant : c'est le moment de prendre une capture.
    /// </summary>
    /// <param name="audit">Faux : ni mesure de la mise en page ni listes déroulantes dépliées, pour un parcours trois fois plus court.</param>
    public IEnumerable<PageReport> Show(PageViewModel page, bool audit = true)
    {
        ArgumentNullException.ThrowIfNull(page);
        Host.Main.SelectedPage = page;
        yield return Inspect(page, string.Empty, audit);

        var tabs = FindView(page) is { } view ? LayoutAudit.VisibleElements(view).OfType<TabControl>().FirstOrDefault() : null;
        if (tabs is null)
        {
            if (OpenDetails(page, audit))
            {
                yield return Inspect(page, "details", audit);
            }

            yield break;
        }

        for (var i = 0; i < tabs.Items.Count; i++)
        {
            if (tabs.ItemContainerGenerator.ContainerFromIndex(i) is not TabItem { IsVisible: true, IsEnabled: true })
            {
                continue;
            }

            var name = $"onglet{i + 1}";
            if (tabs.SelectedIndex != i)
            {
                tabs.SelectedIndex = i;
                yield return Inspect(page, name, audit);
            }

            if (OpenDetails(page, audit))
            {
                yield return Inspect(page, name + "-details", audit);
            }
        }
    }

    /// <summary>Attend la fin des chargements de la page puis relève les erreurs survenues depuis le rapport précédent.</summary>
    private PageReport Inspect(PageViewModel page, string state, bool audit)
    {
        WpfHost.Pump(TimeSpan.FromMilliseconds(audit ? 120 : 20));
        var errors = new List<string>();
        if (!_staysBusy && !WpfHost.PumpWhile(() => page.IsBusy || Host.Main.Busy.IsBusy, TimeSpan.FromSeconds(10)))
        {
            errors.Add("la page est toujours occupée après 10 s");
        }

        var view = FindView(page);
        if (view is null)
        {
            errors.Add($"vue introuvable : {ViewLocator.ViewTypeNameFor(page.GetType())}");
        }
        else if (!_staysBusy)
        {
            // Une partie de la page peut lire l'image de son côté : la ligne « BusyLine » le montre.
            WpfHost.PumpWhile(() => LayoutAudit.VisibleElements(view).OfType<ProgressBar>().Any(b => b is { IsIndeterminate: true, Height: 2 }), TimeSpan.FromSeconds(5));
        }

        errors.AddRange(TakeExceptions());
        errors.AddRange(_listener.TakeErrors());
        errors.AddRange(_logErrors);
        _logErrors.Clear();
        errors.AddRange(Host.Dialogs.Messages.Where(m => m.Kind == "error").Select(m => $"message d'erreur : {m.Title} — {m.Message}"));
        Host.Dialogs.Messages.Clear();
        return new PageReport(ShortName(page), state, errors, audit ? LayoutAudit.Inspect((FrameworkElement)_window.Content) : []);
    }

    /// <summary>Exceptions non gérées depuis le dernier appel.</summary>
    public IReadOnlyList<string> TakeExceptions()
    {
        var exceptions = _exceptions.ToList();
        _exceptions.Clear();
        return exceptions;
    }

    /// <summary>Ferme la fenêtre comme l'utilisateur ; faux si elle est encore ouverte après 5 s.</summary>
    public bool Close()
    {
        var closed = false;
        _window.Closed += (_, _) => closed = true;
        _window.Close();
        return WpfHost.PumpWhile(() => !closed && _exceptions.Count == 0, TimeSpan.FromSeconds(5)) && closed;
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

    /// <summary>Nom de la page sans le suffixe « ViewModel ».</summary>
    public static string ShortName(PageViewModel page)
    {
        const string suffix = "ViewModel";
        var name = page.GetType().Name;
        return name.EndsWith(suffix, StringComparison.Ordinal) ? name[..^suffix.Length] : name;
    }

    /// <summary>Révèle ce qui n'est créé qu'à la demande ; renvoie faux si l'affichage n'a pas changé.</summary>
    private bool OpenDetails(PageViewModel page, bool dropDowns)
    {
        if (FindView(page) is not { } view)
        {
            return false;
        }

        var changed = false;
        foreach (var expander in LayoutAudit.VisibleElements(view).OfType<Expander>().Where(e => !e.IsExpanded).ToList())
        {
            expander.IsExpanded = true;
            changed = true;
        }

        WpfHost.Pump(TimeSpan.FromMilliseconds(30));
        foreach (var combo in LayoutAudit.VisibleElements(view).OfType<ComboBox>().Where(c => dropDowns && c.IsEnabled && c.HasItems).ToList())
        {
            combo.IsDropDownOpen = true;
            WpfHost.Pump(TimeSpan.FromMilliseconds(30));
            combo.IsDropDownOpen = false;
        }

        foreach (var list in LayoutAudit.VisibleElements(view).OfType<Selector>().ToList())
        {
            if (list is ListBox or DataGrid && list is { SelectedIndex: < 0, HasItems: true, IsEnabled: true })
            {
                list.SelectedIndex = 0;
                changed = true;
            }
        }

        return changed;
    }

    private FrameworkElement? FindView(PageViewModel page)
    {
        var type = ViewLocator.FindViewType(page.GetType());
        return type is null ? null : LayoutAudit.VisibleElements(_window).FirstOrDefault(type.IsInstanceOfType);
    }

    /// <summary>Hauteur masquée du premier défilement vertical de la page affichée (les listes, qui défilent par ligne, sont ignorées).</summary>
    private double HiddenHeight()
    {
        var view = Host.Main.SelectedPage is { } page ? FindView(page) : null;
        return view is null
            ? 0
            : LayoutAudit.VisibleElements(view).OfType<ScrollViewer>()
                .Where(s => s is { CanContentScroll: false, VerticalScrollBarVisibility: not ScrollBarVisibility.Disabled })
                .Select(s => s.ScrollableHeight)
                .FirstOrDefault();
    }

    private void OnUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        _exceptions.Add("exception : " + e.Exception);
        e.Handled = true;
    }
}
