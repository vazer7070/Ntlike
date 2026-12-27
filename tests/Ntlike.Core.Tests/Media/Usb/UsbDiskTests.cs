using Ntlike.Core.Execution;
using Ntlike.Core.Media.Usb;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.TestSupport;
using TestTools = Ntlike.Core.Tests.TestSupport.TestTools;

namespace Ntlike.Core.Tests.Media.Usb;

/// <summary>Disques lus de Windows, ce qu'ils contiennent, et ceux qui ne peuvent pas être effacés.</summary>
public sealed class UsbDiskTests
{
    private const string Disks = """
        {"disks":[
          {"number":0,"model":"Samsung SSD 990 PRO","serial":"0025_38B1.","size":1000204886016,"bus":"NVMe","path":"\\\\?\\scsi#disk0","id":"{1c1c}","system":true,"offline":false,"readOnly":false,
           "partitions":[{"number":1,"letter":"","size":104857600,"paths":[],"label":"","fileSystem":"FAT32","free":70000000,"content":""},
                         {"number":3,"letter":"C","size":998000000000,"paths":["C:\\","C:\\Montage\\Donnees\\"],"label":"Système","fileSystem":"NTFS","free":500000000000,"content":"windows"}]},
          {"number":3,"model":"Generic SD/MMC\u0000 ","serial":"  ","size":15931539456,"bus":"SD","path":"\\\\?\\sd","id":"12","system":false,"offline":false,"readOnly":true,"partitions":[]},
          {"number":2,"model":"SanDisk Ultra","serial":"4C53","size":30752636928,"bus":"7","path":"\\\\?\\usbstor#x","id":"305419896","system":false,"offline":false,"readOnly":false,
           "partitions":[{"number":1,"letter":"e","size":30751588352,"paths":["E:\\"],"label":"CCCOMA_X64","fileSystem":"NTFS","free":25000000000,"content":"setup"}]},
          {"number":4,"model":"","serial":null,"size":500107862016,"bus":"USB","path":"\\\\?\\usbstor#y","id":"","system":false,"offline":true,"readOnly":false,"partitions":[]}
        ]}
        """;

    private static IReadOnlyList<UsbDisk> Parse() => Assert.IsAssignableFrom<IReadOnlyList<UsbDisk>>(UsbDiskReader.Parse("bruit\r\n" + UsbTestData.Line(Disks) + "\r\n"));

    [Fact]
    public void Removable_disks_come_first()
    {
        var disks = Parse();

        Assert.Equal([2, 4, 3, 0], disks.Select(d => d.Number));
        Assert.Equal([true, true, true, false], disks.Select(d => d.IsRemovable));
        Assert.Equal(["USB", "USB", "SD", "NVMe"], disks.Select(d => d.BusName));
    }

    [Fact]
    public void Disks_are_described()
    {
        var disks = Parse().ToDictionary(d => d.Number);

        Assert.Equal("E: CCCOMA_X64 (NTFS, installation de Windows, 5,4 Go utilisés)", disks[2].Contents);
        Assert.Equal("disque 2, SanDisk Ultra, 28,6 Go, n° 4C53, E:", disks[2].Identity);
        Assert.Equal("Vide", disks[3].Contents);
        Assert.Equal("Generic SD/MMC", disks[3].Model);
        Assert.Null(disks[3].SerialNumber);
        Assert.True(disks[3].IsReadOnly);
        Assert.Equal("Hors connexion", disks[4].Contents);
        Assert.Equal("Disque 4", disks[4].Name);
        Assert.Null(disks[4].DiskId);

        // La partition EFI n'a pas de lettre : elle n'est montrée que si le disque n'en a aucune.
        Assert.Equal("C: Système (NTFS, Windows, 463,8 Go utilisés)", disks[0].Contents);
    }

    [Theory]
    [InlineData(0, @"D:\Win11.iso", @"D:\NTLike", "disque de Windows")]
    [InlineData(2, @"D:\Win11.iso", @"C:\NTLike", null)]
    [InlineData(2, @"e:/ISO/Win11.iso", @"C:\NTLike", "contient l'image")]
    [InlineData(2, @"D:\Win11.iso", @"E:\NTLike", "contient l'espace de travail")]
    [InlineData(2, @"\\serveur\iso\Win11.iso", null, null)]
    [InlineData(3, "", "", null)]
    public void Some_disks_are_never_erased(int number, string source, string? workspace, string? expected) =>
        Assert.Equal(expected, Parse().Single(d => d.Number == number).FindBlocker(source, workspace));

    [Fact]
    public void Disk_protection_compares_the_resolved_mount_path()
    {
        var disk = UsbTestData.Key() with { Partitions = [new UsbPartition { Number = 1, AccessPaths = [@"C:\Montage\Images\"] }] };

        Assert.Equal("contient l'image", disk.FindBlocker(@"C:\Montage\autre\..\Images\Win11.iso", null));
        Assert.Equal("contient l'espace de travail", disk.FindBlocker(null, "c:/./montage/images/NTLike"));
        Assert.False(disk.Holds(@"C:\Montage\Images\..\Autre\Win11.iso"));
        Assert.False(disk.Holds(@"C:\Montage\Images2\Win11.iso"));
    }

    [Theory]
    [InlineData(@"E:\", @"\\?\E:\dossier\Win11.iso")]
    [InlineData(@"\\?\E:\", @"E:\Win11.iso")]
    [InlineData(@"\\serveur\partage\Images", @"\\?\UNC\serveur\partage\Images\Win11.iso")]
    [InlineData(@"\\?\Volume{107db218-f107-4ded-99da-1d41a3340910}\", @"\\?\Volume{107db218-f107-4ded-99da-1d41a3340910}\Win11.iso")]
    public void Extended_and_standard_paths_identify_the_same_volume(string root, string source)
    {
        var disk = UsbTestData.Key() with { Partitions = [new UsbPartition { Number = 1, AccessPaths = [root] }] };

        Assert.True(disk.Holds(source));
    }

    [Fact]
    public void Volumes_mounted_in_a_folder_are_known()
    {
        var disk = UsbTestData.Key() with { Partitions = [new UsbPartition { Number = 1, AccessPaths = [@"C:\Montage\Images\"] }] };

        Assert.Equal("contient l'image", disk.FindBlocker(@"C:\Montage\Images\Win11.iso", @"C:\NTLike"));
        Assert.Null(disk.FindBlocker(@"C:\Montage\Win11.iso", @"C:\NTLike"));
        Assert.Equal("disque dynamique", (disk with { IsDynamic = true }).FindBlocker(null, null));
        Assert.Equal("Sans lettre (illisible)", disk.Contents);
    }

    [Theory]
    [InlineData("")]
    [InlineData("NTLIKE-DISKS:%%%")]
    [InlineData("NTLIKE-DISKS:e30x")]
    public void Unreadable_output_is_refused(string output) => Assert.Null(UsbDiskReader.Parse(output));

    [Fact]
    public async Task Reader_runs_windows_powershell()
    {
        var runner = new FakeProcessRunner().On("NTLIKE-DISKS", new ProcessResult(0, UsbTestData.Line(Disks), string.Empty, TimeSpan.Zero));
        var disks = await new UsbDiskReader(runner, TestTools.System32()).ReadAsync();

        Assert.Equal(4, disks.Count);
        Assert.Equal(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", Assert.Single(runner.Requests).FileName);
    }

    [Fact]
    public async Task Failure_gives_the_reason()
    {
        var runner = new FakeProcessRunner().On("NTLIKE-DISKS", new ProcessResult(1, string.Empty, "\r\nAccès refusé.\r\nau caractère 1", TimeSpan.Zero));
        var error = await Assert.ThrowsAsync<UsbDiskException>(() => new UsbDiskReader(runner, TestTools.System32()).ReadAsync());

        Assert.Equal("Disques illisibles : Accès refusé.", error.Message);
    }

    [Fact]
    public void Script_is_windows_powershell_51() => ScriptChecks.AssertPowerShell51(UsbDiskReader.Script);

    /// <summary>Le script, avec les cmdlets de stockage simulées : lecteur vide, disque sans volume, clé.</summary>
    [PowerShellFact]
    public void Script_reads_the_storage_cmdlets()
    {
        var result = PwshRunner.Run("""
            function Get-Disk {
                [pscustomobject]@{ Number = 0; FriendlyName = 'Lecteur vide'; Size = 0 }
                [pscustomobject]@{ Number = 1; FriendlyName = 'Clé é'; SerialNumber = 'S1'; Size = 32000000000; BusType = 'USB'; Path = '\\?\usb#1'; PartitionStyle = 'MBR'; Signature = [uint32]4275878552; Guid = $null; IsSystem = $false; IsBoot = $false; IsOffline = $false; IsReadOnly = $false }
                [pscustomobject]@{ Number = 5; FriendlyName = 'SSD'; SerialNumber = $null; Size = 64000000000; BusType = 'SATA'; Path = '\\?\sata#5'; PartitionStyle = 'GPT'; Signature = $null; Guid = '{ABCD}'; IsSystem = $false; IsBoot = $true; IsOffline = $true; IsReadOnly = $false }
            }
            function Get-Partition { param($DiskNumber, $ErrorAction)
                if ($DiskNumber -eq 1) {
                    [pscustomobject]@{ PartitionNumber = 1; DriveLetter = [char]'E'; Size = 31000000000; AccessPaths = @('E:\', '\\?\Volume{x}\'); GptType = $null; MbrType = 12 }
                    [pscustomobject]@{ PartitionNumber = 2; DriveLetter = [char]0; Size = 1000; AccessPaths = $null; GptType = $null; MbrType = 66 }
                }
            }
            function Get-Volume { param([Parameter(ValueFromPipeline)]$Partition)
                process { if ($Partition.PartitionNumber -eq 1) { [pscustomobject]@{ FileSystemLabel = 'Données'; FileSystem = 'exFAT'; SizeRemaining = 1000000000 } } }
            }

            """ + UsbDiskReader.Script);

        Assert.True(result.Succeeded, result.Output);
        var disks = UsbDiskReader.Parse(result.Output)!;
        Assert.Equal([1, 5], disks.Select(d => d.Number));
        Assert.Equal("Clé é", disks[0].Model);
        Assert.Equal("4275878552", disks[0].DiskId);
        Assert.True(disks[0].IsDynamic);
        Assert.Equal([@"E:\"], disks[0].Partitions[0].AccessPaths);
        Assert.Equal('E', disks[0].Partitions[0].Letter);
        Assert.Equal("Données", disks[0].Partitions[0].Label);
        Assert.Null(disks[0].Partitions[1].Letter);
        Assert.Equal("{abcd}", disks[1].DiskId);
        Assert.True(disks[1].IsSystem);
        Assert.True(disks[1].IsOffline);
        Assert.Empty(disks[1].Partitions);
    }

    [Theory]
    [InlineData("WIN11 PRO", null)]
    [InlineData("Été 2026", null)]
    [InlineData("", "Étiquette vide.")]
    [InlineData("DOUZE LETTRE", "Étiquette de 12 caractères : 11 au plus.")]
    [InlineData("A/B:C", "Caractères refusés dans l'étiquette : / :")]
    public void Label_follows_fat32(string label, string? expected) => Assert.Equal(expected, UsbVolumeLabel.Validate(label));

    [Theory]
    [InlineData("CCCOMA_X64FRE_FR-FR_DV9", "CCCOMA_X64F")]
    [InlineData("Poste: Bureau", "Poste_ Bure")]
    [InlineData("  ", "WINDOWS")]
    [InlineData(null, "WINDOWS")]
    public void Label_is_suggested(string? name, string expected)
    {
        Assert.Equal(expected, UsbVolumeLabel.Suggest(name));
        Assert.Null(UsbVolumeLabel.Validate(UsbVolumeLabel.Suggest(name)));
    }
}
