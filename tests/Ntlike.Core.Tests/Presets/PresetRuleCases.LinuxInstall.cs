using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles de l'installation sans question.</summary>
internal sealed class LinuxInstallRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LINS-101 sans nom"] = LinuxRuleCase.Of("NTL-LINS-101", Error, "install.profiles[0].name", l => l.Install.Profiles.Add(new())),
        ["LINS-102 taille"] = LinuxRuleCase.Of("NTL-LINS-102", Error, "install.efiMegabytes", l => l.Install.EfiMegabytes = 0),
        ["LINS-102 taille d'une partition"] = LinuxRuleCase.Of("NTL-LINS-102", Error, "install.partitions[0].megabytes", l => Partition(l, "/").Megabytes = -5),
        ["LINS-103 groupe LVM"] = LinuxRuleCase.Of("NTL-LINS-103", Error, "install.volumeGroup", l => l.Install.VolumeGroup = "mon groupe"),
        ["LINS-103 volume logique"] = LinuxRuleCase.Of("NTL-LINS-103", Error, "install.partitions[0].name", l => Partition(l, "/").Name = "-a"),
        ["LINS-104 disques du RAID"] = LinuxRuleCase.Of("NTL-LINS-104", Error, "install.raid", l => { l.Install.Raid = LinuxRaid.Raid5; l.Install.MoreDisks.Add("smallest"); }),
        ["LINS-105 RAID et contenu gardé"] = LinuxRuleCase.Of(
            "NTL-LINS-105", Error, "install.keepExisting", l => { l.Install.Raid = LinuxRaid.Raid1; l.Install.MoreDisks.Add("smallest"); l.Install.KeepExisting = true; }),
        ["LINS-106 sans racine"] = LinuxRuleCase.Of("NTL-LINS-106", Error, "install.partitions", l => Partition(l, "/home")),
        ["LINS-107 point de montage"] = LinuxRuleCase.Of("NTL-LINS-107", Error, "install.partitions[1].mount", l => { Partition(l, "/"); Partition(l, "home"); }),
        ["LINS-108 deux fois"] = LinuxRuleCase.Of("NTL-LINS-108", Error, "install.partitions[1].mount", l => { Partition(l, "/"); Partition(l, "/").Megabytes = 1000; }),
        ["LINS-109 partition à garder"] = LinuxRuleCase.Of("NTL-LINS-109", Error, "install.partitions[1].device", l => { Partition(l, "/"); Partition(l, "/home").Keep = true; }),
        ["LINS-110 phrase lisible"] = LinuxRuleCase.Of("NTL-LINS-110", Warning, "install.diskPassphrase", l => Enable(l).DiskPassphrase = Secret()),
        ["LINS-110 phrase lisible par un profil"] = LinuxRuleCase.Of(
            "NTL-LINS-110", Warning, "install.diskPassphrase", l => { Enable(l).DiskPassphrase = Secret(); l.Install.AnswerFile = "a.yaml"; l.Install.Profiles.Add(new() { Name = "Salle" }); }),
        ["LINS-111 sans chiffrement"] = LinuxRuleCase.Of("NTL-LINS-111", Warning, "install.eraseDisk", l => Enable(l).EraseDisk = true),
        ["LINS-112 TPM seul"] = LinuxRuleCase.Of("NTL-LINS-112", Warning, "install.tpm", l => Enable(l).Tpm = true, LinuxSamples.UbuntuServer()),
        ["LINS-113 aucun compte"] = LinuxRuleCase.Of("NTL-LINS-113", Warning, "install.enabled", l => Enable(l)),
        ["LINS-114 installeur"] = LinuxRuleCase.Of("NTL-LINS-114", Warning, "install.enabled", l => Enable(l), new() { Kind = LinuxSamples.UbuntuDesktop().Kind }),
        ["LINS-115 disque"] = LinuxRuleCase.Of("NTL-LINS-115", Warning, "install.partitions[1].disk", l => { Partition(l, "/"); Partition(l, "/home").Disk = 2; }),
        ["LINS-116 deux fois le reste"] = LinuxRuleCase.Of("NTL-LINS-116", Error, "install.partitions[1].megabytes", l => { Partition(l, "/"); Partition(l, "/home"); }),
        ["LINS-116 à côté du groupe LVM"] = LinuxRuleCase.Of(
            "NTL-LINS-116", Error, "install.partitions[1].megabytes", l => { Partition(l, "/").Lvm = true; l.Install.Partitions[0].Megabytes = 9000; Partition(l, "/srv").Lvm = false; }),
        ["LINS-118 partition gardée"] = LinuxRuleCase.Of(
            "NTL-LINS-118", Warning, "install.partitions[1].keep",
            l => { l.Install.DiskPassphrase = Secret(); Partition(l, "/"); Partition(l, "/home").Keep = true; l.Install.Partitions[1].Device = "donnees"; }),
        ["LINS-117 système de fichiers"] = LinuxRuleCase.Of("NTL-LINS-117", Warning, "install.fileSystem", l => l.Install.FileSystem = "reiserfs"),
        ["LINS-120 question gardée"] = LinuxRuleCase.Of(
            "NTL-LINS-120", Warning, "install.keepExisting", l => { Enable(l).KeepExisting = true; l.Install.Layout = LinuxDiskLayout.Lvm; }, LinuxSamples.DebianInstaller()),
        ["LINS-121 autre disque"] = LinuxRuleCase.Of(
            "NTL-LINS-121", Warning, "install.partitions", l => { Enable(l).MoreDisks.Add("smallest"); Partition(l, "/"); Partition(l, "/home").Disk = 2; }, LinuxSamples.DebianInstaller()),
        ["LINS-122 ZFS"] = LinuxRuleCase.Of("NTL-LINS-122", Error, "install.fileSystem", l => Enable(l).FileSystem = "zfs", LinuxSamples.DebianInstaller()),
        ["LINS-121 autre disque, Mint"] = LinuxRuleCase.Of(
            "NTL-LINS-121", Warning, "install.partitions", l => { Enable(l).MoreDisks.Add("smallest"); Partition(l, "/"); Partition(l, "/home").Disk = 2; }, LinuxSamples.Mint()),
        ["LINS-122 ZFS sur LVM"] = LinuxRuleCase.Of(
            "NTL-LINS-122", Error, "install.fileSystem", l => { Enable(l).FileSystem = "zfs"; l.Install.VolumeGroup = "vg"; Partition(l, "/"); }, LinuxSamples.UbuntuServer()),
        ["LINS-135 échange et ZFS"] = LinuxRuleCase.Of("NTL-LINS-135", Warning, "install.fileSystem", l => (Enable(l).FileSystem, l.Install.SwapMegabytes) = ("zfs", 0), LinuxSamples.UbuntuServer()),
        ["LINS-122 ZFS, Mint"] = LinuxRuleCase.Of("NTL-LINS-122", Error, "install.fileSystem", l => Enable(l).FileSystem = "zfs", LinuxSamples.Mint()),
        ["LINS-122 ZFS d'un profil"] = LinuxRuleCase.Of("NTL-LINS-122", Error, "install.profiles[0]", l => Enable(l).Profiles.Add(new() { Name = "Salle", FileSystem = "zfs" }), LinuxSamples.DebianInstaller()),
        ["LINS-123 RAID"] = LinuxRuleCase.Of("NTL-LINS-123", Error, "install.raid", l => { Enable(l).Raid = LinuxRaid.Raid1; l.Install.MoreDisks.Add("smallest"); }, LinuxSamples.Mint()),
        ["LINS-125 chiffres"] = LinuxRuleCase.Of("NTL-LINS-125", Error, "identity.accounts[0].name", l => l.Identity.Accounts.Add(new() { Name = "1234", Password = Secret() }), LinuxSamples.Arch()),
        ["LINS-130 données aléatoires"] = LinuxRuleCase.Of(
            "NTL-LINS-130", Warning, "install.eraseDisk", l => { Enable(l).EraseDisk = true; l.Install.DiskPassphrase = Secret(); }, LinuxSamples.UbuntuServer()),
        ["LINS-131 premier démarrage"] = LinuxRuleCase.Of("NTL-LINS-131", Warning, "install.oem", l => Enable(l).Oem = true, LinuxSamples.UbuntuServer()),
        ["LINS-132 chargeur"] = LinuxRuleCase.Of("NTL-LINS-132", Warning, "install.bootloader", l => Enable(l).Bootloader = "none", LinuxSamples.UbuntuServer()),
        ["LINS-133 cloud-init"] = LinuxRuleCase.Of(
            "NTL-LINS-133", Warning, "install.extra", l => { Enable(l).Extra = "snaps: [{name: code}]"; l.Packages.Remove.Add("cloud-init"); }, LinuxSamples.UbuntuServer()),
        ["LINS-134 RAID chiffré"] = LinuxRuleCase.Of(
            "NTL-LINS-134", Error, "install.raid", l => { Enable(l).Raid = LinuxRaid.Raid1; l.Install.MoreDisks.Add("smallest"); l.Install.DiskPassphrase = Secret(); }, LinuxSamples.DebianInstaller()),
        ["LINS-136 partition EFI"] = LinuxRuleCase.Of("NTL-LINS-136", Warning, "install.efiMegabytes", l => Enable(l).EfiMegabytes = 20, LinuxSamples.DebianInstaller()),
        ["LINS-137 étiquettes"] = LinuxRuleCase.Of(
            "NTL-LINS-137", Warning, "install.partitions[1].label",
            l => { Enable(l); Partition(l, "/").Label = "poste"; Partition(l, "/home").Label = "poste"; l.Install.Partitions[0].Megabytes = 9000; }, LinuxSamples.DebianInstaller()),
        ["LINS-140 ZFS"] = LinuxRuleCase.Of("NTL-LINS-140", Error, "install.fileSystem", l => Enable(l).FileSystem = "zfs", LinuxSamples.AlmaLinux()),
        ["LINS-141 btrfs"] = LinuxRuleCase.Of("NTL-LINS-141", Warning, "install.fileSystem", l => Enable(l).FileSystem = "btrfs", LinuxSamples.AlmaLinux() with { Version = "9.8" }),
        ["LINS-142 sans paquets"] = LinuxRuleCase.Of("NTL-LINS-142", Warning, "install.offline", l => Enable(l).Offline = true, LinuxSamples.AlmaLinux() with { Edition = "boot" }),
        ["LINS-143 pilotes"] = LinuxRuleCase.Of("NTL-LINS-143", Warning, "install.thirdParty", l => Enable(l).ThirdParty = true, LinuxSamples.AlmaLinux()),
        ["LINS-126 étiquette"] = LinuxRuleCase.Of("NTL-LINS-126", Warning, "install.partitions[1].label", l => { Enable(l); Partition(l, "/"); l.Install.Partitions[0].Label = "racine-du-poste"; Partition(l, "/data").FileSystem = "xfs"; l.Install.Partitions[1].Label = "donnees-longues"; l.Install.Partitions[1].Megabytes = 9000; }, LinuxSamples.Arch()),
        ["LINS-141 F2FS"] = LinuxRuleCase.Of("NTL-LINS-141", Warning, "install.fileSystem", l => Enable(l).FileSystem = "f2fs", LinuxSamples.AlmaLinux()),
        ["LINS-145 paquets"] = LinuxRuleCase.Of("NTL-LINS-145", Warning, "install.mirror", l => Enable(l), LinuxSamples.AlmaLinux() with { Distribution = "rhel", Edition = "boot" }),
        ["LINS-146 racine gardée"] = LinuxRuleCase.Of("NTL-LINS-146", Warning, "install.partitions", l => { Enable(l); var root = Partition(l, "/"); root.Keep = true; root.Device = "2"; }, LinuxSamples.AlmaLinux()),
        ["LINS-150 F2FS, Agama"] = LinuxRuleCase.Of("NTL-LINS-150", Error, "install.fileSystem", l => Enable(l).FileSystem = "f2fs", LinuxSamples.Leap16()),
        ["LINS-150 JFS, Agama"] = LinuxRuleCase.Of("NTL-LINS-150", Error, "install.fileSystem", l => Enable(l).FileSystem = "jfs", LinuxSamples.Leap16()),
        ["LINS-144 sans /boot"] = LinuxRuleCase.Of("NTL-LINS-144", Warning, "install.bootMegabytes", l => { Enable(l).Layout = LinuxDiskLayout.Lvm; l.Install.BootMegabytes = 0; }, LinuxSamples.AlmaLinux()),
        ["LINS-144 /boot en F2FS"] = LinuxRuleCase.Of("NTL-LINS-144", Warning, "install.partitions", l => { Enable(l); Partition(l, "/"); Partition(l, "/boot").FileSystem = "f2fs"; }, LinuxSamples.AlmaLinux()),
        ["LINS-150 ZFS"] = LinuxRuleCase.Of("NTL-LINS-150", Error, "install.fileSystem", l => Enable(l).FileSystem = "zfs", LinuxSamples.Leap16()),
        ["LINS-150 F2FS"] = LinuxRuleCase.Of("NTL-LINS-150", Error, "install.fileSystem", l => Enable(l).FileSystem = "f2fs", LinuxSamples.Leap15()),
        ["LINS-151 sans paquets"] = LinuxRuleCase.Of("NTL-LINS-151", Warning, "install.offline", l => Enable(l).Offline = true, LinuxSamples.Leap16() with { Edition = "online" }),
        ["LINS-152 JSON"] = LinuxRuleCase.Of("NTL-LINS-152", Error, "install.extra", l => Enable(l).Extra = "{", LinuxSamples.Leap16()),
        ["LINS-152 XML"] = LinuxRuleCase.Of("NTL-LINS-152", Error, "install.extra", l => Enable(l).Extra = "<a>", LinuxSamples.Leap15()),
        ["LINS-153 pilotes"] = LinuxRuleCase.Of("NTL-LINS-153", Warning, "install.thirdParty", l => Enable(l).ThirdParty = true, LinuxSamples.Leap16()),
        ["LINS-160 ZFS"] = LinuxRuleCase.Of("NTL-LINS-160", Error, "install.fileSystem", l => Enable(l).FileSystem = "zfs", LinuxSamples.Arch()),
        ["LINS-161 sans paquets"] = LinuxRuleCase.Of("NTL-LINS-161", Warning, "install.offline", l => Enable(l).Offline = true, LinuxSamples.Arch()),
        ["LINS-119 partition"] = LinuxRuleCase.Of("NTL-LINS-119", Warning, "install.bootloader", l => Enable(l).Bootloader = "/dev/nvme0n1p2", LinuxSamples.Leap16()),
        ["LINS-124 UEFI"] = LinuxRuleCase.Of("NTL-LINS-124", Warning, "install.bootloader", l => Enable(l).Bootloader = "/dev/sdb", LinuxSamples.Leap15()),
        ["LINS-127 un seul disque"] = LinuxRuleCase.Of("NTL-LINS-127", Warning, "install.bootloader", l => { Enable(l).Raid = LinuxRaid.Raid1; l.Install.MoreDisks.Add("smallest"); l.Install.Bootloader = "/dev/sdb"; }, LinuxSamples.AlmaLinux()),
        ["LINS-154 enregistrement"] = LinuxRuleCase.Of("NTL-LINS-154", Warning, "install.updates", l => Enable(l).Updates = true, LinuxSamples.Leap15() with { Distribution = "sles" }),
        ["LINS-155 micrologiciel"] = LinuxRuleCase.Of("NTL-LINS-155", Warning, "install.firmware", l => Enable(l).Firmware = Ntlike.Core.Linux.Install.LinuxFirmware.Bios, LinuxSamples.Leap16()),
        ["LINS-156 paquets, YaST"] = LinuxRuleCase.Of("NTL-LINS-156", Warning, "install.mirror", l => Enable(l), LinuxSamples.Leap15() with { Distribution = "sles", Edition = "netinst" }),
        ["LINS-156 paquets, Agama"] = LinuxRuleCase.Of("NTL-LINS-156", Warning, "install.mirror", l => Enable(l), LinuxSamples.Leap16() with { Distribution = "sles", Edition = "online" }),
        ["LINS-164 pilotes"] = LinuxRuleCase.Of("NTL-LINS-164", Warning, "install.thirdParty", l => Enable(l).ThirdParty = true, LinuxSamples.Arch()),
        ["LINS-163 bureau"] = LinuxRuleCase.Of("NTL-LINS-163", Warning, "install.variant", l => Enable(l).Variant = "cosmic", LinuxSamples.Arch() with { Version = "2025.08.01" }),
        ["LINS-162 JSON"] = LinuxRuleCase.Of("NTL-LINS-162", Error, "install.extra", l => Enable(l).Extra = "[]", LinuxSamples.Arch()),
    };

    private static LinuxInstallOptions Enable(LinuxOptions options)
    {
        options.Install.Enabled = true;
        return options.Install;
    }

    private static SecretValue Secret() => new() { Storage = SecretStorage.Prompt };

    private static LinuxPartition Partition(LinuxOptions options, string mount)
    {
        options.Install.Layout = LinuxDiskLayout.Custom;
        var partition = new LinuxPartition { Mount = mount };
        options.Install.Partitions.Add(partition);
        return partition;
    }
}
