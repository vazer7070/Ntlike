using Ntlike.Cli.Planning;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Spectre.Console;

namespace Ntlike.Cli.Commands.Drivers;

/// <summary>Ce que comparent <c>drivers coverage</c> et <c>fog models</c>.</summary>
internal sealed record CoverageInput(Preset Preset, IPlanInputs Inputs, Func<string, string?> Expand, HardwareLibrary Hardware)
{
    /// <summary>Lit un preset (packs déjà téléchargés compris) et les listes de matériel ; sans preset, seuls les chemins donnés comptent.</summary>
    /// <param name="preparer">Préparation des presets.</param>
    /// <param name="host">Ordinateur.</param>
    /// <param name="presetPath">Preset, ou null.</param>
    /// <param name="workspace">Espace de travail, où sont les packs.</param>
    /// <param name="hardware">Listes de matériel ajoutées à celles du preset.</param>
    /// <param name="prompts">Console des saisies.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static async Task<CoverageInput> ReadAsync(
        PlanPreparer preparer, IHostEnvironment host, string? presetPath, string? workspace, IEnumerable<string> hardware, IAnsiConsole prompts, CancellationToken cancellationToken)
    {
        var preset = new Preset();
        IPlanInputs inputs = new HostPlanInputs(host, null, null, null);
        Func<string, string?> expand = HostPaths.ToAbsolute;
        if (presetPath is not null)
        {
            var prepared = await preparer.PrepareContextAsync(
                new Settings { PresetPath = presetPath, Workspace = workspace }, new PlanPreparationOptions(SecretMode.Placeholder, InspectSource: false, RequireInspection: false), prompts, null, cancellationToken).ConfigureAwait(false);
            await preparer.ResolveDriverPacksAsync(prepared, OnlineUpdateMode.Offline, null, cancellationToken).ConfigureAwait(false);
            PresetFiles.RequireWindows(prepared.Preset, "Un preset Linux n'a pas de pilotes à comparer.", "Donnez un preset Windows.");
            var plan = prepared.CreatePlanContext();
            (preset, inputs, expand) = (prepared.Preset, prepared.Inputs, PresetCoverage.ExpanderOf(plan));
        }

        var paths = (preset.Drivers?.Hardware ?? []).Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => expand(h) ?? h).Concat(hardware.Select(HostPaths.ToAbsolute));
        return new CoverageInput(preset, inputs, expand, HardwareLibrary.Read(inputs, paths, cancellationToken));
    }

    /// <summary>Échoue sur une liste illisible, ou s'il n'y en a pas.</summary>
    public CoverageInput RequireHardware()
    {
        CheckHardware();
        return !Hardware.IsEmpty ? this : throw new CliException(
            ExitCodes.InvalidArguments, "Aucun matériel à comparer.", "Ajoutez --hardware, ou relevez un ordinateur : « ntlike drivers hardware export ».");
    }

    /// <summary>Échoue sur une liste illisible.</summary>
    public CoverageInput CheckHardware() => Hardware.Problems is [var problem, ..]
        ? throw new CliException(ExitCodes.InvalidArguments, $"{problem.Path} : {problem.Text}")
        : this;

    /// <summary>Lit les pilotes d'une image montée.</summary>
    public static async Task<ImageDrivers> ReadImageAsync(IImageInventory inventory, string directory, CancellationToken cancellationToken)
    {
        var root = HostPaths.ToAbsolute(directory);
        if (!Directory.Exists(Path.Combine(root, "Windows")))
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Aucun Windows dans ce dossier : {root}", "Montez l'image : ntlike image mount.");
        }

        return await ImageDrivers.ReadAsync(inventory, root, cancellationToken).ConfigureAwait(false)
            ?? throw new CliException(ExitCodes.Error, $"Aucune base de pilotes dans cette image : {root}");
    }

    /// <summary>Architecture d'une option, ou celle du matériel.</summary>
    public ImageArchitecture ArchitectureOf(string? option) => ImageArchitectures.Parse(option)
        ?? Hardware.List.Computers.Select(c => c.Architecture).FirstOrDefault(a => a != ImageArchitecture.Unknown);

    private sealed class Settings : PresetSourceSettings;
}
