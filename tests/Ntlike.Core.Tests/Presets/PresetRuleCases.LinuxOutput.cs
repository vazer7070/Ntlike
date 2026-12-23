using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles des disques, des archives et du contenu produits.</summary>
internal sealed class LinuxOutputRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LOUT-101 taille"] = LinuxRuleCase.Of("NTL-LOUT-101", Error, "output.disk.gigabytes", Disk(d => d.Gigabytes = 0)),
        ["LOUT-102 échange"] = LinuxRuleCase.Of("NTL-LOUT-102", Error, "output.disk.swapMegabytes", Disk(d => d.SwapMegabytes = -1)),
        ["LOUT-103 système de fichiers"] = LinuxRuleCase.Of("NTL-LOUT-103", Warning, "output.disk.fileSystem", Disk(d => d.FileSystem = "zfs")),
        ["LOUT-103 installation"] = LinuxRuleCase.Of("NTL-LOUT-103", Warning, "install.fileSystem", l => { Install(l); l.Install.FileSystem = "zfs"; }),
        ["LOUT-103 partition"] = LinuxRuleCase.Of("NTL-LOUT-103", Warning, "install.partitions[1].fileSystem", l =>
        {
            Install(l);
            l.Install.Layout = LinuxDiskLayout.Custom;
            l.Install.Partitions.AddRange([new() { Mount = "/" }, new() { Mount = "/data", FileSystem = "f2fs" }]);
        }),
        ["LOUT-104 RAID"] = LinuxRuleCase.Of("NTL-LOUT-104", Warning, "output.disk.partitions", l => { Install(l); l.Install.MoreDisks.Add("any"); l.Install.Raid = LinuxRaid.Raid1; }),
        ["LOUT-104 choix de l'installeur"] = LinuxRuleCase.Of("NTL-LOUT-104", Warning, "output.disk.partitions", l => { Install(l); l.Install.Layout = LinuxDiskLayout.Ask; }),
        ["LOUT-105 disque"] = LinuxRuleCase.Of("NTL-LOUT-105", Warning, "output.disk.enabled", Disk(_ => { }), LinuxSamples.DebianInstaller()),
        ["LOUT-105 archive"] = LinuxRuleCase.Of("NTL-LOUT-105", Warning, "output.archive.enabled", l => l.Output.Archive.Enabled = true, LinuxSamples.DebianInstaller()),
        ["LOUT-106 système"] = LinuxRuleCase.Of("NTL-LOUT-106", Warning, "output.variants[1]", l => { Disk(_ => { })(l); l.Output.Variants.AddRange(["ubuntu-server", "bureau"]); }, LinuxSamples.UbuntuServer()),
        ["LOUT-107 nom WSL"] = LinuxRuleCase.Of("NTL-LOUT-107", Warning, "output.archive.wsl.name", Wsl(w => w.Name = "Poste équipé")),
        ["LOUT-108 icône WSL"] = LinuxRuleCase.Of("NTL-LOUT-108", Warning, "output.archive.wsl.icon", Wsl(w => w.Icon = @"{preset}\logo.png")),
        ["LOUT-109 découpage"] = LinuxRuleCase.Of("NTL-LOUT-109", Error, "output.content.splitMegabytes", l => (l.Output.Content.Enabled, l.Output.Content.SplitMegabytes) = (true, -5)),
        ["LOUT-110 chiffrement"] = LinuxRuleCase.Of("NTL-LOUT-110", Info, "output.disk.partitions", l => { Install(l); l.Install.DiskPassphrase = SecretValue.FromPlain("phrase"); }),
        ["LOUT-111 trop petit"] = LinuxRuleCase.Of("NTL-LOUT-111", Error, "output.disk.gigabytes", Disk(d => (d.Gigabytes, d.SwapMegabytes) = (4, 8192))),
        ["LOUT-112 contenu"] = LinuxRuleCase.Of("NTL-LOUT-112", Warning, "output.content.enabled", l => l.Output.Content.Enabled = true, new LinuxImageInfo { Kind = LinuxImageKind.Disk }),
        ["LOUT-114 copie d'un disque"] = LinuxRuleCase.Of("NTL-LOUT-114", Warning, "output.disk.rebuild", Disk(d => d.Boot = LinuxDiskBoot.Uefi), new LinuxImageInfo { Kind = LinuxImageKind.Disk }),
        ["LOUT-113 aucun compte"] = LinuxRuleCase.Of("NTL-LOUT-113", Warning, "output.disk.enabled", Disk(_ => { }), LinuxSamples.UbuntuServer()),
    };

    private static Action<LinuxOptions> Disk(Action<LinuxDiskOutput> change) => l =>
    {
        l.Output.Disk.Enabled = true;
        change(l.Output.Disk);
    };

    private static Action<LinuxOptions> Wsl(Action<LinuxWslOutput> change) => l =>
    {
        (l.Output.Archive.Enabled, l.Output.Archive.Format) = (true, LinuxArchiveFormat.Wsl);
        change(l.Output.Archive.Wsl);
    };

    private static void Install(LinuxOptions linux)
    {
        (linux.Output.Disk.Enabled, linux.Output.Disk.Partitions) = (true, LinuxDiskPartitions.Install);
        linux.Install.Enabled = true;
    }
}
