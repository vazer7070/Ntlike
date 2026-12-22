using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;

namespace Ntlike.Gui.Tests.Infrastructure;

/// <summary>
/// Fil STA unique qui porte l'objet <see cref="Application"/> de WPF (un seul par processus) avec les thèmes de NTLike.
/// La classe <see cref="App"/> n'est pas instanciée : son démarrage construirait les services réels et ouvrirait la fenêtre.
/// </summary>
internal sealed class WpfHost
{
    private static readonly Lazy<WpfHost> Current = new(() => new WpfHost());

    private readonly Dispatcher _dispatcher;

    private WpfHost()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
                Ntlike.Gui.Infrastructure.FrenchBindings.Apply();
                var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                foreach (var theme in ThemeFiles())
                {
                    application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = theme });
                }
            }
            catch (Exception exception)
            {
                ready.SetException(exception);
                return;
            }

            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "WPF",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        _dispatcher = ready.Task.GetAwaiter().GetResult();
    }

    /// <summary>Exécute l'action sur le fil de l'interface ; ses exceptions sont propagées à l'appelant.</summary>
    public static void Run(Action action) => Current.Value._dispatcher.Invoke(action);

    /// <inheritdoc cref="Run(Action)"/>
    public static T Run<T>(Func<T> function) => Current.Value._dispatcher.Invoke(function);

    /// <summary>
    /// À appeler sur le fil de l'interface : traite les messages (liaisons, mise en page, continuations asynchrones) pendant
    /// <paramref name="duration"/>, puis jusqu'à ce qu'il ne reste que des tâches d'inactivité.
    /// </summary>
    public static void Pump(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = duration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    /// <summary>Traite les messages tant que <paramref name="busy"/> est vrai, au plus <paramref name="timeout"/>.</summary>
    /// <returns>Faux si le délai est dépassé.</returns>
    public static bool PumpWhile(Func<bool> busy, TimeSpan timeout)
    {
        var limit = DateTime.UtcNow + timeout;
        while (busy())
        {
            if (DateTime.UtcNow > limit)
            {
                return false;
            }

            Pump(TimeSpan.FromMilliseconds(30));
        }

        return true;
    }

    /// <summary>Dictionnaires de ressources fusionnés par <c>App.xaml</c> (incorporé à cet assembly).</summary>
    private static List<Uri> ThemeFiles()
    {
        using var stream = typeof(WpfHost).Assembly.GetManifestResourceStream("App.xaml")
            ?? throw new InvalidOperationException("App.xaml n'est pas incorporé à l'assembly de tests.");
        var themes = XDocument.Load(stream).Descendants()
            .Where(e => e.Name.LocalName == nameof(ResourceDictionary))
            .Select(e => (string?)e.Attribute("Source"))
            .OfType<string>()
            .Select(source => new Uri($"/{typeof(App).Assembly.GetName().Name};component/{source}", UriKind.Relative))
            .ToList();
        return themes.Count > 0 ? themes : throw new InvalidOperationException("App.xaml ne fusionne aucun thème.");
    }
}
