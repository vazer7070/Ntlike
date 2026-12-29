using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Core.Execution;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Host;

/// <summary>Met en place, montre ou retire la tâche qui refait les retraits d'un preset après une mise à jour.</summary>
internal sealed class HostKeepCommand(IAnsiConsole console, HostPlans plans, InstalledHost installed, IToolLocator tools) : AsyncCommand<HostKeepCommand.Settings>
{
    internal sealed class Settings : HostChangeSettings
    {
        [CommandArgument(0, "[preset]")]
        [Description("Fichier preset (*.ntlike.json). Sans preset : affiche l'état de la tâche.")]
        public string? PresetPath { get; set; }

        [CommandOption("--remove")]
        [Description("Retire la tâche.")]
        public bool Remove { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON : état de la tâche.")]
        public bool Json { get; set; }

        public override ValidationResult Validate() =>
            Target is not null ? ValidationResult.Error("La tâche est celle de l'ordinateur démarré : retirez --target.")
            : Json && (Remove || PresetPath is not null) ? ValidationResult.Error("--json affiche l'état : retirez le preset et --remove.")
            : ValidationResult.Success();
    }

    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var preset = settings.PresetPath is { } path ? InstalledPresetSettings.LoadWindows(path) : new Preset();
        return plans.WithTargetAsync(settings, "La tâche des retraits", async windows =>
        {
            if (settings.PresetPath is null && !settings.Remove)
            {
                Write(settings, await installed.ReadKeepAsync(preset, settings.Layout, cancellationToken).ConfigureAwait(false));
                return ExitCodes.Success;
            }

            var plan = InstalledKeep.Plan(windows, preset, settings.Remove, new BuildRequest { WorkspaceRoot = settings.Layout.Root }, tools);
            return await plans.RunAsync(plan, settings, windows.Computer, settings.Remove ? "Suppression" : "Mise en place", new SecretMasker([]), [], cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }

    private void Write(Settings settings, KeepState state)
    {
        if (settings.Json)
        {
            console.WriteJson(state);
            return;
        }

        if (!state.Registered)
        {
            console.WriteMarkupLine($"Aucune tâche : les retraits ne sont pas refaits.");
            return;
        }

        var table = ConsoleOutput.CreatePropertyTable();
        table.AddTextRow("Preset", state.Preset);
        table.AddTextRow("Windows", state.Version);
        if (state.Written is { } written)
        {
            table.AddTextRow("Dernière fois", written.ToLocalTime().ToString("g", System.Globalization.CultureInfo.GetCultureInfo("fr-FR")));
            table.AddTextRow("Retraits refaits", state.Removed.ToString(System.Globalization.CultureInfo.InvariantCulture));
            table.AddTextRow("Échecs", state.Failed.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (state.Log.Length > 0)
        {
            table.AddTextRow("Journal", state.Log);
        }

        console.WriteFull(table);
    }
}
