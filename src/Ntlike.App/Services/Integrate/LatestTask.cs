namespace Ntlike.App.Services.Integrate;

/// <summary>
/// Traitement relancé à chaque modification d'une page (analyse des fichiers, aperçu…) : une nouvelle demande annule la
/// précédente. À utiliser depuis le fil de l'interface.
/// </summary>
/// <remarks>
/// Les sources d'annulation ne sont pas libérées (elles n'ont ni minuterie ni descripteur) : sans fil d'interface, un traitement
/// peut finir sur un autre fil pendant l'appel de <see cref="Cancel"/>, qui lèverait alors <see cref="ObjectDisposedException"/>.
/// </remarks>
internal sealed class LatestTask
{
    private CancellationTokenSource? _current;

    /// <summary>Fin du dernier traitement demandé (jamais en erreur : le traitement gère ses exceptions).</summary>
    public Task Completion { get; private set; } = Task.CompletedTask;

    /// <summary>Annule le traitement en cours et démarre le suivant.</summary>
    public Task Start(Func<CancellationToken, Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        Cancel();
        var source = new CancellationTokenSource();
        _current = source;
        Completion = RunAsync(work, source);
        return Completion;
    }

    public void Cancel()
    {
        _current?.Cancel();
        _current = null;
    }

    private async Task RunAsync(Func<CancellationToken, Task> work, CancellationTokenSource source)
    {
        try
        {
            await work(source.Token);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        {
            // Remplacé par une demande plus récente.
        }
        finally
        {
            if (ReferenceEquals(_current, source))
            {
                _current = null;
            }
        }
    }
}
