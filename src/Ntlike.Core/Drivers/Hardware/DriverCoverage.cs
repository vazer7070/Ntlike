using Ntlike.Core.Drivers.Signing;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Drivers.Hardware;

/// <summary>Ce qu'un périphérique recevra.</summary>
public enum DriverCoverageState
{
    /// <summary>Un pilote ajouté le reconnaît, et Windows le choisira.</summary>
    Covered,

    /// <summary>Un pilote de Windows le reconnaît.</summary>
    Windows,

    /// <summary>Seul un pilote générique de Windows le reconnaît (affichage de base, son sans les fonctions du constructeur).</summary>
    Generic,

    /// <summary>Aucun pilote ajouté ; ceux de Windows ne sont pas connus faute d'image, ou les identifiants du relevé sont incomplets.</summary>
    Unknown,

    /// <summary>Aucun pilote.</summary>
    Missing,
}

/// <summary>Pilote qui reconnaît un périphérique, et son rang.</summary>
public sealed record DriverMatch
{
    /// <summary>Nom du .inf.</summary>
    public required string InfName { get; init; }

    /// <summary>Rang <c>0xSSGGTHHH</c> (signature, fonction, identifiant) ; le plus faible gagne.</summary>
    public required uint Rank { get; init; }

    /// <summary>Identifiant commun au périphérique et au pilote.</summary>
    public required string Id { get; init; }

    /// <summary>Source du pilote ; « Windows » pour un pilote fourni avec lui.</summary>
    public required string Source { get; init; }

    /// <summary>Chemin du .inf dans sa source ; null pour un pilote déjà dans l'image.</summary>
    public string? Path { get; init; }

    public string? Provider { get; init; }

    public string? Version { get; init; }

    public DateOnly? Date { get; init; }

    public DriverSignature? Signature { get; init; }

    /// <summary>Classe.</summary>
    public string? Class { get; init; }

    /// <summary>Fourni avec Windows.</summary>
    public bool IsInbox { get; init; }
}

/// <summary>Couverture d'un périphérique.</summary>
/// <param name="Device">Périphérique.</param>
/// <param name="State">Résultat.</param>
/// <param name="Best">Pilote que Windows choisira.</param>
/// <param name="Others">Autres pilotes qui le reconnaissent, du meilleur au moins bon.</param>
/// <param name="Extensions">Extensions qui s'y ajoutent.</param>
public sealed record DeviceCoverage(HardwareDevice Device, DriverCoverageState State, DriverMatch? Best, IReadOnlyList<DriverMatch> Others, IReadOnlyList<DriverMatch> Extensions)
{
    /// <summary>Pilotes qui conviendraient, mais que DISM refuse faute de signature valide.</summary>
    public IReadOnlyList<DriverMatch> Refused { get; init; } = [];

    /// <summary>Il manque quelque chose, ou rien ne le prouve.</summary>
    public bool IsOpen => State is DriverCoverageState.Missing or DriverCoverageState.Unknown;

    /// <summary>Il manque quelque chose, ou seul un pilote générique le sert.</summary>
    public bool NeedsAttention => IsOpen || State == DriverCoverageState.Generic;
}

/// <summary>Couverture d'un modèle dans une image.</summary>
/// <param name="Image">Image concernée (<see cref="ImageTargets.Install"/> = Windows installé).</param>
/// <param name="Devices">Périphériques qui attendent un pilote ; dans une image de démarrage, stockage et réseau seulement.</param>
public sealed record ImageCoverage(ImageTargets Image, IReadOnlyList<DeviceCoverage> Devices)
{
    private IEnumerable<DeviceCoverage> Present => Devices.Where(d => d.Device.IsPresent);

    /// <summary>Tous les périphériques branchés ont le pilote qu'il leur faut.</summary>
    public bool IsComplete => Devices.Count > 0 && Present.All(d => !d.NeedsAttention);

    /// <summary>Périphériques branchés sans pilote.</summary>
    public IReadOnlyList<DeviceCoverage> Missing => [.. Present.Where(d => d.State == DriverCoverageState.Missing)];

    /// <summary>Périphériques branchés dont le pilote de Windows reste à vérifier.</summary>
    public IReadOnlyList<DeviceCoverage> Unknown => [.. Present.Where(d => d.State == DriverCoverageState.Unknown)];

    /// <summary>Périphériques branchés que seul un pilote générique sert.</summary>
    public IReadOnlyList<DeviceCoverage> Generic => [.. Present.Where(d => d.State == DriverCoverageState.Generic)];

    public bool IsBootImage => Image != ImageTargets.Install;
}

/// <summary>Couverture d'un modèle.</summary>
/// <param name="Model">Modèle.</param>
/// <param name="Images">Une entrée par image demandée.</param>
public sealed record ModelCoverage(HardwareModel Model, IReadOnlyList<ImageCoverage> Images)
{
    public bool IsComplete => Images.Count > 0 && Images.All(i => i.IsComplete);

    public int MissingCount => Images.SelectMany(i => i.Missing).Select(d => d.Device.MainId).Distinct(StringComparer.OrdinalIgnoreCase).Count();

    public int UnknownCount => Images.SelectMany(i => i.Unknown).Select(d => d.Device.MainId).Distinct(StringComparer.OrdinalIgnoreCase).Count();
}

/// <summary>Ce qu'une image recevra.</summary>
/// <param name="Image">Image.</param>
/// <param name="Drivers">Pilotes ajoutés.</param>
/// <param name="Database">Base de pilotes de l'image ; null si elle n'est pas connue.</param>
public sealed record CoverageImage(ImageTargets Image, IReadOnlyList<DriverFile> Drivers, DriverDatabase? Database)
{
    /// <summary>Un pilote mal signé n'y entre pas.</summary>
    public bool RefusesUnsigned { get; init; }
}

/// <summary>
/// Choisit, comme Windows, le pilote de chaque périphérique : rang (signature, score de fonction, identifiant), puis date, puis version.
/// </summary>
/// <remarks>Sources : « How Windows Ranks Driver Packages », « Identifier Score », « Overview of the Driver Package Selection Process » (learn.microsoft.com).</remarks>
public static class DriverCoverage
{
    private const uint Unsigned = 0x80000000;

    /// <summary>Couverture d'un modèle dans plusieurs images.</summary>
    public static ModelCoverage Of(HardwareModel model, IEnumerable<CoverageImage> images)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(images);
        return new ModelCoverage(model, [.. images.Select(i => new ImageCoverage(i.Image, Devices(model.Devices, i)))]);
    }

    /// <summary>Périphériques que cette image doit savoir piloter.</summary>
    public static IEnumerable<HardwareDevice> Relevant(IEnumerable<HardwareDevice> devices, ImageTargets image)
    {
        ArgumentNullException.ThrowIfNull(devices);
        return devices.Where(d => d.NeedsDriver && (image == ImageTargets.Install || d.IsStorage || d.IsNetwork));
    }

    private static IReadOnlyList<DeviceCoverage> Devices(IEnumerable<HardwareDevice> devices, CoverageImage image)
    {
        var index = new DriverIndex(image.Drivers);
        var all = devices.ToList();
        var relevant = Relevant(all, image.Image).Select(d => Cover(d, index, image.Database, image.RefusesUnsigned));

        // Un périphérique que le relevé ne sait pas nommer compte dans une image de démarrage si son pilote est de stockage ou de réseau.
        var unknown = image.Image == ImageTargets.Install ? [] : all.Where(d => d is { IsKindUnknown: true, NeedsDriver: true, IsStorage: false, IsNetwork: false })
            .Select(d => Cover(d, index, image.Database, image.RefusesUnsigned))
            .Where(c => HardwareDevice.IsBootClass((c.Best ?? c.Refused.FirstOrDefault())?.Class));
        return [.. relevant.Concat(unknown).OrderByDescending(c => c.State).ThenBy(c => c.Device.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Couverture d'un périphérique.</summary>
    internal static DeviceCoverage Cover(HardwareDevice device, DriverIndex index, DriverDatabase? database, bool refusesUnsigned = false)
    {
        var candidates = new List<DriverMatch>();
        var extensions = new List<(string Key, DriverMatch Match)>();
        var refused = new List<DriverMatch>();
        foreach (var (file, matches) in index.Find(device))
        {
            var match = matches.MinBy(m => m.Rank)!;
            if ((refusesUnsigned || file.RequiresSignature) && file.Signature?.IsValid == false)
            {
                refused.Add(match);
            }
            else if (file.Info.IsExtension)
            {
                extensions.Add((file.Info.ExtensionId ?? file.Path, match));
            }
            else
            {
                candidates.Add(match);
            }
        }

        if (database is not null)
        {
            AddDatabase(device, database, candidates, extensions);
        }

        candidates.Sort(Compare);
        var inUse = candidates.Count == 0 && database is not null && device.AreIdsDerived ? InUse(device, database) : null;
        var best = candidates.FirstOrDefault() ?? inUse;

        // Sans ses identifiants de classe, rien ne prouve qu'un pilote de Windows ne sert pas ce périphérique.
        var state = best is null ? (database is null || device.AreIdsDerived ? DriverCoverageState.Unknown : DriverCoverageState.Missing)
            : !best.IsInbox ? DriverCoverageState.Covered
            : IsGeneric(best.Id) || (inUse is not null && GenericInfs.Contains(inUse.InfName)) ? DriverCoverageState.Generic
            : DriverCoverageState.Windows;

        // D'une même extension (ExtensionId), Windows n'installe que la plus récente.
        var kept = extensions.GroupBy(e => e.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.Select(e => e.Match).Order(Comparer<DriverMatch>.Create(CompareAge)).First());
        return new DeviceCoverage(device, state, best, [.. candidates.Skip(1)], [.. kept]) { Refused = refused };
    }

    /// <summary>Rang, puis date la plus récente, puis version la plus haute.</summary>
    public static int Compare(DriverMatch left, DriverMatch right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        var rank = left.Rank.CompareTo(right.Rank);
        return rank != 0 ? rank : CompareAge(left, right);
    }

    /// <summary>
    /// Score d'identifiant : type de correspondance (0 matériel-matériel, 1 matériel-compatible, 2 compatible-matériel, 3 compatible-compatible) et place
    /// dans la liste du périphérique ; pour le dernier type, la place dans celle du .inf compte pour 256.
    /// </summary>
    internal static uint IdentifierScore(bool isDeviceHardwareId, int devicePosition, bool isInfHardwareId, int infPosition) => (isDeviceHardwareId, isInfHardwareId) switch
    {
        (true, true) => (uint)Math.Min(devicePosition, 0xFFF),
        (true, false) => 0x1000 + (uint)Math.Min(devicePosition, 0xFFF),
        (false, true) => 0x2000 + (uint)Math.Min(devicePosition, 0xFFF),
        _ => 0x3000 + (uint)Math.Min(devicePosition + (infPosition * 0x100), 0xFFF),
    };

    internal static uint Rank(int featureScore, uint identifierScore, bool isSigned) => (isSigned ? 0 : Unsigned) | ((uint)featureScore << 16) | identifierScore;

    /// <summary>Les mêmes, pour un relevé qui ne donne que leur nom.</summary>
    private static readonly HashSet<string> GenericInfs = new(StringComparer.OrdinalIgnoreCase) { "display.inf", "hdaudio.inf" };

    /// <summary>
    /// Pilote que l'ordinateur relevé emploie, quand il est fourni avec cette image : sans identifiants complets, il répond à leur place. Son rang est celui
    /// d'une correspondance de classe.
    /// </summary>
    private static DriverMatch? InUse(HardwareDevice device, DriverDatabase database) => device.DriverInf is { } inf && database.DriverOf(inf) is { IsInbox: true } driver
        ? new DriverMatch
        {
            InfName = driver.InfName,
            Rank = Rank(InfModels.DefaultFeatureScore, IdentifierScore(false, 0, true, 0), isSigned: true),
            Id = device.MainId ?? string.Empty,
            Source = "Windows",
            Provider = driver.Provider,
            Version = driver.Version,
            Date = driver.Date,
            Class = driver.ClassName,
            IsInbox = true,
        }
        : null;

    /// <summary>
    /// Pilotes de classe qui ne donnent qu'un service minimal : affichage de base, son sans les fonctions du constructeur, réseau sans modèle. Pour le
    /// stockage, l'USB ou les claviers, le pilote de classe est le bon.
    /// </summary>
    private static bool IsGeneric(string id) =>
        DeviceIds.IsClassLevel(id) && (id.StartsWith(@"PCI\CC_03", StringComparison.OrdinalIgnoreCase) || id.StartsWith(@"PCI\CC_02", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith(@"HDAUDIO\", StringComparison.OrdinalIgnoreCase));

    private static int CompareAge(DriverMatch left, DriverMatch right)
    {
        var date = (right.Date ?? DateOnly.MinValue).CompareTo(left.Date ?? DateOnly.MinValue);
        return date != 0 ? date : InfDates.CompareVersions(right.Version, left.Version);
    }

    private static void AddDatabase(HardwareDevice device, DriverDatabase database, List<DriverMatch> candidates, List<(string, DriverMatch)> extensions)
    {
        var found = new Dictionary<string, DriverMatch>(StringComparer.OrdinalIgnoreCase);
        void Add(IReadOnlyList<string> ids, bool isHardware)
        {
            for (var i = 0; i < ids.Count; i++)
            {
                foreach (var match in database.Find(ids[i]))
                {
                    var rank = Rank(match.FeatureScore, IdentifierScore(isHardware, i, match.IsHardwareId, match.Position), isSigned: true);
                    if (found.TryGetValue(match.InfName, out var known) && known.Rank <= rank)
                    {
                        continue;
                    }

                    var driver = database.DriverOf(match.InfName);
                    var isInbox = driver?.IsInbox ?? !match.InfName.StartsWith("oem", StringComparison.OrdinalIgnoreCase);
                    found[match.InfName] = new DriverMatch
                    {
                        InfName = driver?.InfName ?? match.InfName,
                        Rank = rank,
                        Id = ids[i],
                        Source = isInbox ? "Windows" : "Image",
                        Provider = driver?.Provider,
                        Version = driver?.Version,
                        Date = driver?.Date,
                        Class = driver?.ClassName,
                        IsInbox = isInbox,
                    };
                }
            }
        }

        Add(device.HardwareIds, isHardware: true);
        Add(device.CompatibleIds, isHardware: false);
        foreach (var (inf, match) in found)
        {
            if (string.Equals(database.DriverOf(inf)?.ClassName, "Extension", StringComparison.OrdinalIgnoreCase))
            {
                extensions.Add((inf, match));
            }
            else
            {
                candidates.Add(match);
            }
        }
    }
}

/// <summary>Pilotes rangés par identifiant.</summary>
internal sealed class DriverIndex
{
    private readonly Dictionary<string, List<(DriverFile File, InfModel Model, bool IsHardwareId, int Position)>> _ids = new(StringComparer.OrdinalIgnoreCase);

    public DriverIndex(IEnumerable<DriverFile> files)
    {
        foreach (var file in files)
        {
            foreach (var model in file.Models)
            {
                Add(model.HardwareId, file, model, true, 0);
                for (var i = 0; i < model.CompatibleIds.Count; i++)
                {
                    Add(model.CompatibleIds[i], file, model, false, i);
                }
            }
        }
    }

    /// <summary>Pilotes qui reconnaissent un périphérique, avec toutes leurs correspondances.</summary>
    public IEnumerable<(DriverFile File, IReadOnlyList<DriverMatch> Matches)> Find(HardwareDevice device) =>
        Matches(device.HardwareIds, true).Concat(Matches(device.CompatibleIds, false))
            .GroupBy(m => m.File, ReferenceEqualityComparer.Instance)
            .Select(g => (g.First().File, (IReadOnlyList<DriverMatch>)[.. g.Select(m => m.Match)]));

    private IEnumerable<(DriverFile File, DriverMatch Match)> Matches(IReadOnlyList<string> ids, bool isHardware)
    {
        for (var i = 0; i < ids.Count; i++)
        {
            foreach (var (file, model, isInfHardware, position) in _ids.GetValueOrDefault(ids[i]) ?? [])
            {
                yield return (file, new DriverMatch
                {
                    InfName = file.FileName,
                    Rank = DriverCoverage.Rank(model.FeatureScore, DriverCoverage.IdentifierScore(isHardware, i, isInfHardware, position), file.Signature?.IsValid != false),
                    Id = ids[i],
                    Source = file.Source,
                    Path = file.Path,
                    Provider = file.Info.Provider,
                    Version = file.Info.DriverVersion,
                    Date = file.Date,
                    Class = file.Info.Class,
                    Signature = file.Signature,
                });
            }
        }
    }

    private void Add(string id, DriverFile file, InfModel model, bool isHardwareId, int position)
    {
        if (id.Length == 0)
        {
            return;
        }

        if (!_ids.TryGetValue(id, out var list))
        {
            _ids[id] = list = [];
        }

        list.Add((file, model, isHardwareId, position));
    }
}
