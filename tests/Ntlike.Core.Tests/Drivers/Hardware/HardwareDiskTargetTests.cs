using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Tests.Drivers.Hardware;

/// <summary>Disque qu'un déploiement effacerait sur un ordinateur relevé.</summary>
public class HardwareDiskTargetTests
{
    private static readonly HardwareComputer Computer = new()
    {
        Disks =
        [
            new HardwareDisk { Number = 0, Model = "Samsung PM9A1", SizeBytes = 1_000_204_886_016, Bus = "NVMe", PartitionCount = 3 },
            new HardwareDisk { Number = 1, Model = "Kingston A400", SizeBytes = 240_057_409_536, Bus = "SATA", PartitionCount = 0 },
        ],
    };

    [Fact]
    public void EachDeployment_NamesItsDisk()
    {
        var preset = new Preset();
        Assert.Empty(HardwareDiskTarget.Of(preset, Computer));

        preset.Unattend.Enabled = true;
        preset.Unattend.WipeDisk = true;
        preset.Unattend.DiskLayout = DiskLayoutKind.UefiGpt;
        preset.Unattend.TargetDisk.Choice = TargetDiskChoice.Smallest;
        preset.Deployment.Network.Enabled = true;
        preset.Deployment.Network.DiskLayout = DiskLayoutKind.UefiGpt;
        preset.Deployment.Network.TargetDisk.Choice = TargetDiskChoice.Largest;
        var targets = HardwareDiskTarget.Of(preset, Computer);
        Assert.Equal([1, 0], targets.Select(t => t.Decision.Number));
        Assert.StartsWith("Fichier de réponses : disque 1, ", targets[0].Describe(Computer), StringComparison.Ordinal);
        Assert.Contains("Kingston A400", targets[0].Describe(Computer), StringComparison.Ordinal);
        Assert.StartsWith("Kit réseau : disque 0, ", targets[1].Describe(Computer), StringComparison.Ordinal);

        // Sans disque relevé (inventaire d'un autre outil), rien n'est affirmé.
        Assert.Empty(HardwareDiskTarget.Of(preset, Computer with { Disks = [] }));
    }

    [Fact]
    public void ARuleThatFindsNothing_SaysWhy()
    {
        var preset = new Preset();
        preset.Unattend.Enabled = true;
        preset.Unattend.DiskLayout = DiskLayoutKind.UefiGpt;
        preset.Unattend.TargetDisk.Models = ["Micron*"];
        preset.Unattend.TargetDisk.Choice = TargetDiskChoice.Smallest;
        var target = Assert.Single(HardwareDiskTarget.Of(preset, Computer));
        Assert.Null(target.Decision.Number);
        Assert.StartsWith("Fichier de réponses : ", target.Describe(Computer), StringComparison.Ordinal);
        Assert.DoesNotContain("retenu", target.Describe(Computer), StringComparison.Ordinal);
    }
}
