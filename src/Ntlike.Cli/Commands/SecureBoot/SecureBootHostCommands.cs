using System.ComponentModel;
using Ntlike.Cli.Commands.Host;
using Ntlike.Core.Execution;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.SecureBoot;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.SecureBoot;

/// <summary>Affiche Secure Boot de cet ordinateur : certificats, révocations, avancement vers 2023.</summary>
internal sealed class SecureBootHostCommand(IAnsiConsole console, IHostEnvironment host, InstalledHost installed) : AsyncCommand<SecureBootHostCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandOption("-w|--workspace <DOSSIER>")]
        [Description("Espace de travail. Par défaut : C:\\NTLike.")]
        public string? Workspace { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        host.RequireElevatedWindows("La lecture de Secure Boot");
        ComputerSecureBoot? state;
        try
        {
            state = await installed.ReadSecureBootAsync(new WorkspaceLayout(HostPaths.Workspace(settings.Workspace, null, isWindows: true)), cancellationToken).ConfigureAwait(false);
        }
        catch (InstalledHostException ex)
        {
            throw new CliException(ExitCodes.ExecutionFailed, ex.Message, ex.Detail, ex);
        }

        if (settings.Json)
        {
            console.WriteJson(state);
            return ExitCodes.Success;
        }

        if (state is null)
        {
            console.WriteWarning("Cet ordinateur démarre sans UEFI : pas de Secure Boot.");
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreatePropertyTable();
        foreach (var (label, value, isProblem) in state.Lines().Where(l => l.Value.Length > 0))
        {
            table.AddRow(new Text(label), isProblem ? new Text(value, Color.Red) : new Text(value));
        }

        console.WriteFull(table);
        return ExitCodes.Success;
    }
}

/// <summary>Fait une étape de Microsoft sur cet ordinateur : certificats 2023, révocation 2011, SVN, ou arrêt.</summary>
internal sealed class SecureBootPrepareCommand(HostPlans plans, IToolLocator tools) : AsyncCommand<SecureBootPrepareCommand.Settings>
{
    internal sealed class Settings : HostChangeSettings
    {
        [CommandArgument(0, "<étape>")]
        [Description("deploy (certificats 2023), revoke (PCA 2011, irréversible), svn (irréversible) ou stop (annule ce qui attend).")]
        public string Step { get; set; } = string.Empty;

        internal SecureBootStep? Value => Step.ToLowerInvariant() switch
        {
            "deploy" => SecureBootStep.Deploy,
            "revoke" => SecureBootStep.Revoke,
            "svn" => SecureBootStep.Svn,
            "stop" => SecureBootStep.Stop,
            _ => null,
        };

        public override ValidationResult Validate() =>
            Target is not null ? ValidationResult.Error("Les étapes se font sur l'ordinateur démarré : retirez --target.")
            : Value is null ? ValidationResult.Error($"Étape inconnue : {Step} (choix : deploy, revoke, svn, stop).")
            : ValidationResult.Success();
    }

    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken) =>
        plans.WithTargetAsync(settings, "La préparation de Secure Boot", windows =>
        {
            var plan = SecureBootPreparation.Plan(windows, settings.Value!.Value, new BuildRequest { WorkspaceRoot = settings.Layout.Root }, tools);
            return plans.RunAsync(plan, settings, windows.Computer, "Préparation", new SecretMasker([]), [], cancellationToken);
        }, cancellationToken);
}
