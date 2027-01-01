using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Drivers.Signing;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Périphériques montrés pour un modèle.</summary>
public enum DeviceFilter
{
    /// <summary>Sans pilote, à vérifier, ou servi par un pilote générique.</summary>
    Open,

    All,

    /// <summary>Périphériques qui ne sont plus branchés.</summary>
    Hidden,
}

/// <summary>État d'une image pour un modèle.</summary>
/// <param name="Text">« Complet », « 2 sans pilote ».</param>
/// <param name="Severity">Null si rien ne manque.</param>
public sealed record CoverageCell(string Text, IssueSeverity? Severity)
{
    public string? Glyph => Severity is { } severity ? IssueLine.GlyphFor(severity) : null;

    internal static CoverageCell Of(ImageCoverage coverage) => new(
        PresetCoverage.TextOf(coverage), coverage.Missing.Count > 0 ? IssueSeverity.Warning : coverage.Unknown.Count + coverage.Generic.Count > 0 ? IssueSeverity.Info : null);
}

/// <summary>Modèle d'ordinateur importé et ce que chaque image contient pour lui.</summary>
public sealed class DriverModelRow
{
    internal DriverModelRow(ModelCoverage coverage, Preset preset)
    {
        Coverage = coverage;
        var cells = coverage.Images.ToDictionary(i => i.Image, CoverageCell.Of);
        (Windows, Setup, WinPE, WinRE) = (cells[ImageTargets.Install], cells[ImageTargets.BootSetup], cells[ImageTargets.BootWinPE], cells[ImageTargets.WinRE]);
        Computers = string.Join("\n", coverage.Model.Computers.Select(c => string.Join(" · ", new[] { c.Name, c.SerialNumber, c.Sku }.Where(t => !string.IsNullOrWhiteSpace(t)))).Where(t => t.Length > 0).Take(20));
        var targets = coverage.Model.Computers.SelectMany(c => HardwareDiskTarget.Of(preset, c).Select(t => (t.Decision.Number, Text: t.Describe(c)))).ToList();
        Disks = string.Join("\n", targets.Select(t => t.Text).Distinct(StringComparer.Ordinal)) is { Length: > 0 } disks ? disks : null;
        IsDiskKnown = targets.All(t => t.Number is not null);
        IsPartial = coverage.Model.IsPartial;
    }

    internal ModelCoverage Coverage { get; }

    public string Name => Coverage.Model.Name;

    public int Count => Coverage.Model.Computers.Count;

    /// <summary>Nom, numéro de série et référence des postes (infobulle).</summary>
    public string? Computers { get; }

    public CoverageCell Windows { get; }

    /// <summary>boot.wim, image 2 : installation.</summary>
    public CoverageCell Setup { get; }

    /// <summary>boot.wim, image 1 : Windows PE.</summary>
    public CoverageCell WinPE { get; }

    public CoverageCell WinRE { get; }

    public bool IsComplete => Coverage.IsComplete;

    /// <summary>Disque que chaque déploiement du preset effacerait, une ligne chacun ; null si aucun n'en efface.</summary>
    public string? Disks { get; }

    /// <summary>La règle désigne un disque sur chaque poste.</summary>
    public bool IsDiskKnown { get; }

    /// <summary>Relevé fait depuis Windows PE, qui ne voit pas tout.</summary>
    public bool IsPartial { get; }
}

/// <summary>Périphérique d'un modèle et pilote que Windows lui choisirait.</summary>
public sealed class DriverDeviceRow
{
    internal DriverDeviceRow(IReadOnlyList<(ImageTargets Image, DeviceCoverage Coverage)> images)
    {
        Coverage = images[0].Coverage;
        Images = string.Join(", ", images.Select(i => PresetCoverage.NameOf(i.Image)));
        OpenImages = images.Where(i => i.Coverage.NeedsAttention).Aggregate(ImageTargets.None, (all, i) => all | i.Image);
        var device = Coverage.Device;
        Class = DriverClassLabels.For(device.Class);
        var refused = Coverage.Best is null && Coverage.Refused.Count > 0 ? Coverage.Refused[0] : null;
        State = refused is null ? PresetCoverage.TextOf(Coverage.State) : "Signature refusée";
        var driver = Coverage.Best ?? refused;
        Driver = driver?.InfName;
        Version = driver?.Version;
        Date = driver?.Date is { } date ? UpdateDate(date) : null;
        Signature = driver?.Signature?.Text ?? (driver?.IsInbox == true ? DriverSignature.TextOf(DriverSignatureKind.Microsoft) : null);
        Details = string.Join("\n", Lines(device, driver));
    }

    internal DeviceCoverage Coverage { get; }

    /// <summary>Images où il manque un pilote, ou qui n'en ont qu'un générique.</summary>
    internal ImageTargets OpenImages { get; }

    public string Name => Coverage.Device.DisplayName;

    public string Class { get; }

    public string? Id => Coverage.Device.MainId;

    public string State { get; }

    public IssueSeverity? Severity => Coverage.State switch
    {
        DriverCoverageState.Missing => IssueSeverity.Warning,
        DriverCoverageState.Unknown or DriverCoverageState.Generic => IssueSeverity.Info,
        _ => null,
    };

    public string? Glyph => Severity is { } severity ? IssueLine.GlyphFor(severity) : null;

    public string? Driver { get; }

    public string? Version { get; }

    /// <summary>Ordre de la colonne : les nombres comme des nombres.</summary>
    public NaturalText? VersionOrder => NaturalText.Of(Version);

    public string? Date { get; }

    public string? Signature { get; }

    public string Images { get; }

    /// <summary>Identifiants, pilote retenu et suivants (infobulle).</summary>
    public string Details { get; }

    private static string UpdateDate(DateOnly date) => date.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);

    private IEnumerable<string> Lines(HardwareDevice device, DriverMatch? driver)
    {
        foreach (var id in device.HardwareIds.Concat(device.CompatibleIds).Take(8))
        {
            yield return id;
        }

        if (driver is not null)
        {
            yield return $"{driver.InfName} ({driver.Source}) : {driver.Id}, rang 0x{driver.Rank.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)}";
        }

        foreach (var other in Coverage.Others.Take(3))
        {
            yield return $"Ensuite : {string.Join(' ', new[] { other.InfName, other.Version }.OfType<string>())} ({other.Source})";
        }

        foreach (var extension in Coverage.Extensions.Take(5))
        {
            yield return $"Extension : {extension.InfName} ({extension.Source})";
        }

        if (driver?.Signature?.Reason is { } reason)
        {
            yield return reason;
        }
    }
}
