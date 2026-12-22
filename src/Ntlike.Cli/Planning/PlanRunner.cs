using System.Globalization;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;

namespace Ntlike.Cli.Planning;

/// <summary>Exécute (ou simule) un plan avec les services de cet ordinateur.</summary>
internal sealed class PlanRunner(
    IHostEnvironment host,
    IProcessRunner runner,
    IFileSystem files,
    IDismServiceFactory dism,
    IToolLocator tools,
    IRegistryEditor registry,
    IServiceProvider services)
{
    /// <summary>Exécute le plan ; DISM écrit son journal et ses fichiers temporaires dans l'espace de travail du plan.</summary>
    public Task<ExecutionResult> RunAsync(BuildPlan plan, ExecutionOptions options, IExecutionObserver observer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var service = dism.Create(new DismServiceOptions { LogPath = plan.Layout.DismLogFile, ScratchDirectory = plan.Layout.ScratchDirectory });
        return new PlanExecutor(runner, files, service, tools, registry, services).ExecuteAsync(plan, options, observer, cancellationToken);
    }

    /// <summary>Verrou des exécutions sur cet ordinateur (<see cref="ExecutionOptions.LockFile"/>).</summary>
    public string? LockFile { get; init; } = ExecutionOptions.MachineLockFile is { } path ? host.ToLocalPath(path) : null;

    /// <summary>Journal demandé par <c>--log</c>, sinon <c>Logs\ntlike-&lt;date&gt;.log</c> dans l'espace de travail ; aucun pour une simulation.</summary>
    public string? ResolveLogFile(string? requested, BuildPlan plan, bool whatIf)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!string.IsNullOrWhiteSpace(requested))
        {
            return HostPaths.ToAbsolute(requested);
        }

        return whatIf
            ? null
            : host.ToLocalPath(WinPath.Combine(plan.Layout.LogDirectory, "ntlike-" + host.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".log"));
    }
}
