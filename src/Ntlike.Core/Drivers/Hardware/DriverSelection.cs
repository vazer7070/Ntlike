using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Drivers.Hardware;

/// <summary>Pourquoi un pilote est laissé de côté.</summary>
public enum DriverSkipReason
{
    /// <summary>Aucun périphérique des listes ne l'emploie.</summary>
    NotNeeded,

    /// <summary>Le même pilote est dans une autre source.</summary>
    Duplicate,

    /// <summary>Une version plus récente reconnaît les mêmes périphériques.</summary>
    OlderVersion,
}

/// <summary>Pilote laissé de côté.</summary>
/// <param name="Driver">Pilote.</param>
/// <param name="Reason">Motif.</param>
/// <param name="ReplacedBy">Pilote gardé à sa place.</param>
public sealed record SkippedDriver(DriverFile Driver, DriverSkipReason Reason, DriverFile? ReplacedBy = null);

/// <summary>Choix des pilotes utiles : ceux d'un matériel, et le meilleur de plusieurs exemplaires.</summary>
public static class DriverSelection
{
    /// <summary>
    /// Pilotes qui ne servent à aucun ordinateur des listes dans cette image. Restent : ceux qui reconnaissent un périphérique, leurs extensions, les
    /// composants logiciels et les .inf qu'ils installent, ceux d'un bus que le relevé ne pouvait pas voir, ceux dont le .inf ne dit rien, et ceux dont
    /// le relevé ne permet pas de dire s'ils servent.
    /// </summary>
    /// <param name="drivers">Pilotes.</param>
    /// <param name="computers">Ordinateurs des listes ; sans aucun où l'image s'installe, rien n'est laissé de côté.</param>
    /// <param name="image">Image.</param>
    /// <param name="architecture">Architecture de l'image ; <see cref="ImageArchitecture.Unknown"/> : tous les ordinateurs comptent.</param>
    public static IReadOnlyList<SkippedDriver> NotNeeded(
        IReadOnlyList<DriverFile> drivers, IEnumerable<HardwareComputer> computers, ImageTargets image, ImageArchitecture architecture = ImageArchitecture.Unknown)
    {
        ArgumentNullException.ThrowIfNull(drivers);
        ArgumentNullException.ThrowIfNull(computers);
        var all = computers.Where(c => c.Accepts(architecture)).ToList();
        if (all.Count == 0)
        {
            return [];
        }

        var devices = all.SelectMany(c => c.Devices).ToList();
        var needed = new DeviceMatcher(DriverCoverage.Relevant(devices, image));
        var unknown = new DeviceMatcher(image == ImageTargets.Install ? [] : devices.Where(d => d.NeedsDriver && d.IsKindUnknown));

        // Un bus placé derrière un pilote (son, composants logiciels) manque à un relevé fait avant l'installation de ce pilote : toujours dans Windows PE,
        // et dans Windows quand un périphérique attend encore le sien (code 1 ou 28).
        bool Hides(HardwareComputer computer, string bus) => computer.Origin == HardwareOrigin.WinPE
            || computer.Devices.Any(d => d is { IsPresent: true, Problem: 1 or 28 } && d.NeedsDriver)
            || !computer.Devices.Any(d => d.AllIds.Any(i => DeviceIds.Bus(i).Equals(bus, StringComparison.OrdinalIgnoreCase)));
        var hiddenBuses = image != ImageTargets.Install ? [] : drivers.SelectMany(d => d.Ids).Where(DeviceIds.IsBehindDriver).Select(DeviceIds.Bus)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(b => all.Any(c => Hides(c, b)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool IsUseful(DriverFile driver) => !driver.HasModels
            || needed.MayNeed(driver)
            || (HardwareDevice.IsBootClass(driver.Info.Class) && unknown.MayNeed(driver))
            || (driver.Models.Count > 0 && driver.Ids.All(i => hiddenBuses.Contains(DeviceIds.Bus(i)) && !i.StartsWith(@"SWC\", StringComparison.OrdinalIgnoreCase)));

        var kept = drivers.Where(IsUseful).ToHashSet(ReferenceEqualityComparer.Instance);
        for (var added = true; added;)
        {
            added = false;
            var components = drivers.Where(kept.Contains).SelectMany(d => d.ComponentIds).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var copied = drivers.Where(kept.Contains).SelectMany(d => d.CopiedInfs.Select(i => WinPath.Combine(WinPath.GetDirectoryName(d.Path) ?? string.Empty, i))).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var driver in drivers.Where(d => !kept.Contains(d) && (d.Ids.Any(components.Contains) || copied.Contains(d.Path))))
            {
                added |= kept.Add(driver);
            }
        }

        return [.. drivers.Where(d => !kept.Contains(d)).Select(d => new SkippedDriver(d, DriverSkipReason.NotNeeded))];
    }

    /// <summary>
    /// Exemplaires en trop d'un même pilote (nom du .inf, éditeur et classe). Une version plus ancienne n'est écartée que si la plus récente reconnaît
    /// au moins les mêmes identifiants : sinon un ancien modèle resterait sans pilote.
    /// </summary>
    public static IReadOnlyList<SkippedDriver> Duplicates(IReadOnlyList<DriverFile> drivers)
    {
        ArgumentNullException.ThrowIfNull(drivers);
        var skipped = new List<SkippedDriver>();
        foreach (var group in drivers.Where(d => d.Info.IsReadable && d.Models.Count > 0)
                     .GroupBy(d => $"{d.FileName}|{d.Info.Provider}|{d.Info.Class}|{d.Info.ExtensionId}".ToUpperInvariant())
                     .Where(g => g.Count() > 1))
        {
            // Un pilote mal signé ne remplace jamais un pilote bien signé, même plus récent.
            var ordered = group
                .OrderByDescending(d => d.Signature?.IsValid != false)
                .ThenByDescending(d => d.Date ?? DateOnly.MinValue)
                .ThenByDescending(d => d.Info.DriverVersion, Comparer<string?>.Create(InfDates.CompareVersions))
                .ToList();
            var kept = new List<(DriverFile Driver, HashSet<string> Ids)>();
            foreach (var driver in ordered)
            {
                var replacement = kept.Find(k => driver.Ids.All(k.Ids.Contains));
                if (replacement.Driver is null)
                {
                    kept.Add((driver, new HashSet<string>(driver.Ids, StringComparer.OrdinalIgnoreCase)));
                    continue;
                }

                var isSame = replacement.Driver.Date == driver.Date && InfDates.CompareVersions(replacement.Driver.Info.DriverVersion, driver.Info.DriverVersion) == 0;
                skipped.Add(new SkippedDriver(driver, isSame ? DriverSkipReason.Duplicate : DriverSkipReason.OlderVersion, replacement.Driver));
            }
        }

        return skipped;
    }

    /// <summary>
    /// Taille des pilotes laissés de côté : fichiers de leurs dossiers, sauf ceux qu'un pilote gardé partage.
    /// </summary>
    public static long SizeOf(IPlanInputs inputs, IEnumerable<DriverFile> skipped, IEnumerable<DriverFile> kept)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(skipped);
        ArgumentNullException.ThrowIfNull(kept);
        static string Folder(DriverFile driver) => WinPath.GetDirectoryName(driver.Path) ?? string.Empty;
        var used = kept.Select(Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folders = skipped.Select(Folder).Where(f => !used.Contains(f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var counted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var size = 0L;
        foreach (var file in folders.SelectMany(f => inputs.EnumerateFiles(f, "*", recurse: true)))
        {
            // Un fichier revient au dossier de pilote le plus proche : celui d'un pilote gardé n'est pas compté.
            if (counted.Add(file) && !used.Contains(NearestDriver(file)))
            {
                size += inputs.GetFileSize(file) ?? 0;
            }
        }

        return size;

        string NearestDriver(string file)
        {
            var folder = WinPath.GetDirectoryName(file) ?? string.Empty;
            while (!folders.Contains(folder) && !used.Contains(folder) && WinPath.GetDirectoryName(folder) is { Length: > 0 } parent && parent.Length < folder.Length)
            {
                folder = parent;
            }

            return folder;
        }
    }
}

/// <summary>Périphériques à servir, rangés par identifiant et, faute d'identifiants complets, par instance.</summary>
internal sealed class DeviceMatcher
{
    private readonly HashSet<string> _ids;
    private readonly List<(string Bus, string[] Fields)> _instances;

    public DeviceMatcher(IEnumerable<HardwareDevice> devices)
    {
        var all = devices.ToList();
        _ids = new HashSet<string>(all.SelectMany(d => d.AllIds), StringComparer.OrdinalIgnoreCase);
        _instances = [.. all.Where(d => d is { AreIdsDerived: true, InstanceId: not null }).DistinctBy(d => d.HardwareIds.FirstOrDefault() ?? d.InstanceId).Select(d => (DeviceIds.Bus(d.InstanceId!), DeviceIds.FieldsOf(d.InstanceId!)))];
    }

    /// <summary>Le pilote reconnaît l'un des périphériques, ou rien ne dit le contraire.</summary>
    public bool MayNeed(DriverFile driver) => driver.Ids.Any(i => _ids.Contains(i) || _instances.Exists(d => DeviceIds.MayServe(d.Fields, d.Bus, i)));
}
