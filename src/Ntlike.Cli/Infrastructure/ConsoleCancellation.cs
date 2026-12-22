using System.Runtime.InteropServices;

namespace Ntlike.Cli;

/// <summary>
/// Annulation par Ctrl+C (ou arrêt demandé par le système) : la première demande annule le jeton, ce qui laisse
/// l'exécution démonter l'image et décharger les ruches ; la suivante interrompt le processus immédiatement.
/// </summary>
internal sealed class ConsoleCancellation : IDisposable
{
    private readonly CancellationTokenSource _source = new();
    private readonly Action<string> _notify;
    private readonly PosixSignalRegistration? _terminate;
    private int _requests;

    /// <param name="notify">Affiche un message (sortie d'erreur).</param>
    /// <param name="listen">Faux dans les tests : aucun abonnement aux signaux du processus.</param>
    public ConsoleCancellation(Action<string> notify, bool listen = true)
    {
        _notify = notify ?? throw new ArgumentNullException(nameof(notify));
        if (listen)
        {
            Console.CancelKeyPress += OnCancelKeyPress;
            _terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => context.Cancel = Request());
        }
    }

    public CancellationToken Token => _source.Token;

    /// <summary>Enregistre une demande d'arrêt.</summary>
    /// <returns>Vrai si l'arrêt immédiat du processus doit être évité (première demande).</returns>
    public bool Request()
    {
        if (Interlocked.Increment(ref _requests) > 1)
        {
            return false;
        }

        _notify("Annulation demandée : arrêt en cours et retour arrière… Nouvel appui sur Ctrl+C pour interrompre immédiatement (une image peut alors rester montée).");
        _source.Cancel();
        return true;
    }

    public void Dispose()
    {
        Console.CancelKeyPress -= OnCancelKeyPress;
        _terminate?.Dispose();
        _source.Dispose();
    }

    private void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs e) => e.Cancel = Request();
}
