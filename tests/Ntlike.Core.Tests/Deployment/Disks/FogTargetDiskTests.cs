using Ntlike.Core.Deployment.Disks;

namespace Ntlike.Core.Tests.Deployment.Disks;

public sealed class FogTargetDiskTests
{
    [Theory]
    [InlineData(TargetDiskChoice.Only, "diskselect=multi", 0)]
    [InlineData(TargetDiskChoice.Smallest, "smallsize=1", 0)]
    [InlineData(TargetDiskChoice.Largest, "largesize=1", 0)]
    [InlineData(TargetDiskChoice.NvmeThenSsd, "diskselect=multi", 1)]
    public void From_GivesTheArgumentOfFos(TargetDiskChoice choice, string arguments, int losses)
    {
        var fog = FogTargetDisk.From(new TargetDiskOptions { Choice = choice })!;
        Assert.Equal((string.Empty, arguments, losses), (fog.KernelDevice, fog.Arguments, fog.Losses.Count));
    }

    [Fact]
    public void From_ANumberOrNothing_ChangesNothing()
    {
        Assert.Null(FogTargetDisk.From(null));
        Assert.Null(FogTargetDisk.From(new TargetDiskOptions { SerialNumbers = ["A"] }));
    }

    [Fact]
    public void From_SerialNumbers_BecomeThePrimaryDisk()
    {
        var fog = FogTargetDisk.From(new TargetDiskOptions { Choice = TargetDiskChoice.Largest, SerialNumbers = [" s64dnf0r1 ", "ZN1.", ""] })!;
        Assert.Equal(("S64DNF0R1,ZN1", string.Empty), (fog.KernelDevice, fog.Arguments));
        Assert.Empty(fog.Losses);
    }

    /// <summary>Ce que FOG ne sait pas filtrer ne doit jamais désigner un autre disque : le poste demande.</summary>
    [Fact]
    public void From_AFilterUnknownToFog_AsksOnTheHost()
    {
        TargetDiskOptions[] rules =
        [
            new() { Choice = TargetDiskChoice.Smallest, Models = ["Samsung"] },
            new() { Choice = TargetDiskChoice.Largest, MinSizeGb = 200 },
            new() { Choice = TargetDiskChoice.Only, SerialNumbers = ["S64*", "ZN1"] },
            new() { Choice = TargetDiskChoice.Only, SerialNumbers = ["A B"] },
        ];
        foreach (var rule in rules)
        {
            var fog = FogTargetDisk.From(rule)!;
            Assert.True(fog.AsksOnHost);
            Assert.Empty(fog.KernelDevice);
            Assert.Single(fog.Losses);
        }

        Assert.Equal(2, FogTargetDisk.From(new TargetDiskOptions { Choice = TargetDiskChoice.Largest, UsedDisk = UsedDiskAction.EmptyOnly, KeepOtherPartitions = true })!.Losses.Count);
    }

    [Theory]
    [InlineData(null, "smallsize=1")]
    [InlineData("acpi=off  loglevel=4", "acpi=off loglevel=4 smallsize=1")]
    [InlineData("largesize=1 acpi=off diskselect=1", "acpi=off smallsize=1")]
    [InlineData("smallsize=1", "smallsize=1")]
    public void MergeArguments_KeepsTheOthers(string? current, string expected) =>
        Assert.Equal(expected, FogTargetDisk.From(new TargetDiskOptions { Choice = TargetDiskChoice.Smallest })!.MergeArguments(current));

    [Fact]
    public void Describe_SaysTheWholeRule()
    {
        Assert.Equal("le disque 2", TargetDiskText.Describe(new TargetDiskOptions(), 2));
        Assert.Equal("le disque 2, USB accepté", TargetDiskText.Describe(new TargetDiskOptions { AllowUsb = true }, 2));
        Assert.Equal(
            "le plus petit disque interne, modèle Samsung* ou WDC, 200 à 600 Go, seulement s'il est vide, partitions autres que Windows gardées",
            TargetDiskText.Describe(new TargetDiskOptions { Choice = TargetDiskChoice.Smallest, Models = ["Samsung*", "WDC"], MinSizeGb = 200, MaxSizeGb = 600, UsedDisk = UsedDiskAction.EmptyOnly, KeepOtherPartitions = true }, 0));
        Assert.Null(TargetDiskText.SizeProblem(new TargetDiskOptions { MinSizeGb = 200 }));
        Assert.NotNull(TargetDiskText.SizeProblem(new TargetDiskOptions { MinSizeGb = 200, MaxSizeGb = 100 }));
        Assert.NotNull(TargetDiskText.SizeProblem(new TargetDiskOptions { MaxSizeGb = 0 }));
    }
}
