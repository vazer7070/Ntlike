using Ntlike.Core.Planning;
using Ntlike.Core.Reports;

namespace Ntlike.Core.Execution;

public sealed partial class PlanExecutor
{
    private sealed partial class Run
    {
        /// <summary>Moyens donnés à une <see cref="HostedAction"/> : journal, progression et avertissements de l'étape en cours.</summary>
        /// <param name="fail">Retient un problème pendant les vérifications ; null pendant l'opération, qu'il arrête.</param>
        private sealed class HostedActionContext(Run run, StepContext context, Action<string>? fail = null) : IHostedActionContext
        {
            public IProcessRunner Processes => run._owner._runner;

            public IFileSystem Files => run._owner._fileSystem;

            public IToolLocator Tools => run._owner._tools;

            public T? GetService<T>()
                where T : class => run._owner._services?.GetService(typeof(T)) as T ?? run._owner._dism as T;

            public void Report(string message) => run.Note(message);

            public void ReportProgress(double percent) => run._observer.Progress(Math.Clamp(percent, 0, 100));

            public void Warn(string message) => run.AddWarning(context, message);

            public void Contribute(ReportEntry entry) => run.Contribute(context, entry);

            public void Fail(string message)
            {
                if (fail is null)
                {
                    throw new InvalidOperationException(message);
                }

                fail(message);
            }
        }
    }
}
