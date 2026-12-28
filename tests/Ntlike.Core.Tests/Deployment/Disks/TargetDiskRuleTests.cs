using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Disks;

namespace Ntlike.Core.Tests.Deployment.Disks;

/// <summary>Règle du disque cible : la version C# (aperçu) et le script du poste donnent la même décision.</summary>
public sealed class TargetDiskRuleTests
{
    private static readonly FakeDisk Sata = new(0, "ST1000DM010-2EP102", 1000) { Media = 3, Serial = "ZN1AAAAA" };
    private static readonly FakeDisk Ssd = new(1, "Samsung SSD 870 EVO", 500) { Media = 4, Serial = "S62ANZ0R1" };

    private static DiskFacts Facts(FakeDisk disk) => new(disk.Index, disk.Model, disk.Bytes)
    {
        SerialNumbers = [disk.Serial],
        Bus = disk.Bus switch { 17 => "NVMe", 7 => "USB", _ => "SATA" },
        Media = disk.Media switch { 3 => DiskMediaKind.HardDisk, 4 => DiskMediaKind.Ssd, _ => DiskMediaKind.Unknown },
        IsRemovable = disk.Bus is 7 or 12 or 4,
        PartitionCount = disk.Partitions.Count,
    };

    /// <summary>Un poste, une règle, la décision attendue.</summary>
    internal sealed record Case(string Name, TargetDiskOptions Options, IReadOnlyList<FakeDisk> Disks, TargetDiskOutcome Outcome, int? Number, string Reason, int RuleNumber = 0, int RequiredGb = 0);

    internal static IReadOnlyList<Case> Cases { get; } =
    [
        new("un disque", Rule(TargetDiskChoice.Only), [Sata], TargetDiskOutcome.Chosen, 0, "Disque 0 retenu : seul disque qui convient"),
        new("deux disques", Rule(TargetDiskChoice.Only), [Sata, Ssd], TargetDiskOutcome.Ask, null, "Plusieurs disques conviennent : 0, 1"),
        new("clé USB d'abord", Rule(TargetDiskChoice.Only), [FakeDisk.Usb(0), FakeDisk.Nvme(1)], TargetDiskOutcome.Chosen, 1, "Disque 1 retenu : seul disque qui convient"),
        new("lecteur de cartes", Rule(TargetDiskChoice.Only), [FakeDisk.Reader(0), Ssd], TargetDiskOutcome.Chosen, 1, "Disque 1 retenu : seul disque qui convient"),
        new("aucun disque", Rule(TargetDiskChoice.Only), [FakeDisk.Usb(0), FakeDisk.Reader(1)], TargetDiskOutcome.Ask, null, "Aucun disque ne convient"),
        new("USB accepté", new() { Choice = TargetDiskChoice.Only, AllowUsb = true }, [FakeDisk.Usb(0)], TargetDiskOutcome.Chosen, 0, "Disque 0 retenu : seul disque qui convient"),
        new("le plus petit", Rule(TargetDiskChoice.Smallest), [Sata, Ssd], TargetDiskOutcome.Chosen, 1, "Disque 1 retenu : le plus petit"),
        new("le plus grand", Rule(TargetDiskChoice.Largest), [Sata, Ssd], TargetDiskOutcome.Chosen, 0, "Disque 0 retenu : le plus grand"),
        new("même taille", Rule(TargetDiskChoice.Smallest), [Ssd, Ssd with { Index = 2, SizeGb = 500.1 }, Sata], TargetDiskOutcome.Ask, null, "Disques de même taille : 1, 2"),
        new("NVMe d'abord", Rule(TargetDiskChoice.NvmeThenSsd), [Sata, Ssd, FakeDisk.Nvme(2), FakeDisk.Nvme(3)], TargetDiskOutcome.Chosen, 2, "Disque 2 retenu : premier NVMe"),
        new("SSD ensuite", Rule(TargetDiskChoice.NvmeThenSsd), [Sata, Ssd], TargetDiskOutcome.Chosen, 1, "Disque 1 retenu : premier SSD"),
        new("aucun SSD", Rule(TargetDiskChoice.NvmeThenSsd), [Sata, Sata with { Index = 1 }], TargetDiskOutcome.Ask, null, "Ni NVMe ni SSD reconnu"),
        new("modèle", new() { Choice = TargetDiskChoice.Only, Models = ["samsung"] }, [Sata, Ssd], TargetDiskOutcome.Chosen, 1, "Disque 1 retenu : seul disque qui convient"),
        new("modèle avec joker", new() { Choice = TargetDiskChoice.Only, Models = ["ST?000*", "WDC*"] }, [Sata, Ssd], TargetDiskOutcome.Chosen, 0, "Disque 0 retenu : seul disque qui convient"),
        new("numéro de série", new() { Choice = TargetDiskChoice.Only, SerialNumbers = ["s62anz0r1"] }, [Sata, Ssd], TargetDiskOutcome.Chosen, 1, "Disque 1 retenu : seul disque qui convient"),
        new("série partielle", new() { Choice = TargetDiskChoice.Only, SerialNumbers = ["S62"] }, [Sata, Ssd], TargetDiskOutcome.Ask, null, "Aucun disque ne convient"),
        new("plage de taille", new() { Choice = TargetDiskChoice.Only, MinSizeGb = 500, MaxSizeGb = 500 }, [Sata, Ssd], TargetDiskOutcome.Chosen, 1, "Disque 1 retenu : seul disque qui convient"),
        new("numéro, un disque", Rule(TargetDiskChoice.Number), [Sata], TargetDiskOutcome.Chosen, 0, "Disque 0 retenu : seul disque qui convient"),
        new("numéro, autre disque", Rule(TargetDiskChoice.Number), [FakeDisk.Usb(0), Ssd], TargetDiskOutcome.Ask, null, "Le seul disque qui convient est le disque 1, pas le disque 0"),
        new("numéro, deux disques", Rule(TargetDiskChoice.Number), [Sata, Ssd], TargetDiskOutcome.Ask, null, "Plusieurs disques conviennent : 0, 1"),
        new("numéro absent", Rule(TargetDiskChoice.Number), [Sata], TargetDiskOutcome.Ask, null, "Disque 3 absent", RuleNumber: 3),
        new("trop petit", Rule(TargetDiskChoice.Only), [new FakeDisk(0, "Optane", 16) { Bus = 17 }, Ssd], TargetDiskOutcome.Chosen, 1, "Disque 1 retenu : seul disque qui convient", RequiredGb: 40),
        new("tous trop petits", Rule(TargetDiskChoice.Only), [new FakeDisk(0, "eMMC", 32) { Bus = 13 }], TargetDiskOutcome.Ask, null, "Aucun disque ne convient", RequiredGb: 40),
        new("vide exigé", new() { Choice = TargetDiskChoice.Only, UsedDisk = UsedDiskAction.EmptyOnly }, [Used(Ssd)], TargetDiskOutcome.Stop, 1, "Disque 1 retenu : seul disque qui convient, mais il n'est pas vide"),
        new("vide exigé, disque vide", new() { Choice = TargetDiskChoice.Only, UsedDisk = UsedDiskAction.EmptyOnly }, [Ssd], TargetDiskOutcome.Chosen, 1, "Disque 1 retenu : seul disque qui convient"),
        new("employé, à demander", new() { Choice = TargetDiskChoice.Only, UsedDisk = UsedDiskAction.Ask }, [Used(Ssd)], TargetDiskOutcome.Confirm, 1, "Disque 1 retenu : seul disque qui convient, déjà employé"),
        new("employé, effacé", Rule(TargetDiskChoice.Only), [Used(Ssd)], TargetDiskOutcome.Chosen, 1, "Disque 1 retenu : seul disque qui convient"),
    ];

    private static TargetDiskOptions Rule(TargetDiskChoice choice) => new() { Choice = choice };

    private static FakeDisk Used(FakeDisk disk) => disk with { Partitions = [new FakePartition(1, 100) { Letter = "C" }] };

    [Fact]
    public void Decide_GivesTheExpectedDisk_AndTheReason()
    {
        foreach (var c in Cases)
        {
            var decision = TargetDiskRule.Decide(c.Options, c.Disks.Select(Facts).ToList(), c.RuleNumber, c.RequiredGb);
            Assert.True(c.Outcome == decision.Outcome && c.Number == decision.Number && c.Reason == decision.Reason, $"{c.Name} : {decision}");
        }
    }

    [CscriptFact]
    public void Script_DecidesLikeTheRule()
    {
        foreach (var c in Cases)
        {
            var result = DiskScriptRunner.Run(c.Options, c.Disks, c.RuleNumber, c.RequiredGb);
            var expected = c.Outcome switch
            {
                TargetDiskOutcome.Chosen => TargetDiskScript.CodeChosen,
                TargetDiskOutcome.Confirm => TargetDiskScript.CodeConfirm,
                TargetDiskOutcome.Ask => TargetDiskScript.CodeAsk,
                _ => TargetDiskScript.CodeStop,
            };
            Assert.True(expected == result.Code, $"{c.Name} : {result.Code}\n{result.Output}");
            Assert.Equal(ScriptText.ToAscii(c.Reason), result.Reason);
            if (c.Outcome is TargetDiskOutcome.Chosen or TargetDiskOutcome.Confirm)
            {
                Assert.Equal($"DISK={c.Number}\r\n", result.Disk);
                Assert.Equal($"select disk {c.Number}\r\nclean\r\nconvert gpt\r\nexit\r\n", result.Partition);
            }
            else
            {
                Assert.Equal(string.Empty, result.Disk);
                Assert.Null(result.Partition);
            }
        }
    }

    [Theory]
    [InlineData("SAMSUNG SSD", "*SSD", true)]
    [InlineData("SAMSUNG SSD", "SAMSUNG?SSD", true)]
    [InlineData("SAMSUNG SSD", "S*G*D", true)]
    [InlineData("SAMSUNG SSD", "SSD", false)]
    [InlineData("", "*", true)]
    [InlineData("A", "", false)]
    public void Like_ReadsWildcards(string text, string pattern, bool expected) => Assert.Equal(expected, TargetDiskRule.Like(text, pattern));

    [Fact]
    public void Decide_KeepsTheReasonOfEachIgnoredDisk()
    {
        var decision = TargetDiskRule.Decide(
            new TargetDiskOptions { Choice = TargetDiskChoice.Only, Models = ["Samsung"] },
            [Facts(Sata), Facts(Ssd), Facts(FakeDisk.Usb(2)), Facts(FakeDisk.Reader(3)), Facts(Sata) with { Number = 4, IsSource = true }]);
        Assert.Equal(["autre modèle", "USB ou amovible", "lecteur vide", "support d'installation"], decision.Ignored.OrderBy(i => i.Key).Select(i => i.Value));
    }
}
