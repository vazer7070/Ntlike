using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Execution;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Drivers;

/// <summary>
/// Contrôle, dans l'image montée et terminée, que chaque périphérique des listes de matériel y a un pilote : la base de pilotes de l'image est lue
/// après les ajouts et les retraits.
/// </summary>
/// <param name="Hardware">Listes de matériel.</param>
/// <param name="MountDirectory">Dossier de montage.</param>
/// <param name="Image">Image ; une image de démarrage n'a besoin que du stockage et du réseau.</param>
public sealed record VerifyDriversAction(HardwareList Hardware, string MountDirectory, ImageTargets Image) : HostedAction
{
    /// <summary>Nom court de l'image, pour les messages.</summary>
    public string ImageName { get; init; } = "l'image";

    /// <summary>Dossiers que FOS copiera après l'image, selon le modèle.</summary>
    public IReadOnlyList<FogModelFolder> ModelFolders { get; init; } = [];

    public override string Summary => "Pilotes de l'image comparés au matériel importé";

    public override IReadOnlyList<string> Details => [Components.PlanningSupport.FormatList(Hardware.Models().Select(m => m.Name), 10)];

    public override string Command => "drivers coverage";

    public override string CommandOptions => $"--mounted {CommandLine.QuoteAlways(MountDirectory)} --image {NameOf(Image)} --built";

    public override bool AsksConfirmation => false;

    public override bool HasChecks => false;

    public override bool AllowFailure => true;

    /// <summary>L'image n'est que lue.</summary>
    public override bool CanRepeat => true;

    public override IEnumerable<string?> Definition =>
    [
        .. base.Definition,
        .. Hardware.Computers.SelectMany(c => c.Devices).SelectMany(d => d.AllIds),
        .. ModelFolders.SelectMany(f => f.Drivers.Select(d => d.Path + d.Info.DriverVersion).Prepend($"{f.Entry.Match} {f.Entry.Model}")),
    ];

    /// <summary>Valeur de l'option <c>--image</c> (<c>install</c>, <c>winRE</c>, <c>bootWinPE</c>, <c>bootSetup</c>).</summary>
    public static string NameOf(ImageTargets image) => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(image.ToString());

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        DriverDatabase? database;
        try
        {
            database = await (context.GetService<IImageInventory>() ?? new OfflineImageInventory(context.Files))
                .ReadDriverDatabaseAsync(LocalPathFileSystem.PathForThisComputer(MountDirectory), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Warn("Pilotes du matériel non vérifiés : " + ex.Message);
            return;
        }

        if (database is null)
        {
            context.Warn($"Pilotes du matériel non vérifiés : {ImageName} n'a pas de base de pilotes.");
            return;
        }

        foreach (var model in Hardware.Models())
        {
            var coverage = FogModelFolder.Cover(model, [new CoverageImage(Image, [], database)], ModelFolders).Images[0];
            if (coverage.Devices.Count == 0)
            {
                context.Contribute(new ReportEntry(ReportSections.Drivers, ReportStatus.Info, model.Name) { Detail = "Aucun périphérique à vérifier" });
                continue;
            }

            if (coverage.Missing.Count > 0)
            {
                context.Warn($"{model.Name} : {Count(coverage.Missing.Count)} sans pilote dans {ImageName}.");
            }
            else if (coverage.Unknown.Count > 0)
            {
                context.Report($"{model.Name} : {Count(coverage.Unknown.Count)} à vérifier dans {ImageName}.");
            }
            else
            {
                context.Report($"{model.Name} : tous les pilotes sont dans {ImageName}{(coverage.Devices.Any(IsDeposited) ? ", ou copiés par FOG" : string.Empty)}.");
            }

            context.Contribute(new ReportEntry(ReportSections.Drivers, coverage.IsComplete ? ReportStatus.Done : ReportStatus.Info, model.Name) { Detail = Describe(coverage) });
            foreach (var device in coverage.Missing)
            {
                context.Contribute(new ReportEntry(ReportSections.Drivers, ReportStatus.NotFound, $"{model.Name} : {device.Device.DisplayName}") { Detail = device.Device.MainId });
            }
        }
    }

    /// <summary>« 42 périphériques : 12 pilotes ajoutés, 29 de Windows, 1 générique ».</summary>
    internal static string Describe(ImageCoverage coverage)
    {
        var present = coverage.Devices.Where(d => d.Device.IsPresent).ToList();
        int Of(DriverCoverageState state) => present.Count(d => d.State == state);
        var parts = new List<string>();
        void Add(int count, string one, string many)
        {
            if (count > 0)
            {
                parts.Add($"{count} {(count > 1 ? many : one)}");
            }
        }

        var deposited = present.Count(IsDeposited);
        Add(Of(DriverCoverageState.Covered) - deposited, "pilote ajouté", "pilotes ajoutés");
        Add(deposited, "copié par FOG", "copiés par FOG");
        Add(Of(DriverCoverageState.Windows), "de Windows", "de Windows");
        Add(Of(DriverCoverageState.Generic), "générique", "génériques");
        Add(Of(DriverCoverageState.Missing), "sans pilote", "sans pilote");
        Add(Of(DriverCoverageState.Unknown), "à vérifier", "à vérifier");
        return Count(present.Count) + " : " + string.Join(", ", parts);
    }

    /// <summary>Le pilote n'est pas dans l'image : FOS le copie après elle.</summary>
    private static bool IsDeposited(DeviceCoverage device) => device.Best is { Source: FogModelFolder.SourceName, Path: not null };

    private static string Count(int count) => $"{count} périphérique{(count > 1 ? "s" : string.Empty)}";
}
