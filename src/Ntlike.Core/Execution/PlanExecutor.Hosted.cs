using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Reports;

namespace Ntlike.Core.Execution;

public sealed partial class PlanExecutor
{
    private sealed partial class Run
    {
        /// <summary>Moyens donnés à une <see cref="HostedAction"/> : journal, progression et avertissements de l'étape en cours.</summary>
        /// <param name="fail">Retient un problème pendant les vérifications ; null pendant l'opération, qu'il arrête.</param>
        /// <param name="lists">Listes de DISM que d'autres opérations ont lues ; null : DISM les relit.</param>
        private sealed class HostedActionContext(Run run, StepContext context, Action<string>? fail = null, DismListCache? lists = null) : IHostedActionContext
        {
            public IProcessRunner Processes { get; } = new LimitedProcesses(run);

            public IFileSystem Files => run._owner._fileSystem;

            public IToolLocator Tools => run._owner._tools;

            public T? GetService<T>()
                where T : class
            {
                var service = run._owner._services?.GetService(typeof(T)) as T ?? run._owner._dism as T;
                return lists is not null && service is IDismService dism ? lists.Over(dism) as T : service;
            }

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

        /// <summary>Programmes lancés par une opération de NTLike : comme ceux du plan, ils n'ont que les processeurs laissés à l'étape.</summary>
        private sealed class LimitedProcesses(Run run) : IProcessRunner
        {
            public Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default) =>
                run._owner._runner.RunAsync(request.Processors is null ? request with { Processors = run._processors } : request, outputLine, cancellationToken);
        }
    }
}
