using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Tests.Presets;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Deployment.Disks;

/// <summary><c>disks.vbs</c> exécuté avec un inventaire simulé : contrôles propres au poste, réponse de l'opérateur, partitions gardées.</summary>
public sealed class TargetDiskScriptTests
{
    private static readonly TargetDiskOptions Only = new() { Choice = TargetDiskChoice.Only };
    private static readonly TargetDiskOptions Keep = new() { Choice = TargetDiskChoice.Only, KeepOtherPartitions = true };
    private static readonly FakeDisk Disk = FakeDisk.Nvme(0) with { Serial = "0025_38B1." };

    /// <summary>Windows installé en UEFI, avec récupération et partition de données.</summary>
    private static readonly IReadOnlyList<FakePartition> Installed =
    [
        new(1, 0.3, FakePartition.Efi) { Type = "GPT: System" },
        new(2, 0.016, FakePartition.Msr),
        new(3, 200) { Letter = "C", Windows = true },
        new(4, 1, FakePartition.Recovery) { Type = "GPT: Unknown" },
        new(5, 300) { Letter = "D" },
    ];

    private static void Expect(DiskScriptResult result, int code, string reason)
    {
        Assert.True(code == result.Code, $"{result.Code}\n{result.Output}");
        Assert.Equal(reason, result.Reason);
    }

    [Fact]
    public void Script_DeclaresEveryName() =>
        Assert.Empty(VbScriptNames.Problems(TargetDiskScript.Build(new TargetDiskOptions { Choice = TargetDiskChoice.Only, KeepOtherPartitions = true }, 0, 300, hasRecovery: true)));

    [Fact]
    public void Build_IsPlainAscii_AndQuotesItsValues()
    {
        var script = TargetDiskScript.Build(new TargetDiskOptions { Choice = TargetDiskChoice.Largest, Models = ["a\"b", "é", " "], MinSizeGb = 100 }, 2, 300, hasRecovery: false);
        Assert.All(script, c => Assert.True(c is '\r' or '\n' or >= ' ' and <= '~'));
        Assert.DoesNotContain("\n", script.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("RuleChoice = \"largest\"\r\nRuleNumber = 2\r\nRuleModels = Array(\"A\"\"B\", \"\" & ChrW(201) & \"\")\r\nRuleSerials = Array()\r\nRuleMinGb = 100\r\nRuleMaxGb = 0\r\n", script, StringComparison.Ordinal);
    }

    [CscriptFact]
    public void Inventory_SaysWhatEachDiskIs()
    {
        var result = DiskScriptRunner.Run(Only, [Disk with { Partitions = Installed }, FakeDisk.Usb(1), FakeDisk.Reader(2)]);
        Assert.Equal(
            [
                "Disque 0 : SAMSUNG MZVL2512HCJQ, 512 Go, NVMe, SSD, serie 0025_38B1, 5 partitions C: D:",
                "Disque 1 : SanDisk Ultra, 32 Go, USB, serie S1, aucune partition - ecarte : USB ou amovible",
                "Disque 2 : Generic- SD/MMC, 0 Go, USB, serie S1, aucune partition - ecarte : lecteur vide",
                "Disque 0 retenu : seul disque qui convient",
            ],
            result.Output.TrimEnd().Split('\n').Select(l => l.TrimEnd('\r')));
        Assert.Contains(", 1 partition C:\r\n", DiskScriptRunner.Run(Only, [Disk with { Partitions = [Installed[2]] }]).Output.ReplaceLineEndings("\r\n"), StringComparison.Ordinal);
    }

    [CscriptFact]
    public void Disk_ThatCouldTakeOthersWithIt_IsConfirmed()
    {
        FakePartition Kind(string gpt) => new(1, 100, gpt);
        (FakeDisk Disk, string Reason)[] cases =
        [
            (Disk with { Bus = 8 }, string.Empty),
            (Disk with { Bus = 10 }, string.Empty),
            (Disk with { Bus = 13 }, string.Empty),
            (Disk with { Bus = 14 }, string.Empty),
            (Disk with { Bus = 99 }, ", bus inconnu"),
            (Disk with { Bus = 16 }, ", espace de stockage"),
            (Disk with { ReadOnly = true }, ", hors ligne ou en lecture seule"),
            (Disk with { UniqueId = "" }, ", sans identifiant"),
            (Disk with { Partitions = [Kind("{af9b60a0-1431-4f62-bc68-3311714a69ad}")] }, ", disque dynamique"),
            (Disk with { Partitions = [new(1, 100) { Type = "Logical Disk Manager", Mbr = 66 }], IsMbr = true }, ", disque dynamique"),
            (Disk with { Partitions = [Kind("{e75caf8f-f680-4cee-afa3-b001e56efc2d}")] }, ", membre d'un espace de stockage"),
            (Disk with { Partitions = [Kind("{a19d880f-05fc-4d3b-a006-743f0f84911e}")] }, ", membre d'un RAID ou d'un LVM"),
        ];
        foreach (var (disk, reason) in cases)
        {
            Expect(
                DiskScriptRunner.Run(Only, [disk]),
                reason.Length == 0 ? TargetDiskScript.CodeChosen : TargetDiskScript.CodeConfirm,
                "Disque 0 retenu : seul disque qui convient" + reason);

            // Le boot.wim des supports n'a pas l'inventaire du stockage : diskpart donne le type des partitions.
            if (disk.Partitions.Count > 0)
            {
                Expect(DiskScriptRunner.Run(Only, [disk], storage: false), TargetDiskScript.CodeConfirm, "Disque 0 retenu : seul disque qui convient" + reason);
            }
        }

        var smallest = new TargetDiskOptions { Choice = TargetDiskChoice.Smallest };
        var pool = new FakeDisk(1, "WDC", 500) { Partitions = [new(1, 0.016, FakePartition.Msr), new(2, 499, "{e75caf8f-f680-4cee-afa3-b001e56efc2d}")] };
        Expect(DiskScriptRunner.Run(smallest, [new FakeDisk(0, "Seagate", 1000), pool], storage: false), 11, "Disque 1 retenu : le plus petit, membre d'un espace de stockage");
        Expect(DiskScriptRunner.Run(Only, [Disk with { Partitions = Installed }], storage: false), 10, "Disque 0 retenu : seul disque qui convient");
        Expect(DiskScriptRunner.Run(Only, [Disk with { Partitions = Installed }], storage: false, diskpart: false), 11, "Disque 0 retenu : seul disque qui convient, types de partitions illisibles");
        Expect(DiskScriptRunner.Run(Only, [Disk], storage: false, diskpart: false), 10, "Disque 0 retenu : seul disque qui convient");
    }

    [CscriptFact]
    public void Installation_MediaIsNeverChosen_EvenWhenUsbIsAccepted()
    {
        var usb = new TargetDiskOptions { Choice = TargetDiskChoice.Only, AllowUsb = true };
        FakeDisk Key(int index, string letter) => FakeDisk.Usb(index) with { Partitions = [new(1, 32) { Letter = letter }] };
        Expect(DiskScriptRunner.Run(usb, [Key(0, "E"), Disk with { Index = 1 }], source: "E:"), 10, "Disque 1 retenu : seul disque qui convient");
        Expect(DiskScriptRunner.Run(usb, [Key(0, "E"), Disk with { Index = 1 }], files: @"E:\sources\boot.wim"), 10, "Disque 1 retenu : seul disque qui convient");
        Expect(DiskScriptRunner.Run(usb, [Key(0, "E"), Disk with { Index = 1 }], source: "E:", asked: 0), 12, "Disque 0 refuse : support d'installation");
    }

    [CscriptFact]
    public void Inventories_ThatDisagree_AreNotTrusted()
    {
        Expect(DiskScriptRunner.Run(Only, [Disk, Disk with { Index = 1, InStorage = false }]), 12, "Inventaires de disques divergents");
        Expect(DiskScriptRunner.Run(Only, [Disk, Disk with { Index = 1, InWin32 = false }]), 12, "Inventaires de disques divergents");
    }

    [CscriptFact]
    public void WithoutTheStorageProvider_Win32IsEnough()
    {
        var uasp = new FakeDisk(0, "Samsung T7", 1000) { InterfaceType = "SCSI", MediaType = "External hard disk media", Pnp = @"SCSI\DISK&VEN_SAMSUNG" };
        Expect(DiskScriptRunner.Run(Only, [uasp, FakeDisk.Usb(1), Disk with { Index = 2 }], storage: false), 10, "Disque 2 retenu : seul disque qui convient");
        var nvme = new TargetDiskOptions { Choice = TargetDiskChoice.NvmeThenSsd };
        Expect(DiskScriptRunner.Run(nvme, [new FakeDisk(0, "WDC", 1000), Disk with { Index = 1 }], storage: false), 10, "Disque 1 retenu : premier NVMe");
        var emmc = new FakeDisk(0, "BJTD4R", 64) { InterfaceType = "SCSI", Pnp = @"SD\DISK&GENERIC" };
        Expect(DiskScriptRunner.Run(Only, [emmc], storage: false), 10, "Disque 0 retenu : seul disque qui convient");
    }

    [CscriptFact]
    public void Asked_NumberIsCheckedAndStillConfirmed()
    {
        var disks = new[] { Disk, Disk with { Index = 1, SizeGb = 16 }, FakeDisk.Reader(2) };
        Expect(DiskScriptRunner.Run(Only, disks, asked: 0), 11, "Disque 0 choisi au clavier");
        Expect(DiskScriptRunner.Run(Only, disks, asked: 1, requiredGb: 30), 11, "Disque 1 choisi au clavier, trop petit, 30 Go necessaires");
        Expect(DiskScriptRunner.Run(Only, disks, asked: 2), 12, "Disque 2 refuse : lecteur vide");
        Expect(DiskScriptRunner.Run(Only, disks, asked: 7), 12, "Disque 7 absent");
    }

    [CscriptFact]
    public void Native4KSectors_NeedALargeEfiPartition()
    {
        var disk = Disk with { Sector = 4096 };
        Expect(DiskScriptRunner.Run(Only, [disk], efiSizeMb: 260), 10, "Disque 0 retenu : seul disque qui convient");
        Expect(DiskScriptRunner.Run(Only, [disk], efiSizeMb: 100), 13, "Disque 0 retenu : seul disque qui convient, mais un disque 4Kn demande une partition EFI de 260 Mo");
        Expect(DiskScriptRunner.Run(Only, [disk], efiSizeMb: 100, uefi: false), 10, "Disque 0 retenu : seul disque qui convient");
    }

    [CscriptFact]
    public void Partition_ScriptFollowsTheChosenDisk()
    {
        // Les lettres prises par un autre disque sont libérées, sinon « assign » échouerait après l'effacement.
        var data = Disk with { Index = 1, Model = "WDC", Partitions = [new(1, 500) { Letter = "W" }] };
        var samsung = new TargetDiskOptions { Choice = TargetDiskChoice.Only, Models = ["SAMSUNG"] };
        var result = DiskScriptRunner.Run(samsung, [Disk, data], partitionScript: "rem x\r\n  Select Disk 5\r\nclean\r\n\r\nselect partition 1\r\nassign letter=\"W\"\r\n");
        Assert.Equal("select volume W\r\nremove letter=W\r\nselect disk 0\r\nclean\r\nselect partition 1\r\nassign letter=\"W\"\r\n", result.Partition);

        var twice = DiskScriptRunner.Run(Only, [Disk], partitionScript: "select disk 0\r\nclean\r\nsel dis 1\r\nclean\r\n");
        Expect(twice, 13, "Script de partitionnement incoherent : plusieurs disques");
        Assert.Null(twice.Partition);
    }

    [CscriptFact]
    public void Keep_RemakesWindowsOnly()
    {
        KeepsTheData(DiskScriptRunner.Run(Keep, [Disk with { Partitions = Installed }]));
        KeepsTheData(DiskScriptRunner.Run(Keep, [Disk with { Partitions = Installed }], storage: false));
    }

    private static void KeepsTheData(DiskScriptResult result)
    {
        Expect(result, 10, "Disque 0 retenu : seul disque qui convient, partitions gardees : 5 D:");
        Assert.Equal("DISK=0\r\nKEEP=1\r\n", result.Disk);
        Assert.Equal(
            """
            select disk 0
            select partition 1
            assign letter="S"
            select partition 3
            assign letter="W"
            select partition 4
            assign letter="R"
            format quick fs=ntfs label="Recovery" override
            select partition 3
            format quick fs=ntfs label="Windows" override
            list volume
            exit

            """.ReplaceLineEndings("\r\n"),
            result.Partition);
        Assert.DoesNotContain("clean", result.Partition, StringComparison.OrdinalIgnoreCase);
    }

    [CscriptFact]
    public void Keep_OnAnEmptyDisk_PartitionsItEntirely()
    {
        var result = DiskScriptRunner.Run(Keep, [Disk]);
        Expect(result, 10, "Disque 0 retenu : seul disque qui convient");
        Assert.Equal("DISK=0\r\n", result.Disk);
        Assert.StartsWith("select disk 0\r\nclean\r\n", result.Partition, StringComparison.Ordinal);
    }

    [CscriptFact]
    public void Keep_WhenWindowsIsNotSure_NeverErasesWithoutAnswer()
    {
        const string All = " : TOUT le disque serait efface";
        FakePartition At(int number) => Installed.Single(p => p.Number == number);
        IReadOnlyList<FakePartition> With(params FakePartition[] parts) => parts;
        (IReadOnlyList<FakePartition> Partitions, bool Uefi, int Required, string Why)[] cases =
        [
            (With(At(1), At(2), At(3) with { Windows = false, Locked = true }, At(5)), true, 0, "C: illisible (BitLocker ?)"),
            (With(At(1), At(2), At(3), At(5) with { Locked = true }), true, 0, "D: illisible (BitLocker ?)"),
            (With(At(1), At(3), At(5) with { Windows = true }), true, 0, "2 partition de Windows"),
            (With(At(1), At(5)), true, 0, "0 partition de Windows"),
            (With(At(3), At(5)), true, 0, "0 partition de demarrage"),
            (With(At(1), At(3), At(5) with { Letter = "W" }), true, 0, "lettre W: occupee"),
            (Installed, false, 0, "disque et micrologiciel de types differents"),
            (Installed, true, 250, "partition de Windows trop petite, 250 Go necessaires"),
        ];
        foreach (var (partitions, uefi, required, why) in cases)
        {
            foreach (var storage in new[] { true, false })
            {
                var result = DiskScriptRunner.Run(Keep, [Disk with { Partitions = partitions }], requiredGb: required, uefi: uefi, storage: storage);
                Expect(result, 11, "Disque 0 retenu : seul disque qui convient. Partitions a garder non reconnues, " + why + All);
                Assert.Equal("DISK=0\r\n", result.Disk);
            }
        }

        var unread = DiskScriptRunner.Run(Keep, [Disk with { Partitions = Installed }], storage: false, diskpart: false);
        Expect(unread, 11, "Disque 0 retenu : seul disque qui convient, types de partitions illisibles. Partitions a garder non reconnues, types de partitions illisibles" + All);
        Assert.StartsWith("select disk 0\r\nclean\r\n", unread.Partition, StringComparison.Ordinal);
    }

    [CscriptFact]
    public void Keep_OnABiosDisk_UsesTheActivePartition()
    {
        IReadOnlyList<FakePartition> partitions =
        [
            new(1, 0.5) { Mbr = 7, Active = true, Type = "Installable File System" },
            new(2, 100) { Mbr = 7, Letter = "C", Windows = true, Type = "Installable File System" },
            new(3, 200) { Mbr = 7, Letter = "D", Type = "Installable File System" },
        ];
        foreach (var storage in new[] { true, false })
        {
            var result = DiskScriptRunner.Run(Keep, [Disk with { IsMbr = true, Partitions = partitions }], uefi: false, storage: storage);
            Expect(result, 10, "Disque 0 retenu : seul disque qui convient, partitions gardees : 3 D:");
            Assert.StartsWith("select disk 0\r\nselect partition 1\r\nassign letter=\"S\"\r\nselect partition 2\r\nassign letter=\"W\"\r\n", result.Partition, StringComparison.Ordinal);
        }
    }

    /// <summary>L'essai sous Hyper-V ne se lance qu'à la demande : sa syntaxe est contrôlée ici.</summary>
    [Fact]
    public void L_essai_reel_est_valide_dans_powershell_51() =>
        ScriptChecks.AssertPowerShell51(File.ReadAllText(Path.Combine(PresetTestFiles.Root, "tests", "EndToEnd", "Test-Disks.ps1")));
}
