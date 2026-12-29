using System.ComponentModel;
using Ntlike.Core.Execution;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Host;

/// <summary>Vérifie ou répare un Windows installé, étape par étape.</summary>
internal sealed class HostRepairCommand(IAnsiConsole console, HostPlans plans, InstalledHost installed, IToolLocator tools) : AsyncCommand<HostRepairCommand.Settings>
{
    internal sealed class Settings : HostChangeSettings
    {
        [CommandArgument(0, "[étapes]")]
        [Description("store, files, update, apps, recovery, boot, wmi. Par défaut : toutes.")]
        public string[] Steps { get; set; } = [];

        [CommandOption("--check")]
        [Description("Vérifie seulement ; code de sortie 10 s'il faut réparer.")]
        public bool Check { get; set; }

        [CommandOption("-s|--source <IMAGE>")]
        [Description("Image du même Windows : .wim, .esd, .iso ou dossier d'installation.")]
        public string? Source { get; set; }

        [CommandOption("--limit-access")]
        [Description("Ne prend rien dans Windows Update.")]
        public bool LimitAccess { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON, avec --check.")]
        public bool Json { get; set; }

        /// <summary>Aucune étape nommée : ce qui est sain est laissé tel quel.</summary>
        internal bool Everything => Steps.Length == 0;

        internal IReadOnlyList<RepairKind> Kinds => Steps.Length == 0 ? InstalledRepair.All : [.. Steps.Select(s => InstalledRepair.All.First(k => InstalledRepair.Id(k).Equals(s, StringComparison.OrdinalIgnoreCase))).Distinct().Order()];

        public override ValidationResult Validate() =>
            Steps.FirstOrDefault(s => !InstalledRepair.All.Any(k => InstalledRepair.Id(k).Equals(s, StringComparison.OrdinalIgnoreCase))) is { } unknown
                ? ValidationResult.Error($"Étape inconnue : {unknown} (choix : {string.Join(", ", InstalledRepair.All.Select(InstalledRepair.Id))}).")
                : Json && !Check ? ValidationResult.Error("--json demande --check.") : ValidationResult.Success();
    }

    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken) =>
        plans.WithTargetAsync(settings, "La réparation d'un Windows installé", async windows =>
        {
            if (settings.Check)
            {
                return await CheckAsync(settings, windows, cancellationToken).ConfigureAwait(false);
            }

            foreach (var consequence in settings.Kinds.Where(k => InstalledRepair.AppliesTo(k, windows)).Select(k => InstalledRepair.Consequence(k, settings.Everything)).OfType<string>())
            {
                console.WriteNote(consequence);
            }

            var source = settings.Source is { } path ? HostPaths.ToAbsolute(path) : null;
            var plan = InstalledRepair.Plan(windows, settings.Kinds, new RepairOptions { Source = source, LimitAccess = settings.LimitAccess, IfNeeded = settings.Everything }, new BuildRequest { WorkspaceRoot = settings.Layout.Root }, tools);
            return await plans.RunAsync(plan, settings, windows.Computer, "Réparation", new SecretMasker([]), [], cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    private async Task<int> CheckAsync(Settings settings, InstalledWindows windows, CancellationToken cancellationToken)
    {
        var results = new List<RepairResult>();
        foreach (var kind in settings.Kinds)
        {
            var result = InstalledRepair.AppliesTo(kind, windows)
                ? await installed.InspectAsync(kind, windows, settings.Layout, cancellationToken).ConfigureAwait(false)
                : new RepairResult { Kind = kind, State = RepairState.Skipped, Text = "Seulement sur un Windows démarré" };
            results.Add(result);
            if (!settings.Json)
            {
                var color = result.State switch { RepairState.Healthy => "green", RepairState.Skipped => "grey", RepairState.Damaged => "yellow", _ => "red" };
                console.WriteMarkupLine($"[bold]{InstalledRepair.Title(kind)}[/] : [{color}]{result.Text}[/]");
                foreach (var detail in result.Details)
                {
                    console.WriteMarkupLine($"  {detail}");
                }
            }
        }

        if (settings.Json)
        {
            console.WriteJson(results);
        }

        return results.Any(r => r.State is RepairState.Damaged or RepairState.Failed) ? ExitCodes.ChecksFailed : ExitCodes.Success;
    }
}
