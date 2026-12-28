using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Drivers.Hardware;

/// <summary>Disque qu'un déploiement effacerait sur un ordinateur relevé.</summary>
/// <param name="Context">Déploiement (« Fichier de réponses », « Kit réseau », « FOG »).</param>
/// <param name="Decision">Décision de la règle.</param>
public sealed record HardwareDiskTarget(string Context, TargetDiskDecision Decision)
{
    /// <summary>
    /// Applique les règles du preset aux disques relevés ; vide sans déploiement qui efface un disque, ou sans disque relevé. FOG n'y figure que s'il sait
    /// appliquer la règle entière.
    /// </summary>
    public static IReadOnlyList<HardwareDiskTarget> Of(Preset preset, HardwareComputer computer)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(computer);
        var disks = computer.Disks.Select(d => d.ToFacts()).ToList();
        var result = new List<HardwareDiskTarget>();
        if (disks.Count == 0)
        {
            return result;
        }

        if (preset.Unattend is { Enabled: true, WipeDisk: true } unattend && unattend.DiskLayout != DiskLayoutKind.None)
        {
            result.Add(new HardwareDiskTarget("Fichier de réponses", TargetDiskRule.Decide(unattend.TargetDisk, disks, unattend.DiskId)));
        }

        if (preset.Deployment?.Network is { Enabled: true } network && network.DiskLayout != DiskLayoutKind.None)
        {
            result.Add(new HardwareDiskTarget("Kit réseau", TargetDiskRule.Decide(network.TargetDisk, disks, network.DiskId)));
        }

        if (preset.Deployment?.Fog is { Enabled: true } fog && FogTargetDisk.From(fog.Publish?.TargetDisk) is { Losses.Count: 0 })
        {
            result.Add(new HardwareDiskTarget("FOG", TargetDiskRule.Decide(fog.Publish!.TargetDisk, disks)));
        }

        return result;
    }

    /// <summary>« Kit réseau : disque 0, le plus petit (Samsung PM9A1) ».</summary>
    public string Describe(HardwareComputer computer)
    {
        ArgumentNullException.ThrowIfNull(computer);
        var disk = Decision.Number is { } number ? computer.Disks.FirstOrDefault(d => d.Number == number) : null;
        var chosen = $"Disque {Decision.Number} retenu : ";
        var reason = Decision.Reason.StartsWith(chosen, StringComparison.Ordinal) ? $"disque {Decision.Number}, {Decision.Reason[chosen.Length..]}" : Decision.Reason;
        return $"{Context} : {reason}" + (disk is null || disk.Model.Length == 0 || Decision.Reason.Contains(disk.Model, StringComparison.OrdinalIgnoreCase) ? string.Empty : $" ({disk.Model})");
    }
}
