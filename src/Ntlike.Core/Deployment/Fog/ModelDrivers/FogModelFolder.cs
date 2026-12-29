using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Drivers.Signing;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Deployment.Fog.ModelDrivers;

/// <summary>Dossier de pilotes que FOS copie sur les postes d'un modèle, après l'image.</summary>
/// <param name="Entry">Entrée du preset.</param>
/// <param name="Path">Dossier, développé.</param>
public sealed record FogModelFolder(FogModelDrivers Entry, string Path)
{
    /// <summary>Source montrée pour ces pilotes.</summary>
    public const string SourceName = "FOG";

    /// <summary>Déposé quel que soit le nom de l'ordinateur : le nom a déjà été comparé.</summary>
    public bool ServesAll { get; init; }

    /// <summary>Pilotes du dossier, une fois lus.</summary>
    public IReadOnlyList<DriverFile> Drivers { get; init; } = [];

    /// <summary>Dossiers présents d'un preset dont les packs sont déjà remplacés par leur dossier ; vide si FOG n'en copie pas.</summary>
    public static IReadOnlyList<FogModelFolder> Of(Preset preset, Func<string, string?> expand, IPlanInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return preset.Deployment?.Fog is { ModelDrivers: not null } fog && FogModelDriversPlanner.IsRequested(fog)
            ? [.. fog.ModelDrivers.Models.Where(e => e is { Enabled: true }).Select(e => (Entry: e, Folder: FogFleet.FolderOf(e, expand, inputs))).Where(f => f.Folder is not null).Select(f => new FogModelFolder(f.Entry, f.Folder!))]
            : [];
    }

    /// <summary>Lit les pilotes. Ils sont installés sur le poste par pnputil, qui refuse un pilote mal signé en x64 et en ARM64.</summary>
    public FogModelFolder Read(IPlanInputs inputs, DriverPlatform platform, DriverSignatureReader signatures, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(platform);
        return this with
        {
            Drivers = [.. DriverSet.Read(inputs, Path, recurse: true, SourceName, platform, signatures, cancellationToken).Select(d => d with { RequiresSignature = platform.Architecture != ImageArchitecture.X86 })],
        };
    }

    /// <summary>FOS copiera ce dossier sur cet ordinateur.</summary>
    public bool Serves(HardwareComputer computer)
    {
        ArgumentNullException.ThrowIfNull(computer);
        return ServesAll || FogFleet.Matches(Entry, FogFleet.NamesOf(computer));
    }

    /// <summary>
    /// Couverture d'un modèle, dossiers de FOG compris pour Windows installé. Les ordinateurs d'un modèle qui ne reçoivent pas les mêmes dossiers (types de
    /// machine de Lenovo) sont comparés à part ; chaque périphérique garde son plus mauvais résultat.
    /// </summary>
    public static ModelCoverage Cover(HardwareModel model, IReadOnlyList<CoverageImage> images, IReadOnlyList<FogModelFolder> folders)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(images);
        ArgumentNullException.ThrowIfNull(folders);
        var groups = model.Computers.GroupBy(c => string.Join('|', folders.Select((f, i) => f.Serves(c) ? i : -1).Where(i => i >= 0))).ToList();
        if (groups.TrueForAll(g => g.Key.Length == 0))
        {
            return DriverCoverage.Of(model, images);
        }

        var parts = groups.Select(g =>
        {
            var own = folders.Where(f => f.Serves(g.First())).SelectMany(f => f.Drivers).ToList();
            return DriverCoverage.Of(new HardwareModel(model.Name, [.. g]), images.Select(i => i.Image == ImageTargets.Install ? i with { Drivers = [.. i.Drivers, .. own] } : i));
        }).ToList();
        return new ModelCoverage(model, [.. images.Select((image, i) => new ImageCoverage(image.Image, [.. parts.SelectMany(p => p.Images[i].Devices)
            .GroupBy(d => d.Device.HardwareIds.FirstOrDefault() ?? d.Device.CompatibleIds[0], StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(d => d.Device.IsPresent).ThenByDescending(d => d.State).First())
            .OrderByDescending(d => d.State).ThenBy(d => d.Device.Name, StringComparer.CurrentCultureIgnoreCase)]))]);
    }
}
