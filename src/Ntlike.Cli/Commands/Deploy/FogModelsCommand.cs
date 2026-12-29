using System.ComponentModel;
using System.Globalization;
using Ntlike.Cli.Commands.Drivers;
using Ntlike.Cli.Planning;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Deploy;

/// <summary>Modèle du parc en JSON.</summary>
internal sealed record FogFleetModelJson(string Model, FogDriversState State, string Text, IReadOnlyList<string> Hosts, IReadOnlyList<string> Folders, IReadOnlyList<string> Missing)
{
    public static FogFleetModelJson Of(FogFleetModel model) => new(
        model.Name, model.State, model.Text, [.. model.Hosts.Select(h => h.Name)], [.. model.Entries.Select(e => e.Path).Where(p => p.Length > 0)], [.. (model.Coverage?.Missing ?? []).Select(d => d.Device.MainId!)]);
}

/// <summary>Compare les modèles du parc FOG aux pilotes par modèle du preset.</summary>
internal sealed class FogModelsCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector, PlanPreparer preparer, IHostEnvironment host, IImageInventory inventory)
    : FogCommand<FogModelsCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogQuerySettings
    {
        [CommandOption("--hardware <CHEMIN>")]
        [Description("Liste de matériel ou dossier de listes ; répétable, en plus de celles du preset.")]
        public string[] Hardware { get; set; } = [];

        [CommandOption("--mounted <DOSSIER>")]
        [Description("Image montée que FOG déploie : ses pilotes comptent.")]
        public string? Mounted { get; set; }

        [CommandOption("-w|--workspace <DOSSIER>")]
        [Description("Espace de travail où sont les packs téléchargés.")]
        public string? Workspace { get; set; }
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var input = (await CoverageInput.ReadAsync(preparer, host, settings.PresetPath, settings.Workspace, settings.Hardware, Prompts, cancellationToken).ConfigureAwait(false)).CheckHardware();
        var mounted = settings.Mounted is null ? null : await CoverageInput.ReadImageAsync(inventory, settings.Mounted, cancellationToken).ConfigureAwait(false);
        var hosts = await FogFleet.ReadAsync(connection.Client, cancellationToken).ConfigureAwait(false);
        var fleet = FogFleet.Compare(
            hosts,
            input.Preset.Deployment?.Fog?.ModelDrivers?.Models ?? [],
            new CoverageRequest
            {
                Hardware = input.Hardware.List,
                Platform = mounted?.Platform ?? DriverPlatform.Of(input.ArchitectureOf(null), null),
                Sources = PresetCoverage.SourcesOf(input.Preset, input.Expand),
                Databases = mounted is null ? new Dictionary<ImageTargets, DriverDatabase>()
                    : new() { [ImageTargets.Install] = PresetCoverage.AfterRemovals(mounted.Database, input.Preset, ImageTargets.Install) },
                RefusesUnsigned = input.Preset.Drivers?.ForceUnsigned != true,
                ImageArchitecture = mounted?.Platform.Architecture ?? ImageArchitecture.Unknown,
            },
            input.Expand,
            input.Inputs,
            cancellationToken);
        if (settings.Json)
        {
            Console.WriteJson(fleet.Select(FogFleetModelJson.Of));
        }
        else
        {
            var table = ConsoleOutput.CreateTable("Modèle", "Postes", "Pilotes", "Dossier");
            foreach (var model in fleet)
            {
                table.AddTextRow(model.Name, model.Hosts.Count.ToString(CultureInfo.InvariantCulture), model.Text, string.Join(", ", model.Entries.Select(e => e.Path).Where(p => p.Length > 0)));
            }

            Console.WriteFull(table);
        }

        if (hosts.Count(h => h.Names.Count == 0) is > 0 and var unknown)
        {
            Errors.WriteNote($"{unknown} poste{(unknown > 1 ? "s" : string.Empty)} sans inventaire.");
        }

        // Un modèle du parc sans pilotes, ou auquel il en manque à coup sûr.
        return fleet.Any(m => m.Hosts.Count > 0 && (m.State < FogDriversState.NotChecked || m.Coverage?.Missing.Count > 0)) ? ExitCodes.ChecksFailed : ExitCodes.Success;
    }
}
