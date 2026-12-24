using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Presets;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles des paquets.</summary>
internal sealed class LinuxPackageRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LPKG-101 nom"] = LinuxRuleCase.Of("NTL-LPKG-101", Error, "packages.remove[0]", l => l.Packages.Remove.Add("-x")),
        ["LPKG-101 ajout"] = LinuxRuleCase.Of("NTL-LPKG-101", Error, "packages.install[0]", l => l.Packages.Install.Add("deux mots")),
        ["LPKG-101 retenue"] = LinuxRuleCase.Of("NTL-LPKG-101", Error, "packages.hold[0]", l => l.Packages.Hold.Add("nom=")),
        ["LPKG-102 retiré et ajouté"] = LinuxRuleCase.Of("NTL-LPKG-102", Warning, "packages.install[0]", l => { l.Packages.Remove.Add("htop"); l.Packages.Install.Add("htop=3.4"); }),
        ["LPKG-103 groupe inconnu"] = LinuxRuleCase.Of("NTL-LPKG-103", Error, "packages.removeGroups[0]", l => l.Packages.RemoveGroups.Add("inconnu")),
        ["LPKG-103 ajout"] = LinuxRuleCase.Of("NTL-LPKG-103", Error, "packages.installGroups[0]", l => l.Packages.InstallGroups.Add("inconnu:full")),
        ["LPKG-104 groupe vide"] = LinuxRuleCase.Of("NTL-LPKG-104", Warning, "packages.removeGroups[0]", l => l.Packages.RemoveGroups.Add("ubuntu-pro"), LinuxSamples.AlmaLinux()),
        ["LPKG-105 bloqué et ajouté"] = LinuxRuleCase.Of("NTL-LPKG-105", Warning, "packages.install[0]", l => { l.Packages.Block.Add("tel*"); l.Packages.Install.Add("telnet"); }),
        ["LPKG-106 retrait dangereux"] = LinuxRuleCase.Of("NTL-LPKG-106", Warning, "packages.remove[0]", l => l.Packages.Remove.Add("systemd"), LinuxSamples.UbuntuServer()),
        ["LPKG-106 motif"] = LinuxRuleCase.Of("NTL-LPKG-106", Warning, "packages.removeOnly[0]", l => l.Packages.RemoveOnly.Add("grub*"), LinuxSamples.UbuntuServer()),
        ["LPKG-107 fichier"] = LinuxRuleCase.Of("NTL-LPKG-107", Error, "packages.files[0]", l => l.Packages.Files.Add(@"D:\Paquets\x.rpm"), LinuxSamples.UbuntuServer()),
        ["LPKG-108 chemin"] = LinuxRuleCase.Of("NTL-LPKG-108", Error, "packages.excludeFiles[0]", l => l.Packages.ExcludeFiles.Add("!usr/share/doc")),
        ["LPKG-109 langue"] = LinuxRuleCase.Of("NTL-LPKG-109", Error, "packages.languages[0]", l => l.Packages.Languages.Add("français")),
        ["LPKG-110 Arch"] = LinuxRuleCase.Of("NTL-LPKG-110", Warning, "packages.upgrade", l => l.Packages.Install.Add("htop"), LinuxSamples.Arch()),
        ["LPKG-111 Arch"] = LinuxRuleCase.Of("NTL-LPKG-111", Warning, "packages.automaticUpdates", l => l.Packages.AutomaticUpdates = LinuxAutomaticUpdates.Security, LinuxSamples.Arch()),
        ["LPKG-111 Tumbleweed"] = LinuxRuleCase.Of("NTL-LPKG-111", Warning, "packages.upgrade", l => l.Packages.Upgrade = LinuxUpgrade.Security,
            new() { Kind = LinuxImageKind.SuseInstaller, Family = LinuxFamily.Suse, Distribution = "opensuse-tumbleweed" }),
        ["LPKG-112 langue"] = LinuxRuleCase.Of("NTL-LPKG-112", Warning, "packages.languages", l => l.Packages.RemoveGroups.Add("other-languages")),
        ["LPKG-113 absent des dépôts"] = Unknown("NTL-LPKG-113", "packages.install[1]", l => l.Packages.Install.AddRange(["htop", "libreofice-writer"])),
        ["LPKG-114 logiciel"] = Unknown("NTL-LPKG-114", "software.items[0].source", l => l.Software.Items.Add(new LinuxSoftwareItem { Name = "Suite", Source = "libreofice-writer" })),
    };

    /// <summary>Dépôts déjà lus.</summary>
    private static RuleCase Unknown(string code, string path, Action<LinuxOptions> change) => LinuxRuleCase.Of(code, Warning, path, change) with
    {
        Context = new PresetValidationContext
        {
            LinuxImage = LinuxSamples.UbuntuServer(),
            LinuxPackages = new LinuxPackageIndex([new("htop", "3.4", "utils", 1, string.Empty), new("libreoffice-writer", "26.2", "editors", 1, string.Empty)]),
        },
    };
}

/// <summary>Règles des dépôts.</summary>
internal sealed class LinuxRepositoryRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LREP-101 nom"] = LinuxRuleCase.Of("NTL-LREP-101", Error, "repositories.add[0].name", l => l.Repositories.Add.Add(Repository(name: "a b"))),
        ["LREP-102 doublon"] = LinuxRuleCase.Of("NTL-LREP-102", Error, "repositories.add[1].name", l => l.Repositories.Add.AddRange([Repository(), Repository(url: "https://b.example/x")])),
        ["LREP-103 adresse"] = LinuxRuleCase.Of("NTL-LREP-103", Error, "repositories.add[0].url", l => l.Repositories.Add.Add(Repository(url: "x"))),
        ["LREP-103 miroir"] = LinuxRuleCase.Of("NTL-LREP-103", Error, "repositories.mirror", l => l.Repositories.Mirror = "miroir"),
        ["LREP-104 format"] = LinuxRuleCase.Of("NTL-LREP-104", Error, "repositories.add[0].url", l => l.Repositories.Add.Add(Repository(url: "https://a.example/x.repo")), LinuxSamples.UbuntuServer()),
        ["LREP-104 PPA"] = LinuxRuleCase.Of("NTL-LREP-104", Error, "repositories.add[0].url", l => l.Repositories.Add.Add(Repository(url: "ppa:a/b")), LinuxSamples.AlmaLinux()),
        ["LREP-105 PPA"] = LinuxRuleCase.Of("NTL-LREP-105", Warning, "repositories.add[0].url", l => l.Repositories.Add.Add(Repository(url: "ppa:a/b")), LinuxSamples.DebianInstaller()),
        ["LREP-106 adresse répétée"] = LinuxRuleCase.Of("NTL-LREP-106", Warning, "repositories.add[1].url", l => l.Repositories.Add.AddRange([Repository(), Repository(name: "b")])),
        ["LREP-107 empreinte"] = LinuxRuleCase.Of("NTL-LREP-107", Error, "repositories.add[0].fingerprint", l => l.Repositories.Add.Add(Repository(fingerprint: "ABCD"))),
        ["LREP-108 sans clé"] = LinuxRuleCase.Of("NTL-LREP-108", Warning, "repositories.add[0].key", l => l.Repositories.Add.Add(Repository(key: null))),
        ["LREP-109 sans empreinte"] = LinuxRuleCase.Of("NTL-LREP-109", Warning, "repositories.add[0].fingerprint", l => l.Repositories.Add.Add(Repository(fingerprint: null))),
        ["LREP-110 suite"] = LinuxRuleCase.Of("NTL-LREP-110", Error, "repositories.suites[0]", l => l.Repositories.Suites.Add("deux mots")),
        ["LREP-111 sections"] = LinuxRuleCase.Of("NTL-LREP-111", Warning, "repositories.components", l => l.Repositories.Components.Add("universe"), LinuxSamples.AlmaLinux()),
    };

    private static LinuxRepository Repository(
        string name = "a", string url = "https://a.example/deb", string? key = "https://a.example/cle.asc", string? fingerprint = "BC528686B50D79E339D3721CEB3E94ADBE1229CF") =>
        new() { Name = name, Url = url, Key = key, Fingerprint = fingerprint };
}

/// <summary>Règles des snaps et des applications Flatpak.</summary>
internal sealed class LinuxBundleRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LSNP-101 nom"] = LinuxRuleCase.Of("NTL-LSNP-101", Error, "snaps.remove[0]", l => l.Snaps.Remove.Add("Fire Fox")),
        ["LSNP-102 retiré et ajouté"] = LinuxRuleCase.Of("NTL-LSNP-102", Warning, "snaps.install[0].name", l => { l.Snaps.Remove.Add("firefox"); l.Snaps.Install.Add(new() { Name = "firefox" }); }),
        ["LSNP-103 sans snapd"] = LinuxRuleCase.Of("NTL-LSNP-103", Warning, "snaps.install", l => { l.Snaps.RemoveSnapd = true; l.Snaps.Install.Add(new() { Name = "firefox" }); }),
        ["LSNP-104 sans assertion"] = LinuxRuleCase.Of("NTL-LSNP-104", Warning, "snaps.install[0].assertion", l => l.Snaps.Install.Add(new() { Name = "x", File = @"D:\x_1.snap" })),
        ["LFLT-101 identifiant"] = LinuxRuleCase.Of("NTL-LFLT-101", Error, "flatpaks.install[0]", l => l.Flatpaks.Install.Add("-x")),
        ["LFLT-102 dépôt"] = LinuxRuleCase.Of("NTL-LFLT-102", Error, "flatpaks.remotes[0].url", l => l.Flatpaks.Remotes.Add(new() { Name = "flathub" })),
        ["LFLT-103 retirée et ajoutée"] = LinuxRuleCase.Of("NTL-LFLT-103", Warning, "flatpaks.install[0]", l => { l.Flatpaks.Remove.Add("a.b.C"); l.Flatpaks.Install.Add("a.b.C"); }),
        ["LFLT-104 fichier"] = LinuxRuleCase.Of("NTL-LFLT-104", Error, "flatpaks.files[0]", l => l.Flatpaks.Files.Add(@"D:\x.zip")),
        ["LFLT-105 sans clé"] = LinuxRuleCase.Of("NTL-LFLT-105", Warning, "flatpaks.remotes[0].url", l => l.Flatpaks.Remotes.Add(new() { Name = "a", Url = "https://a.example/repo" })),
        ["LFLT-106 sans dépôt"] = LinuxRuleCase.Of("NTL-LFLT-106", Warning, "flatpaks.install", l => l.Flatpaks.Install.Add("a.b.C"), LinuxSamples.UbuntuDesktop()),
    };
}
