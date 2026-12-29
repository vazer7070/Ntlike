using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Execution;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Validation;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Host;

/// <summary>Options des commandes qui travaillent sur un Windows installé.</summary>
internal abstract class HostSettings : CommandSettings
{
    [CommandOption("--target <CIBLE>")]
    [Description("Autre volume (E:\\) ou disque virtuel (.vhd, .vhdx). Par défaut : cet ordinateur.")]
    public string? Target { get; set; }

    [CommandOption("-w|--workspace <DOSSIER>")]
    [Description("Espace de travail. Par défaut : C:\\NTLike.")]
    public string? Workspace { get; set; }

    internal WorkspaceLayout Layout => new(HostPaths.Workspace(Workspace, null, isWindows: true));
}

/// <summary>Options des commandes qui modifient un Windows installé.</summary>
internal abstract class HostChangeSettings : HostSettings
{
    [CommandOption("--what-if")]
    [Description("Simule : aucune action n'est exécutée.")]
    public bool WhatIf { get; set; }

    [CommandOption("-y|--yes")]
    [Description("Sans confirmation.")]
    public bool Yes { get; set; }

    [CommandOption("--verbose")]
    [Description("Affiche les actions et la sortie des programmes.")]
    public bool Verbose { get; set; }

    [CommandOption("--log <FICHIER>")]
    [Description("Journal. Par défaut : Logs\\ntlike-<date>.log dans l'espace de travail.")]
    public string? LogFile { get; set; }
}

/// <summary>Ouvre un Windows installé, puis fait un plan sur lui : confirmation qui nomme l'ordinateur, exécution, compte rendu.</summary>
internal sealed class HostPlans(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host, InstalledHost installed, PlanRunner runner)
{
    /// <summary>Disque virtuel de la commande en cours, ouvert en lecture jusqu'à l'exécution d'un plan.</summary>
    private OpenedDisk? _disk;

    /// <summary>Ouvre la cible, la passe à <paramref name="work"/>, puis détache le disque que NTLike avait attaché.</summary>
    /// <exception cref="CliException">Pas de Windows, ou compte sans élévation.</exception>
    public async Task<int> WithTargetAsync(HostSettings settings, string operation, Func<InstalledWindows, Task<int>> work, CancellationToken cancellationToken)
    {
        host.RequireElevatedWindows(operation);
        try
        {
            var opened = await installed.OpenAsync(settings.Target is { } target ? HostPaths.ToAbsolute(target) : null, settings.Layout, cancellationToken).ConfigureAwait(false);
            _disk = opened.Disk;
            try
            {
                return await work(opened.Windows).ConfigureAwait(false);
            }
            finally
            {
                if (_disk is { } disk)
                {
                    _disk = null;
                    await installed.CloseAsync(disk, settings.Layout).ConfigureAwait(false);
                }
            }
        }
        catch (InstalledHostException ex)
        {
            throw new CliException(ExitCodes.ExecutionFailed, ex.Message, ex.Detail, ex);
        }
    }

    /// <summary>Exécute un plan sur un Windows installé.</summary>
    /// <param name="plan">Plan.</param>
    /// <param name="settings">Options communes.</param>
    /// <param name="computer">Nom de l'ordinateur, dans la question.</param>
    /// <param name="operation">Opération, nom féminin (« Correction »).</param>
    /// <param name="masker">Masque les secrets.</param>
    /// <param name="secrets">Secrets résolus.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task<int> RunAsync(BuildPlan plan, HostChangeSettings settings, string computer, string operation, SecretMasker masker, IReadOnlyList<string> secrets, CancellationToken cancellationToken)
    {
        IssueReport.Write(console, plan.Issues, masker);
        if (plan.HasErrors)
        {
            errors.Console.WriteError($"{IssueCounts.Of(plan.Issues).Describe()} ; rien n'a été exécuté.");
            return ExitCodes.ValidationFailed;
        }

        if (plan.Steps.Count == 0)
        {
            return ExitCodes.Success;
        }

        foreach (var step in plan.Steps)
        {
            console.WriteMarkupLine($"  {masker.Apply(step.Title)}");
        }

        if (_disk?.Warning is { } warning)
        {
            errors.Console.WriteWarning(warning);
        }

        if (!settings.WhatIf)
        {
            Confirmation.EnsurePossible(console, settings.Yes, "Ajoutez --yes pour modifier sans confirmation, ou --what-if pour simuler.");
            var edition = InstalledConfirmation.EditionChange(plan) is { } change ? change + " " : string.Empty;
            if (!settings.Yes && !await Confirmation.AskAsync(console, $"{edition}Modifier {computer} ({plan.Steps.Count} étapes) ?", cancellationToken).ConfigureAwait(false))
            {
                errors.Console.WriteWarning($"abandon : {computer} n'a pas été modifié.");
                return ExitCodes.Cancelled;
            }
        }

        if (!settings.WhatIf && _disk is { } disk)
        {
            _disk = await installed.ReopenAsync(disk, write: true, settings.Layout, cancellationToken).ConfigureAwait(false);
        }

        var logFile = runner.ResolveLogFile(settings.LogFile, plan, settings.WhatIf);
        var result = await runner.RunAsync(
            plan,
            new ExecutionOptions
            {
                WhatIf = settings.WhatIf,
                LogFile = logFile,
                LockFile = runner.LockFile,
                SensitiveValues = secrets,
                Journal = settings.WhatIf || plan.Contents is null ? null : BuildJournal.For(plan, masker),
            },
            new ConsoleExecutionObserver(console, settings.Verbose, masker, settings.WhatIf),
            cancellationToken).ConfigureAwait(false);
        if (result.ErrorCode == ExecutionErrorCodes.AlreadyRunning)
        {
            errors.Console.WriteError(result.Error!);
            return ExitCodes.Busy;
        }

        console.WriteRawLine();
        ExecutionReport.Write(console, result, masker, operation);
        if (logFile is not null)
        {
            console.WriteMarkupLine($"Journal : {logFile}");
        }

        if (result.ReportFile is { } report)
        {
            console.WriteMarkupLine($"Rapport : {masker.Apply(report)}");
        }

        var code = ExecutionReport.ExitCode(result);
        if (result.RebootRequired && !settings.WhatIf)
        {
            errors.Console.WriteWarning($"{computer} doit redémarrer.");
            return code == ExitCodes.Success ? ExitCodes.RestartRequired : code;
        }

        return code;
    }
}
