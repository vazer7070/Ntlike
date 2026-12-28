using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Démarrage réseau, disque virtuel, capture automatique, pilotes par modèle et kit réseau.</summary>
internal sealed class FogDeployRuleCases : IRuleCaseSource
{
    private const IssueSeverity Error = IssueSeverity.Error;
    private const IssueSeverity Warning = IssueSeverity.Warning;
    private const IssueSeverity Info = IssueSeverity.Info;

    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>(StringComparer.Ordinal)
    {
        ["PXE-101 aucun serveur DHCP"] = Pxe("NTL-PXE-101", Warning, "dhcpServers", o => o.DhcpServers = DhcpServerKinds.None),
        ["PXE-102 serveur inconnu"] = Pxe("NTL-PXE-102", Warning, "serverAddress", o => o.ServerAddress = null),
        ["PXE-103 serveur"] = Pxe("NTL-PXE-103", Error, "serverAddress", o => o.ServerAddress = "http://fog"),
        ["PXE-103 adresse incomplète"] = Pxe("NTL-PXE-103", Error, "serverAddress", o => o.ServerAddress = "192.168.1.300"),
        ["PXE-104 étendue"] = Pxe("NTL-PXE-104", Error, "subnet", o => o.Subnet = "192.168.1"),
        ["PXE-104 passerelle"] = Pxe("NTL-PXE-104", Error, "gateway", o => o.Gateway = "routeur"),
        ["PXE-104 DNS"] = Pxe("NTL-PXE-104", Error, "dnsServers[0]", o => o.DnsServers.Add("dns.contoso.local")),
        ["PXE-105 masque"] = Pxe("NTL-PXE-105", Error, "subnetMask", o => o.SubnetMask = "255.0.255.0"),
        ["PXE-106 plage inversée"] = Pxe("NTL-PXE-106", Error, "rangeStart", o => Range(o, "192.168.1.200", "192.168.1.100")),
        ["PXE-106 plage hors du réseau"] = Pxe("NTL-PXE-106", Error, "rangeStart", o => Range(o, "192.168.2.100", "192.168.2.200")),
        ["PXE-107 fichier de démarrage"] = Pxe("NTL-PXE-107", Error, "uefiX64BootFile", o => o.UefiX64BootFile = "snp\"only.efi"),
        ["PXE-108 démarrage HTTP"] = Pxe("NTL-PXE-108", Error, "httpBootUrl", o => o.HttpBootUrl = "tftp://fog/"),
        ["PXE-109 plage incomplète"] = Pxe("NTL-PXE-109", Warning, "rangeStart", o => o.RangeStart = "192.168.1.100"),

        ["VHD-101 chemin"] = Disk("NTL-VHD-101", Error, "path", o => o.Path = @"C:\VM\poste?.vhdx"),
        ["VHD-101 nom réservé"] = Disk("NTL-VHD-101", Error, "path", o => o.Path = @"C:\VM\NUL.vhdx"),
        ["VHD-102 taille nulle"] = Disk("NTL-VHD-102", Error, "sizeGb", o => o.SizeGb = 0),
        ["VHD-102 limite du format VHD"] = Disk("NTL-VHD-102", Error, "sizeGb", o => { o.Path = @"C:\VM\poste.vhd"; o.SizeGb = 4000; }),
        ["VHD-103 petit disque"] = Disk("NTL-VHD-103", Warning, "sizeGb", o => o.SizeGb = 12),
        ["VHD-104 index"] = Disk("NTL-VHD-104", Error, "editionIndex", o => o.EditionIndex = 0),

        ["FOG-130 nom de l'hôte"] = Capture("NTL-FOG-130", Warning, "hostName", o => o.HostName = "Capture des postes"),
        ["FOG-131 mémoire"] = Capture("NTL-FOG-131", Error, "memoryMb", o => o.MemoryMb = 0),
        ["FOG-132 peu de mémoire"] = Capture("NTL-FOG-132", Warning, "memoryMb", o => o.MemoryMb = 512),
        ["FOG-133 disque"] = Capture("NTL-FOG-133", Error, "diskSizeGb", o => o.DiskSizeGb = 0),
        ["FOG-134 petit disque"] = Capture("NTL-FOG-134", Warning, "diskSizeGb", o => o.DiskSizeGb = 10),
        ["FOG-135 index"] = Capture("NTL-FOG-135", Error, "editionIndex", o => o.EditionIndex = 0),
        ["FOG-136 délai"] = Capture("NTL-FOG-136", Error, "timeoutMinutes", o => o.TimeoutMinutes = 0),
        ["FOG-146 système de fichiers"] = LinuxCapture("NTL-FOG-146", Error, "deployment.fog.capture.fileSystem", p => p.Deployment.Fog.Capture.FileSystem = "zfs"),
        ["FOG-147 échange"] = LinuxCapture("NTL-FOG-147", Error, "deployment.fog.capture.swapMb", p => p.Deployment.Fog.Capture.SwapMb = -1),
        ["FOG-151 image directe sans SSH"] = LinuxCapture("NTL-FOG-151", Warning, "deployment.fog.capture.method", p => p.Deployment.Fog.Ssh.Enabled = false),
        ["FOG-143 nœud sans compte"] = LinuxCapture("NTL-FOG-143", Warning, "deployment.fog.capture.ssh.userName", p => p.Deployment.Fog.Capture.Ssh = new() { Enabled = true, HostKeyFingerprint = "SHA256:47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU" }),
        ["FOG-144 empreinte du serveur, image Linux"] = LinuxCapture("NTL-FOG-144", Warning, "deployment.fog.ssh.hostKeyFingerprint", p => p.Deployment.Fog.Ssh = new() { Enabled = true, UserName = "ntlike", KeyFile = "cle" }),
        ["FOG-143 envoi sans compte, sans FOG"] = new("NTL-FOG-143", Warning, p =>
        {
            p.System = PresetSystem.Linux;
            p.Deployment.Pxe.ServerAddress = "192.168.1.10";
            p.Deployment.Pxe.Linux.Enabled = p.Deployment.Pxe.Linux.Publish = true;
            p.Deployment.Fog.Ssh = new() { Enabled = true, HostKeyFingerprint = "SHA256:47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU" };
        }, "deployment.fog.ssh.userName"),
        ["FOG-148 type d'image"] = LinuxCapture("NTL-FOG-148", Warning, "deployment.fog.imageTypeId", p => p.Deployment.Fog.ImageTypeId = 4),
        ["FOG-149 aucun compte"] = LinuxCapture("NTL-FOG-149", Warning, "linux.identity.accounts", p => p.Linux.Identity.Accounts.Clear()),
        ["FOG-150 nom du preset"] = LinuxCapture("NTL-FOG-150", IssueSeverity.Info, "linux.identity.hostName", p => p.Linux.Identity.HostName = "PC-{SERIAL:8}"),

        ["FOG-137 modèle sans nom"] = Drivers("NTL-FOG-137", Error, "models[0].model", o => o.Models[0].Model = " "),
        ["FOG-138 modèle sans dossier"] = Drivers("NTL-FOG-138", Error, "models[0].path", o => o.Models[0].Path = ""),
        ["FOG-139 aucun modèle"] = Drivers("NTL-FOG-139", Warning, "models", o => o.Models.Clear()),
        ["FOG-140 dossier du serveur"] = Drivers("NTL-FOG-140", Error, "serverDirectory", o => o.ServerDirectory = "images/drivers"),
        ["FOG-140 dossier parent"] = Drivers("NTL-FOG-140", Error, "serverDirectory", o => o.ServerDirectory = "/images/../etc"),
        ["FOG-141 serveur SSH"] = Ssh("NTL-FOG-141", Error, "host", o => o.Host = "ssh://fog"),
        ["FOG-142 port SSH"] = Ssh("NTL-FOG-142", Error, "port", o => o.Port = 70000),
        ["FOG-143 compte SSH"] = Ssh("NTL-FOG-143", Warning, "userName", o => o.UserName = null),
        ["FOG-143 mot de passe SSH"] = Ssh("NTL-FOG-143", Warning, "password", o => o.Password = null),
        ["FOG-144 empreinte absente"] = Ssh("NTL-FOG-144", Warning, "hostKeyFingerprint", o => o.HostKeyFingerprint = null),
        ["FOG-145 empreinte"] = Ssh("NTL-FOG-145", Error, "hostKeyFingerprint", o => o.HostKeyFingerprint = "MD5:16:27:ac"),

        ["WDS-105 compte écrit"] = new("NTL-WDS-105", Warning, p =>
        {
            var wds = p.Deployment.Wds;
            wds.Enabled = true;
            wds.ConfigureClientUnattend = wds.AllowHandsFreeOverride = true;
            wds.ClientUsername = "svc-wds";
            wds.ClientPassword = SecretValue.PromptAtBuild();
        }, "deployment.wds.clientPassword"),
        ["NET-114 petite partition de récupération"] = new("NTL-NET-114", Warning, p =>
        {
            p.Deployment.Network.Enabled = true;
            p.Deployment.Network.SharePath = @"\\srv01\NTLikeDeploy$";
            p.Deployment.Network.DiskLayout = DiskLayoutKind.UefiGptWithRecovery;
            p.Unattend.RecoveryPartitionSizeMb = 300;
        }, "unattend.recoveryPartitionSizeMb"),
        ["NET-115 tailles du disque"] = new("NTL-NET-115", Error, p => KitDisk(p, new() { MinSizeGb = 500, MaxSizeGb = 250 }), "deployment.network.targetDisk.minSizeGb"),
        ["NET-116 disque USB"] = new("NTL-NET-116", Warning, p => KitDisk(p, new() { Choice = TargetDiskChoice.Only, AllowUsb = true }), "deployment.network.targetDisk.allowUsb"),
        ["UNATT-180 tailles du disque"] = new("NTL-UNATT-180", Error, p => SetupDisk(p, new() { MinSizeGb = 0 }), "unattend.targetDisk.minSizeGb"),
        ["UNATT-181 disque USB"] = new("NTL-UNATT-181", Warning, p => SetupDisk(p, new() { AllowUsb = true }), "unattend.targetDisk.allowUsb"),
        ["UNATT-111 règle du disque"] = new("NTL-UNATT-111", Info, p => SetupDisk(p, new() { Choice = TargetDiskChoice.Smallest }), "unattend.targetDisk"),
        ["FOG-070 tailles du disque"] = new("NTL-FOG-070", Error, p => FogDisk(p, new() { MinSizeGb = 500, MaxSizeGb = 250 }), "deployment.fog.publish.targetDisk.minSizeGb"),
        ["FOG-071 règle plus précise que FOG"] = new("NTL-FOG-071", Warning, p => FogDisk(p, new() { Choice = TargetDiskChoice.NvmeThenSsd }), "deployment.fog.publish.targetDisk"),
        ["FOG-072 règle sans groupe"] = new("NTL-FOG-072", Info, p => FogDisk(p, new() { Choice = TargetDiskChoice.Only }), "deployment.fog.publish.targetDisk"),
    };

    private static void KitDisk(Preset p, TargetDiskOptions disk)
    {
        p.Deployment.Network.Enabled = true;
        p.Deployment.Network.SharePath = @"\\srv01\NTLikeDeploy$";
        p.Deployment.Network.TargetDisk = disk;
    }

    private static void SetupDisk(Preset p, TargetDiskOptions disk)
    {
        p.Unattend.Enabled = true;
        p.Unattend.DiskLayout = DiskLayoutKind.UefiGpt;
        p.Unattend.TargetDisk = disk;
    }

    private static void FogDisk(Preset p, TargetDiskOptions disk)
    {
        p.Deployment.Fog.Enabled = p.Deployment.Fog.Publish.Enabled = true;
        p.Deployment.Fog.Publish.TargetDisk = disk;
    }

    private static RuleCase Pxe(string code, IssueSeverity severity, string path, Action<PxeOptions> change) => new(code, severity, p =>
    {
        p.Deployment.Pxe.Enabled = true;
        p.Deployment.Pxe.ServerAddress = "192.168.1.10";
        change(p.Deployment.Pxe);
    }, "deployment.pxe." + path);

    private static void Range(PxeOptions options, string start, string end)
    {
        options.Subnet = "192.168.1.0";
        options.RangeStart = start;
        options.RangeEnd = end;
    }

    private static RuleCase Disk(string code, IssueSeverity severity, string path, Action<VirtualDiskOptions> change) => new(code, severity, p =>
    {
        p.Output.VirtualDisk.Enabled = true;
        change(p.Output.VirtualDisk);
    }, "output.virtualDisk." + path);

    private static RuleCase Capture(string code, IssueSeverity severity, string path, Action<FogCaptureOptions> change) => new(code, severity, p =>
    {
        Fog(p).Capture.Enabled = true;
        change(p.Deployment.Fog.Capture);
    }, "deployment.fog.capture." + path);

    private static RuleCase LinuxCapture(string code, IssueSeverity severity, string path, Action<Preset> change) => new(code, severity, p =>
    {
        p.System = PresetSystem.Linux;
        p.Linux.Identity.Accounts.Add(new() { Name = "marie", Password = SecretValue.PromptAtBuild() });
        Fog(p).Capture.Enabled = true;
        change(p);
    }, path);

    private static RuleCase Drivers(string code, IssueSeverity severity, string path, Action<FogModelDriverOptions> change) => new(code, severity, p =>
    {
        var drivers = Fog(p).ModelDrivers;
        drivers.Enabled = true;
        drivers.Models.Add(new FogModelDrivers { Model = "Latitude 5450", Path = @"D:\Pilotes\5450" });
        change(drivers);
    }, "deployment.fog.modelDrivers." + path);

    private static RuleCase Ssh(string code, IssueSeverity severity, string path, Action<FogSshOptions> change) => new(code, severity, p =>
    {
        var ssh = Fog(p).Ssh;
        ssh.Enabled = true;
        ssh.UserName = "ntlike";
        ssh.Password = SecretValue.PromptAtBuild();
        ssh.HostKeyFingerprint = "SHA256:47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU";
        change(ssh);
    }, "deployment.fog.ssh." + path);

    private static FogOptions Fog(Preset p)
    {
        p.Deployment.Fog.Enabled = true;
        p.Deployment.Fog.ServerUrl = "https://fog.contoso.local/fog";
        p.Deployment.Fog.ClientMsiPath = @"C:\FOG\fog-agent.msi";
        return p.Deployment.Fog;
    }
}
