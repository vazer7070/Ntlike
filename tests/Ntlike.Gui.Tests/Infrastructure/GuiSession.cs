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
using Ntlike.Core.Presets;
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

    /// <summary>Rang de l'onglet affiché ; 0 sans onglets.</summary>
    public int Tab { get; init; }
}

/// <summary>
/// Fenêtre principale réelle de NTLike, branchée sur des doublures (DISM, fichiers, boîtes de dialogue, réglages).
/// Toutes les méthodes s'appellent sur le fil de l'interface (<see cref="WpfHost.Run(Action)"/>).
/// </summary>
internal sealed class GuiSession : IDisposable
{
    private const double MaximumHeight = 6000;

    /// <summary>Tailles et états déjà attendus jusqu'au bout.</summary>
    private static readonly HashSet<string> Waited = new(StringComparer.Ordinal);

    private readonly BindingErrorListener _listener;
    private readonly List<string> _exceptions = [];
    private readonly List<string> _logErrors = [];
    private readonly MainWindow _window;
    private readonly bool _staysBusy;

    /// <summary>Vue trouvée en dernier. Elle n'est pas retenue : une page quittée doit pouvoir quitter la mémoire.</summary>
    private readonly WeakReference<FrameworkElement?> _view = new(null);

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
            // Un scénario peut apporter le sien : le programme refuse deux fois la même sorte.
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

    /// <summary>Attend toujours le contenu tardif : captures d'écran demandées par quelqu'un.</summary>
    public static bool IsPatient { get; set; }

    /// <summary>Ce qu'un chargement peut durer.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(10);

    public TestHost Host { get; }

    public MainWindow Window => _window;

    /// <summary>
    /// Affiche une page puis parcourt ses états, un rapport par état : ouverture, chaque onglet, puis « details » (sections repliées
    /// ouvertes, listes déroulantes dépliées une fois, premier élément sélectionné dans les listes sans sélection).
    /// La fenêtre reste dans l'état décrit jusqu'à la demande du rapport suivant : c'est le moment de prendre une capture.
    /// </summary>
    /// <param name="audit">Faux : ni listes déroulantes dépliées ni attente d'un contenu tardif, pour un passage qui agit ensuite sur la page.</param>
    /// <param name="layout">Cherche aussi les textes et les contrôles coupés.</param>
    public IEnumerable<PageReport> Show(PageViewModel page, bool audit = true, bool layout = false)
    {
        ArgumentNullException.ThrowIfNull(page);
        Host.Main.SelectedPage = page;
        yield return Inspect(page, string.Empty);

        var tabs = Tabs(page);
        if (tabs is null)
        {
            if (OpenDetails(page, audit))
            {
                yield return Inspect(page, "details");
            }

            yield break;
        }

        var count = tabs.Items.Count;
        for (var i = 0; i < count; i++)
        {
            // Un geste fait entre deux rapports a pu ouvrir une autre page : la vue de celle-ci est alors une autre.
            tabs = Tabs(page) ?? tabs;
            if (tabs.ItemContainerGenerator.ContainerFromIndex(i) is not TabItem { IsVisible: true, IsEnabled: true })
            {
                continue;
            }

            var name = $"onglet{i + 1}";
            if (tabs.SelectedIndex != i)
            {
                tabs.SelectedIndex = i;
                yield return Inspect(page, name);
            }

            if (OpenDetails(page, audit))
            {
                yield return Inspect(page, name + "-details");
            }
        }

        PageReport Inspect(PageViewModel shown, string state) => this.Inspect(shown, state, audit, layout);
    }

    /// <summary>Attend la fin des chargements de la page puis relève les erreurs survenues depuis le rapport précédent.</summary>
    private PageReport Inspect(PageViewModel page, string state, bool audit, bool layout)
    {
        WpfHost.Pump(TimeSpan.FromMilliseconds(20));
        WpfHost.PumpWhile(() => page.IsBusy || Host.Main.Busy.IsBusy, Patience);

        // Un aperçu s'écrit un peu après la dernière frappe, sans que la page se dise occupée : chaque état l'attend une fois. Sur 875 états
        // comparés, l'écran ne changeait plus que dans trois.
        var isNew = audit && (IsPatient || Waited.Add($"{_window.Width} {page.GetType().Name} {state}"));
        WpfHost.Pump(TimeSpan.FromMilliseconds(isNew ? 120 : 10));
        var errors = new List<string>();
        if (!_staysBusy && !WpfHost.PumpWhile(() => page.IsBusy || Host.Main.Busy.IsBusy, Patience))
        {
            errors.Add($"la page est toujours occupée après {Patience.TotalSeconds:0.#} s");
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

        errors.AddRange(TakeProblems());
        return new PageReport(ShortName(page), state, errors, layout ? LayoutAudit.Inspect((FrameworkElement)_window.Content) : [])
        {
            Tab = view is null ? 0 : Math.Max(0, LayoutAudit.VisibleElements(view).OfType<TabControl>().FirstOrDefault()?.SelectedIndex ?? 0),
        };
    }

    /// <summary>Exceptions, erreurs de liaison et erreurs montrées ou notées depuis le dernier appel.</summary>
    public IReadOnlyList<string> TakeProblems()
    {
        List<string> problems =
        [
            .. TakeExceptions(),
            .. _listener.TakeErrors(),
            .. _logErrors,
            .. Host.Dialogs.Messages.Where(m => m.Kind == "error").Select(m => $"message d'erreur : {m.Title} — {m.Message}"),
        ];
        _logErrors.Clear();
        Host.Dialogs.Messages.Clear();
        return problems;
    }

    /// <summary>Affiche une page dans l'un de ses états, sans rien relever : onglet du premier <see cref="TabControl"/>, sections ouvertes, listes sélectionnées.</summary>
    /// <returns>Faux si la page n'a pas cet onglet.</returns>
    public bool GoTo(PageViewModel page, int tab)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (Host.Main.SelectedPage != page)
        {
            Host.Main.SelectedPage = page;
            WpfHost.Pump(TimeSpan.FromMilliseconds(20));
        }

        Wait(page);
        var tabs = Tabs(page);
        if (tabs is null ? tab > 0 : tab >= tabs.Items.Count || tabs.ItemContainerGenerator.ContainerFromIndex(tab) is not TabItem { IsVisible: true, IsEnabled: true })
        {
            return false;
        }

        if (tabs is not null && tabs.SelectedIndex != tab)
        {
            tabs.SelectedIndex = tab;
            WpfHost.Pump(TimeSpan.FromMilliseconds(20));
            Wait(page);
        }

        OpenDetails(page, dropDowns: false);
        return true;
    }

    /// <summary>Nombre d'onglets du premier <see cref="TabControl"/> de la page affichée ; 1 sans onglets.</summary>
    public int TabCount(PageViewModel page) =>
        Tabs(page)?.Items.Count ?? 1;

    /// <summary>Rouvre la page et l'onglet qu'un geste a quittés.</summary>
    public void Return(PageViewModel page, int tab)
    {
        if (Host.Main.SelectedPage != page || (Tabs(page)?.SelectedIndex ?? tab) != tab)
        {
            WindowWalk.Trace($"    page quittée pour {(Host.Main.SelectedPage is { } other ? ShortName(other) : "rien")} {Tabs(page)?.SelectedIndex}");
            GoTo(page, tab);
        }
    }

    private TabControl? Tabs(PageViewModel page) => FindView(page) is { } view ? LayoutAudit.VisibleElements(view).OfType<TabControl>().FirstOrDefault() : null;

    /// <summary>Attend la fin du travail de la page ; faux si elle est encore occupée après 10 s.</summary>
    public bool Wait(PageViewModel page, Func<bool>? also = null) =>
        _staysBusy || WpfHost.PumpWhile(() => page.IsBusy || Host.Main.Busy.IsBusy || also?.Invoke() == true, TimeSpan.FromSeconds(10));

    /// <summary>Le preset, tel qu'il serait enregistré.</summary>
    public string Json() => PresetSerializer.Save(Host.Session.Preset);

    /// <summary>Annule comme l'utilisateur, jusqu'à retrouver ce preset.</summary>
    public void Undo(string preset)
    {
        for (var i = 0; i < 5 && Json() != preset && Host.Main.Undo.UndoCommand.CanExecute(null); i++)
        {
            Host.Main.Undo.UndoCommand.Execute(null);
            WpfHost.Pump(TimeSpan.FromMilliseconds(10));
        }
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

        WpfHost.Pump(TimeSpan.FromMilliseconds(changed ? 15 : 0));
        foreach (var combo in LayoutAudit.VisibleElements(view).OfType<ComboBox>().Where(c => dropDowns && c.IsEnabled && c.HasItems).ToList())
        {
            combo.IsDropDownOpen = true;
            WpfHost.Pump(TimeSpan.FromMilliseconds(1));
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

    public FrameworkElement? FindView(PageViewModel page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (_view.TryGetTarget(out var last) && last.IsVisible && last.DataContext == page)
        {
            return last;
        }

        var type = ViewLocator.FindViewType(page.GetType());
        var view = type is null ? null : LayoutAudit.VisibleElements(_window).FirstOrDefault(type.IsInstanceOfType);
        _view.SetTarget(view);
        return view;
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
