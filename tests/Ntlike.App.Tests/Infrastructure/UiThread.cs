using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Ntlike.App.Services;

namespace Ntlike.App.Tests.ViewModels.Integrate;

/// <summary>
/// Exécute un test comme le ferait le fil de l'interface : les suites des opérations asynchrones y reviennent une par une, dans
/// l'ordre (sans contexte, elles s'exécuteraient en parallèle du test).
/// </summary>
internal static class UiThread
{
    private static readonly AsyncLocal<QueueContext?> Running = new();

    /// <summary>
    /// Répartiteur du test en cours, avec les règles de celui de WPF : immédiat depuis le fil du test, posté depuis un autre. Sans lui,
    /// la fin d'un travail d'arrière-plan modifierait la page depuis son propre fil, en même temps que le test.
    /// </summary>
    public static IUiDispatcher Dispatcher { get; } = new ContextDispatcher();

    public static void Run(Func<Task> test)
    {
        var previous = SynchronizationContext.Current;
        using var context = new QueueContext();
        SynchronizationContext.SetSynchronizationContext(context);
        Running.Value = context;
        try
        {
            var task = test();
            task.ContinueWith(_ => context.Complete(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            context.Pump();
            if (task.Exception is { } failure)
            {
                ExceptionDispatchInfo.Capture(failure.InnerException ?? failure).Throw();
            }

            Assert.True(task.IsCompletedSuccessfully);
        }
        finally
        {
            Running.Value = null;
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private sealed class ContextDispatcher : IUiDispatcher
    {
        /// <summary>File du test, s'il faut y passer : null sur le fil du test, et hors de <see cref="Run"/>.</summary>
        private static QueueContext? Elsewhere => Running.Value is { } context && !ReferenceEquals(SynchronizationContext.Current, context) ? context : null;

        public bool CheckAccess() => Elsewhere is null;

        public void Post(Action action)
        {
            if (Elsewhere is { } context)
            {
                context.Post(static state => ((Action)state!)(), action);
            }
            else
            {
                action();
            }
        }

        public Task InvokeAsync(Action action)
        {
            if (Elsewhere is not { } context)
            {
                action();
                return Task.CompletedTask;
            }

            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            context.Post(
                _ =>
                {
                    try
                    {
                        action();
                        done.SetResult();
                    }
                    catch (Exception ex)
                    {
                        done.SetException(ex);
                    }
                },
                null);
            return done.Task;
        }
    }

    private sealed class QueueContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            try
            {
                _queue.Add((d, state));
            }
            catch (InvalidOperationException)
            {
                // Suite d'une analyse abandonnée, arrivée après la fin du test.
            }
        }

        public void Complete() => _queue.CompleteAdding();

        public void Pump()
        {
            foreach (var (callback, state) in _queue.GetConsumingEnumerable())
            {
                callback(state);
            }
        }

        public void Dispose() => _queue.Dispose();
    }
}
