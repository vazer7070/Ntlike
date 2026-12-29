using Ntlike.Core.Components;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Drivers.Signing;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Drivers.Hardware;

/// <summary>Source de pilotes à examiner.</summary>
/// <param name="Path">Dossier ou fichier .inf, développé ; null s'il ne peut pas l'être.</param>
/// <param name="Label">Nom à montrer.</param>
public sealed record CoverageSource(string? Path, string Label)
{
    public bool Recurse { get; init; } = true;

    public ImageTargets Targets { get; init; } = ImageTargets.Install;

    /// <summary>Seulement les pilotes du matériel.</summary>
    public bool OnlyForHardware { get; init; }
}

/// <summary>Ce que la couverture compare.</summary>
public sealed record CoverageRequest
{
    public required HardwareList Hardware { get; init; }

    public required DriverPlatform Platform { get; init; }

    public IReadOnlyList<CoverageSource> Sources { get; init; } = [];

    /// <summary>Bases de pilotes connues, par image ; une image absente donne « à vérifier ».</summary>
    public IReadOnlyDictionary<ImageTargets, DriverDatabase> Databases { get; init; } = new Dictionary<ImageTargets, DriverDatabase>();

    /// <summary>Images à examiner.</summary>
    public IReadOnlyList<ImageTargets> Images { get; init; } = PresetCoverage.AllImages;

    /// <summary>
    /// Un pilote mal signé est refusé par DISM. Faux avec <c>/ForceUnsigned</c>, qui ne vaut que pour x64 : une image ARM64 le refuse toujours, une image x86
    /// l'accepte.
    /// </summary>
    public bool RefusesUnsigned { get; init; } = true;

    /// <summary>
    /// Architecture de l'image : les ordinateurs où elle ne s'installe pas sont laissés de côté. <see cref="ImageArchitecture.Unknown"/> sans image : tous
    /// comptent.
    /// </summary>
    public ImageArchitecture ImageArchitecture { get; init; }

    /// <summary>Une liste n'a pas pu être lue : la construction ajoute alors tous les pilotes, sans trier.</summary>
    public bool HasUnreadableHardware { get; init; }

    /// <summary>Dossiers que FOS copie selon le modèle, après l'image.</summary>
    public IReadOnlyList<FogModelFolder> ModelFolders { get; init; } = [];
}

/// <summary>Couverture de tous les modèles d'une liste, et pilotes lus pour l'établir.</summary>
/// <param name="Models">Un élément par modèle.</param>
/// <param name="Drivers">Pilotes de chaque image, dans l'ordre des sources.</param>
/// <param name="Skipped">Pilotes que les filtres laissent de côté, par image.</param>
public sealed record PresetCoverage(
    IReadOnlyList<ModelCoverage> Models, IReadOnlyDictionary<ImageTargets, IReadOnlyList<DriverFile>> Drivers, IReadOnlyDictionary<ImageTargets, IReadOnlyList<SkippedDriver>> Skipped)
{
    /// <summary>Windows installé, puis les images de démarrage.</summary>
    public static IReadOnlyList<ImageTargets> AllImages { get; } = [ImageTargets.Install, ImageTargets.BootSetup, ImageTargets.BootWinPE, ImageTargets.WinRE];

    /// <summary>Nom court d'une image.</summary>
    public static string NameOf(ImageTargets image) => image switch
    {
        ImageTargets.Install => "Windows installé",
        ImageTargets.BootSetup => "boot.wim 2",
        ImageTargets.BootWinPE => "boot.wim 1",
        ImageTargets.WinRE => "WinRE",
        _ => image.ToString(),
    };

    /// <summary>État d'une image pour un modèle, en quelques mots.</summary>
    public static string TextOf(ImageCoverage coverage)
    {
        ArgumentNullException.ThrowIfNull(coverage);
        static string Many(int count, string text) => $"{count} {text}";
        var (missing, unknown, generic) = (coverage.Missing.Count, coverage.Unknown.Count, coverage.Generic.Count);
        return coverage.Devices.Count == 0 ? "Aucun périphérique"
            : missing > 0 ? Many(missing, "sans pilote") + (unknown > 0 ? ", " + Many(unknown, "à vérifier") : string.Empty)
            : unknown > 0 ? Many(unknown, "à vérifier")
            : generic > 0 ? Many(generic, generic > 1 ? "pilotes génériques" : "pilote générique")
            : "Complet";
    }

    /// <summary>État d'un périphérique, en un mot ou deux.</summary>
    public static string TextOf(DriverCoverageState state) => state switch
    {
        DriverCoverageState.Covered => "Pilote ajouté",
        DriverCoverageState.Windows => "Pilote de Windows",
        DriverCoverageState.Generic => "Pilote générique",
        DriverCoverageState.Unknown => "À vérifier",
        _ => "Sans pilote",
    };

    /// <summary>Développe les chemins d'un preset comme la planification ; null = jeton sans valeur.</summary>
    public static Func<string, string?> ExpanderOf(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return path => PlanningSupport.ExpandPath(context, path, out _);
    }

    /// <summary>
    /// Sources d'un preset dont les packs sont déjà remplacés par leur dossier. Chacune ne vise que les images que la construction traite, ou celle que le
    /// kit réseau prépare.
    /// </summary>
    /// <param name="preset">Preset.</param>
    /// <param name="expand">Développe un chemin ; null = jeton sans valeur.</param>
    public static IReadOnlyList<CoverageSource> SourcesOf(Preset preset, Func<string, string?> expand)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(expand);
        var boot = preset.BootImage is { Enabled: true } enabled ? enabled : null;
        var processed = ImageTargets.Install
            | (preset.BootImage?.ServiceWinRE == true ? ImageTargets.WinRE : ImageTargets.None)
            | (boot?.ProcessSetup == true ? ImageTargets.BootSetup : ImageTargets.None)
            | (boot?.ProcessWinPE == true || preset.Deployment?.Network is { Enabled: true, KitImageSource: not NetworkKitImageSource.None } ? ImageTargets.BootWinPE : ImageTargets.None);
        return [.. (preset.Drivers?.Sources ?? []).Where(s => s is { Enabled: true } && !string.IsNullOrWhiteSpace(s.Path)).Select(s => new CoverageSource(expand(s.Path), string.IsNullOrWhiteSpace(s.Label) ? s.Path.Trim() : s.Label.Trim())
        {
            Recurse = s.Recurse,
            Targets = s.Targets & processed,
            OnlyForHardware = s.OnlyForHardware,
        })];
    }

    /// <summary>Base d'une image après les retraits du preset.</summary>
    public static DriverDatabase AfterRemovals(DriverDatabase database, Preset preset, ImageTargets image)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(preset);
        if (preset.Drivers is null || (preset.Drivers.RemoveDriverTargets & image) == ImageTargets.None)
        {
            return database;
        }

        var kept = EffectiveRemovals.Of(preset).Preset.Drivers;
        var added = RemovalPatterns.Parse(kept.RemoveDrivers);
        var inbox = RemovalPatterns.Parse(kept.RemoveInboxDrivers);
        return added.IsEmpty && inbox.IsEmpty ? database : database.Without(d => d.IsInbox ? inbox.Match(d.InfName) is not null : added.Match(d.PublishedName, d.InfName) is not null);
    }

    /// <summary>Compare les listes de matériel à ce que chaque image recevra.</summary>
    public static PresetCoverage Of(CoverageRequest request, IPlanInputs inputs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(inputs);
        var signatures = new DriverSignatureReader(inputs);
        var read = new Dictionary<(string, bool, bool), IReadOnlyList<DriverFile>>();
        var drivers = new Dictionary<ImageTargets, IReadOnlyList<DriverFile>>();
        var skipped = new Dictionary<ImageTargets, IReadOnlyList<SkippedDriver>>();
        var images = new List<CoverageImage>();
        foreach (var image in request.Images)
        {
            var found = new List<DriverFile>();
            var left = new List<SkippedDriver>();

            // Un Windows PE se présente comme un poste de travail, même sur le support d'un serveur.
            var platform = image == ImageTargets.Install ? request.Platform : request.Platform with { ProductType = 1 };
            foreach (var source in request.Sources.Where(s => s.Path is not null && s.Targets.HasFlag(image)))
            {
                var key = (source.Path!, source.Recurse, image == ImageTargets.Install);
                if (!read.TryGetValue(key, out var files))
                {
                    files = read[key] = DriverSet.Read(inputs, source.Path!, source.Recurse, source.Label, platform, signatures, cancellationToken);
                }

                var unused = source.OnlyForHardware && !request.HasUnreadableHardware ? DriverSelection.NotNeeded(files, request.Hardware.Computers, image, request.ImageArchitecture) : [];
                left.AddRange(unused);
                found.AddRange(files.Except(unused.Select(u => u.Driver), ReferenceEqualityComparer.Instance).Cast<DriverFile>());
            }

            drivers[image] = found;
            skipped[image] = left;
            images.Add(new CoverageImage(image, found, request.Databases.GetValueOrDefault(image)) { RefusesUnsigned = Refuses(request) });
        }

        cancellationToken.ThrowIfCancellationRequested();
        var folders = request.Images.Contains(ImageTargets.Install) ? request.ModelFolders.Select(f => f.Read(inputs, request.Platform, signatures, cancellationToken)).ToList() : [];
        return new PresetCoverage([.. request.Hardware.For(request.ImageArchitecture).Models().Select(m => FogModelFolder.Cover(m, images, folders))], drivers, skipped);
    }

    private static bool Refuses(CoverageRequest request) => request.Platform.Architecture switch
    {
        ImageArchitecture.X86 => false,
        ImageArchitecture.Arm64 => true,
        _ => request.RefusesUnsigned,
    };
}
