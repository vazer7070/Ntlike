using System.Diagnostics;
using System.Windows.Threading;

namespace Ntlike.Gui.Tests.Journey;

/// <summary>Un moment où la fenêtre n'a pas répondu.</summary>
/// <param name="Where">Page et dernière action.</param>
/// <param name="Length">Attente d'une frappe pendant ce moment, sans les lectures de l'essai.</param>
/// <param name="Machine">Retard de l'ordinateur lui-même, mesuré sur un autre fil.</param>
internal sealed record Freeze(string Where, TimeSpan Length, TimeSpan Machine);

/// <summary>
/// Battement du fil de la fenêtre : toutes les 50 ms, un message de la priorité d'une frappe lui est envoyé ; le temps qu'il met à
/// arriver est ce que l'utilisateur attendrait. Durées mesurées par le compteur du processeur, jamais par l'heure.
/// </summary>
internal sealed class Heartbeat : IDisposable
{
    /// <summary>Attente que l'utilisateur sent.</summary>
    public static readonly TimeSpan Noticeable = TimeSpan.FromMilliseconds(250);

    /// <summary>Fenêtre figée : échec de l'essai sur une vraie image.</summary>
    public static readonly TimeSpan Frozen = TimeSpan.FromSeconds(2);

    /// <summary>Dans un essai ordinaire : d'autres travaux occupent l'ordinateur, seul un vrai blocage compte.</summary>
    public static readonly TimeSpan Stuck = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Period = TimeSpan.FromMilliseconds(50);

    private static readonly TimeSpan Turn = TimeSpan.FromMilliseconds(200);

    private readonly Dispatcher _dispatcher;
    private readonly Func<string> _where;
    private readonly Func<TimeSpan> _ownTime;
    private readonly Lock _gate = new();
    private readonly List<Freeze> _freezes = [];
    private readonly Thread _thread;
    private volatile bool _stopped;
    private int _beats;

    /// <param name="where">Page et action du moment.</param>
    /// <param name="ownTime">Temps pris au fil de la fenêtre par l'essai lui-même.</param>
    public Heartbeat(Dispatcher dispatcher, Func<string> where, Func<TimeSpan> ownTime)
    {
        _dispatcher = dispatcher;
        _where = where;
        _ownTime = ownTime;
        _thread = new Thread(Beat) { IsBackground = true, Name = "Battement", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public int Beats => _beats;

    /// <summary>Moments sans réponse depuis le dernier appel.</summary>
    public IReadOnlyList<Freeze> Take()
    {
        lock (_gate)
        {
            var freezes = _freezes.ToList();
            _freezes.Clear();
            return freezes;
        }
    }

    public void Dispose()
    {
        _stopped = true;
        _thread.Join(TimeSpan.FromSeconds(5));
    }

    private void Beat()
    {
        while (!_stopped)
        {
            var sleep = Stopwatch.StartNew();
            Thread.Sleep(Period);
            var late = sleep.Elapsed > Period ? sleep.Elapsed - Period : TimeSpan.Zero;
            var where = _where();
            var own = _ownTime();
            var clock = Stopwatch.StartNew();
            DispatcherOperation operation;
            try
            {
                operation = _dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Input);
                while (operation.Status != DispatcherOperationStatus.Completed)
                {
                    if (_stopped || operation.Status == DispatcherOperationStatus.Aborted || _dispatcher.HasShutdownStarted)
                    {
                        return;
                    }

                    // Ce que l'attente prend de plus que demandé est le retard de l'ordinateur, pas celui de la fenêtre.
                    var turn = Stopwatch.StartNew();
                    if (!operation.Task.Wait(Turn) && turn.Elapsed > Turn)
                    {
                        late += turn.Elapsed - Turn;
                    }
                }
            }
            catch (Exception exception) when (exception is AggregateException or TaskCanceledException)
            {
                return;
            }

            _beats++;
            var length = clock.Elapsed - (_ownTime() - own);
            if (length > Noticeable)
            {
                lock (_gate)
                {
                    _freezes.Add(new Freeze(where, length, late));
                }
            }
        }
    }
}
