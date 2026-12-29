using System.ComponentModel;
using System.Globalization;
using Ntlike.Cli.Planning;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Host;

/// <summary>Cherche et installe les mises à jour de cet ordinateur, ou montre leur historique.</summary>
internal sealed class HostUpdatesCommand(IAnsiConsole console, ErrorConsole errors, HostPlans plans, InstalledHost installed, IToolLocator tools, PlanPreparer preparer, TimeProvider? time = null) : AsyncCommand<HostUpdatesCommand.Settings>
{
    internal sealed class Settings : HostChangeSettings
    {
        [CommandArgument(0, "[kb]")]
        [Description("Mises à jour à installer (KB5072033). Avec --install et sans KB : toutes, sauf les facultatives.")]
        public string[] Articles { get; set; } = [];

        [CommandOption("--install")]
        [Description("Installe par l'agent Windows Update.")]
        public bool Install { get; set; }

        [CommandOption("--with-drivers")]
        [Description("Prend aussi les pilotes proposés.")]
        public bool Drivers { get; set; }

        [CommandOption("-p|--preset <FICHIER>")]
        [Description("Installe plutôt les mises à jour de ce preset avec DISM.")]
        public string? PresetPath { get; set; }

        [CommandOption("--history")]
        [Description("Affiche l'historique et ses échecs.")]
        public bool History { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON d'une liste.")]
        public bool Json { get; set; }

        internal IReadOnlyList<int> Kbs => [.. Articles.Select(a => int.Parse(a.StartsWith("KB", StringComparison.OrdinalIgnoreCase) ? a[2..] : a, CultureInfo.InvariantCulture))];

        public override ValidationResult Validate() =>
            Articles.FirstOrDefault(a => !int.TryParse(a.StartsWith("KB", StringComparison.OrdinalIgnoreCase) ? a[2..] : a, NumberStyles.None, CultureInfo.InvariantCulture, out _)) is { } wrong ? ValidationResult.Error($"Numéro KB attendu : {wrong}.")
            : PresetPath is null && Target is not null ? ValidationResult.Error("--target demande --preset : l'agent ne connaît que l'ordinateur démarré.")
            : PresetPath is not null && (Install || History || Articles.Length > 0) ? ValidationResult.Error("--preset s'emploie seul.")
            : Json && (Install || PresetPath is not null) ? ValidationResult.Error("--json demande une liste.")
            : ValidationResult.Success();
    }

    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken) =>
        plans.WithTargetAsync(settings, "Les mises à jour d'un Windows installé", async windows =>
        {
            if (settings.PresetPath is { } path)
            {
                InstalledPresetSettings.LoadWindows(path);
                var mode = settings.WhatIf ? OnlineUpdateMode.Search : OnlineUpdateMode.Download;
                var options = new PlanPreparationOptions(SecretMode.Placeholder, InspectSource: false, RequireInspection: false)
                {
                    Installed = new InstalledRequest { Windows = windows, UpdatesOnly = true },
                    OnlineUpdates = mode,
                };
                var prepared = await preparer.PrepareAsync(InstalledPresetSettings.For(path, settings.Workspace), options, errors.ForPrompts(console), console.WriteNote, cancellationToken).ConfigureAwait(false);
                return await plans.RunAsync(prepared.Plan, settings, windows.Computer, "Mise à jour", prepared.Masker, prepared.Secrets.Values, cancellationToken).ConfigureAwait(false);
            }

            if (settings.History)
            {
                WriteHistory(settings, await installed.ReadUpdateHistoryAsync(settings.Layout, cancellationToken).ConfigureAwait(false));
                return ExitCodes.Success;
            }

            if (InstalledUpdates.SupportText(windows, DateOnly.FromDateTime((time ?? TimeProvider.System).GetLocalNow().Date)) is { } support)
            {
                errors.Console.WriteWarning(support);
            }

            var available = await installed.SearchUpdatesAsync(settings.Layout, cancellationToken).ConfigureAwait(false);
            if (!settings.Install && settings.Articles.Length == 0)
            {
                WriteAvailable(settings, available);
                return ExitCodes.Success;
            }

            var kbs = settings.Kbs;
            foreach (var kb in kbs.Where(k => available.All(u => u.Kb != k)))
            {
                console.WriteNote($"KB{kb} n'est pas proposée à {windows.Computer}.");
            }

            var chosen = available.Where(u => kbs.Count > 0 ? kbs.Contains(u.Kb) : !u.Optional && (settings.Drivers || !u.Driver)).ToList();
            if (chosen.Count == 0)
            {
                console.WriteMarkupLine($"Rien à installer sur {windows.Computer}.");
                return ExitCodes.Success;
            }

            foreach (var update in chosen)
            {
                console.WriteMarkupLine($"  {update.Title}");
            }

            var plan = InstalledUpdates.Plan(windows, chosen, new BuildRequest { WorkspaceRoot = settings.Layout.Root }, tools);
            return await plans.RunAsync(plan, settings, windows.Computer, "Mise à jour", new SecretMasker([]), [], cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    private void WriteAvailable(Settings settings, IReadOnlyList<AvailableUpdate> updates)
    {
        if (settings.Json)
        {
            console.WriteJson(updates);
            return;
        }

        if (updates.Count == 0)
        {
            console.WriteMarkupLine($"[green]Windows est à jour[/]");
            return;
        }

        foreach (var update in updates)
        {
            var more = string.Join(", ", new[] { update.Category, update.Driver && update.Category.Length == 0 ? "pilote" : string.Empty, update.Optional ? "facultative" : string.Empty, update.Size > 0 ? FrenchFormat.Size(update.Size) : string.Empty }.Where(t => t.Length > 0));
            console.WriteMarkupLine($"{update.Title} [grey]({more})[/]");
        }
    }

    private void WriteHistory(Settings settings, IReadOnlyList<UpdateHistoryEntry> history)
    {
        if (settings.Json)
        {
            console.WriteJson(history);
            return;
        }

        foreach (var entry in history)
        {
            var color = entry.State switch { UpdateHistoryState.Failed => "red", UpdateHistoryState.Partial => "yellow", _ => "grey" };
            console.WriteMarkupLine($"{entry.Date.ToLocalTime().ToString("g", CultureInfo.GetCultureInfo("fr-FR"))}  {entry.Title} [{color}]{entry.StateText}[/]");
        }
    }
}
