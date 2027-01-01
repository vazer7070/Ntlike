using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Downloads;
using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Drivers.Signing;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Drivers;

/// <summary>Pilote retenu, en JSON.</summary>
internal sealed record CoverageDriverJson(string InfName, string Source, string? Provider, string? Version, DateOnly? Date, string Rank, string Id, DriverSignatureKind? Signature)
{
    public static CoverageDriverJson Of(DriverMatch match) => new(
        match.InfName, match.Source, match.Provider, match.Version, match.Date, "0x" + match.Rank.ToString("X8", System.Globalization.CultureInfo.InvariantCulture), match.Id, match.Signature?.Kind);
}

/// <summary>Périphérique en JSON.</summary>
internal sealed record CoverageDeviceJson(string Name, string? Class, bool IsPresent, DriverCoverageState State, IReadOnlyList<string> Ids, CoverageDriverJson? Driver, IReadOnlyList<CoverageDriverJson> Others, IReadOnlyList<CoverageDriverJson> Extensions, IReadOnlyList<CoverageDriverJson> Refused);

/// <summary>Image d'un modèle en JSON.</summary>
internal sealed record CoverageImageJson(string Image, bool IsComplete, int Missing, int Unknown, int Generic, IReadOnlyList<CoverageDeviceJson> Devices);

/// <summary>Modèle en JSON.</summary>
internal sealed record CoverageModelJson(string Model, int Computers, IReadOnlyList<CoverageImageJson> Images)
{
    public static CoverageModelJson Of(ModelCoverage model) => new(model.Model.Name, model.Model.Computers.Count, [.. model.Images.Select(i => new CoverageImageJson(
        VerifyDriversAction.NameOf(i.Image), i.IsComplete, i.Missing.Count, i.Unknown.Count, i.Generic.Count, [.. i.Devices.Select(d => new CoverageDeviceJson(
            d.Device.DisplayName, d.Device.Class, d.Device.IsPresent, d.State, [.. d.Device.AllIds], d.Best is null ? null : CoverageDriverJson.Of(d.Best),
            [.. d.Others.Select(CoverageDriverJson.Of)], [.. d.Extensions.Select(CoverageDriverJson.Of)], [.. d.Refused.Select(CoverageDriverJson.Of)]))]))]);
}

/// <summary>Compare du matériel aux pilotes qu'il recevra.</summary>
internal sealed class DriverCoverageCommand(IAnsiConsole console, ErrorConsole errors, PlanPreparer preparer, IHostEnvironment host, IImageInventory inventory) : AsyncCommand<DriverCoverageCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[preset]")]
        [Description("Preset : ses sources, ses packs déjà téléchargés et ses listes de matériel.")]
        public string? PresetPath { get; set; }

        [CommandOption("--hardware <CHEMIN>")]
        [Description("Liste de matériel ou dossier de listes ; répétable.")]
        public string[] Hardware { get; set; } = [];

        [CommandOption("--drivers <DOSSIER>")]
        [Description("Dossier de pilotes ajouté à toutes les images ; répétable.")]
        public string[] Drivers { get; set; } = [];

        [CommandOption("--mounted <DOSSIER>")]
        [Description("Image montée : ses propres pilotes comptent.")]
        public string? Mounted { get; set; }

        [CommandOption("--image <IMAGE>")]
        [Description("Image à examiner : install, bootSetup, bootWinPE ou winRE. Par défaut : toutes ; --mounted désigne install.")]
        public string? Image { get; set; }

        [CommandOption("--built")]
        [Description("L'image montée est terminée : seuls ses pilotes comptent, sans ceux du preset.")]
        public bool Built { get; set; }

        [CommandOption("--build <NUMERO>")]
        [Description("Build de Windows (26100), sans image montée.")]
        public int? Build { get; set; }

        [CommandOption("--architecture <ARCHITECTURE>")]
        [Description("amd64, arm64 ou x86. Par défaut : celle de l'image, sinon du matériel.")]
        public string? Architecture { get; set; }

        [CommandOption("-w|--workspace <DOSSIER>")]
        [Description("Espace de travail où sont les packs téléchargés.")]
        public string? Workspace { get; set; }

        [CommandOption("--covered")]
        [Description("Montre aussi les périphériques couverts et leur pilote.")]
        public bool Covered { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (tous les périphériques).")]
        public bool Json { get; set; }

        internal ImageTargets? Target => Image is null ? null : PresetCoverage.AllImages.Where(i => VerifyDriversAction.NameOf(i).Equals(Image.Trim(), StringComparison.OrdinalIgnoreCase)).Select(i => (ImageTargets?)i).FirstOrDefault();

        public override ValidationResult Validate() =>
            Image is not null && Target is null ? ValidationResult.Error($"--image : « {Image} » inconnue. Valeurs : {string.Join(", ", PresetCoverage.AllImages.Select(VerifyDriversAction.NameOf))}.")
            : Built && Mounted is null ? ValidationResult.Error("--built accompagne --mounted.")
            : Architecture is not null && ImageArchitectures.Parse(Architecture) is null ? ValidationResult.Error($"Architecture inconnue : « {Architecture} ».")
            : PresetPath is null && Hardware.Length == 0 ? ValidationResult.Error("Indiquez un preset, ou une liste de matériel avec --hardware.")
            : ValidationResult.Success();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var input = (await CoverageInput.ReadAsync(preparer, host, settings.PresetPath, settings.Workspace, settings.Hardware, errors.ForPrompts(console), cancellationToken).ConfigureAwait(false)).RequireHardware();
        var mounted = settings.Mounted is null ? null : await CoverageInput.ReadImageAsync(inventory, settings.Mounted, cancellationToken).ConfigureAwait(false);
        var target = settings.Target ?? ImageTargets.Install;
        var platform = mounted?.Platform ?? DriverPlatform.Of(input.ArchitectureOf(settings.Architecture), settings.Build);
        if (ImageArchitectures.Parse(settings.Architecture) is { } architecture)
        {
            platform = platform with { Architecture = architecture };
        }

        var coverage = PresetCoverage.Of(
            new CoverageRequest
            {
                Hardware = input.Hardware.List,
                Platform = platform,
                Sources = [.. settings.Built ? [] : PresetCoverage.SourcesOf(input.Preset, input.Expand), .. settings.Drivers.Select(d => new CoverageSource(HostPaths.ToAbsolute(d), d) { Targets = ImageTargets.All })],
                Databases = mounted is null ? new Dictionary<ImageTargets, DriverDatabase>()
                    : new() { [target] = settings.Built ? mounted.Database : PresetCoverage.AfterRemovals(mounted.Database, input.Preset, target) },
                Images = settings.Image is not null || settings.Built ? [target] : PresetCoverage.AllImages,
                RefusesUnsigned = input.Preset.Drivers?.ForceUnsigned != true,
                ImageArchitecture = settings.Architecture is not null || mounted is not null ? platform.Architecture : ImageArchitecture.Unknown,
                ModelFolders = FogModelFolder.Of(input.Preset, input.Expand, input.Inputs),
            },
            input.Inputs,
            cancellationToken);
        if (settings.Json)
        {
            console.WriteJson(coverage.Models.Select(CoverageModelJson.Of));
        }
        else
        {
            Write(coverage, settings);
        }

        return coverage.Models.Any(m => m.MissingCount > 0) ? ExitCodes.ChecksFailed : ExitCodes.Success;
    }

    private void Write(PresetCoverage coverage, Settings settings)
    {
        var table = ConsoleOutput.CreateTable(["Modèle", "Postes", .. coverage.Drivers.Keys.Select(PresetCoverage.NameOf)]);
        foreach (var model in coverage.Models)
        {
            table.AddTextRow([model.Model.Name, model.Model.Computers.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), .. model.Images.Select(PresetCoverage.TextOf)]);
        }

        console.WriteFull(table);
        foreach (var model in coverage.Models)
        {
            var devices = model.Images.SelectMany(i => i.Devices.Where(d => settings.Covered || (d.Device.IsPresent && d.NeedsAttention)).Select(d => (i.Image, Device: d)))
                .GroupBy(d => (d.Device.Device.MainId, d.Device.State, d.Device.Best?.InfName, d.Device.Refused.FirstOrDefault()?.InfName)).ToList();
            if (devices.Count == 0)
            {
                continue;
            }

            console.WriteMarkupLine($"[bold]{model.Model.Name}[/]");
            var details = ConsoleOutput.CreateTable("Périphérique", "Identifiant", "État", "Pilote", "Images");
            foreach (var group in devices)
            {
                var device = group.First().Device;
                details.AddTextRow(
                    device.Device.DisplayName, device.Device.MainId, PresetCoverage.TextOf(device.State),
                    device.Best is { } best ? string.Join(' ', new[] { best.InfName, best.Version }.Where(t => t is not null)) : device.Refused.Count > 0 ? device.Refused[0].InfName + " (signature refusée)" : null,
                    string.Join(", ", group.Select(g => PresetCoverage.NameOf(g.Image))));
            }

            console.WriteFull(details);
        }

        if (settings.Mounted is null && coverage.Models.Any(m => m.UnknownCount > 0))
        {
            errors.Console.WriteNote("À vérifier : les pilotes fournis avec Windows sont connus avec --mounted.");
        }
    }
}
