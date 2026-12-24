using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Media;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles de <c>linux.media</c> et de l'ISO.</summary>
internal sealed class LinuxMediaRuleCases : IRuleCaseSource
{
    private static readonly LinuxImageInfo Fedora = LinuxSamples.AlmaLinux();

    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LMED-101 attente"] = Case("NTL-LMED-101", Error, "menuTimeout", m => m.MenuTimeout = -2),
        ["LMED-102 source vide"] = Case("NTL-LMED-102", Error, "copy[0].source", m => m.Copy.Add(new() { Path = "/a" })),
        ["LMED-102 source vide pour l'initramfs"] = Case("NTL-LMED-102", Error, "initrdFiles[0].source", m => m.InitrdFiles.Add(new() { Path = "/a" })),
        ["LMED-103 hors du support"] = Case("NTL-LMED-103", Error, "copy[0].path", m => m.Copy.Add(new() { Source = @"C:\a", Path = "/../a" })),
        ["LMED-103 initramfs sans chemin"] = Case("NTL-LMED-103", Error, "initrdFiles[0].path", m => m.InitrdFiles.Add(new() { Source = @"C:\a" })),
        ["LMED-104 retrait vide"] = Case("NTL-LMED-104", Error, "remove[0]", m => m.Remove.Add("!/")),
        ["LMED-105 retrait essentiel"] = Case("NTL-LMED-105", Warning, "remove[0]", m => m.Remove.Add("/casper")),
        ["LMED-105 tout le support"] = Case("NTL-LMED-105", Warning, "remove[0]", m => m.Remove.Add("*")),
        ["LMED-105 autre dossier gardé"] = Case("NTL-LMED-105", Warning, "remove[0]", m => m.Remove.AddRange(["/casper", "!/pool/main"])),
        ["LMED-120 dépôt du support"] = Case("NTL-LMED-120", Warning, "remove[0]", m => m.Remove.Add("/pool"), LinuxSamples.UbuntuServer()),
        ["LMED-120 chargeur que Calamares installe"] = Case("NTL-LMED-120", Warning, "remove[0]", m => m.Remove.Add("/pool/main/s"), LinuxSamples.Mint() with { Installer = LinuxInstaller.Calamares }),
        ["LMED-120 microprogrammes"] = Case("NTL-LMED-120", Warning, "remove[0]", m => m.Remove.Add("/pool/main/l/linux-firmware*"), LinuxSamples.DebianInstaller()),
        ["LMED-106 guillemet"] = Case("NTL-LMED-106", Error, "kernelParameters[0]", m => m.KernelParameters.Add("a=\"b")),
        ["LMED-106 séparateur"] = Case("NTL-LMED-106", Error, "kernelParameters[0]", m => m.KernelParameters.Add("a --- b")),
        ["LMED-106 retrait vide"] = Case("NTL-LMED-106", Error, "removeKernelParameters[0]", m => m.RemoveKernelParameters.Add(" ")),
        ["LMED-107 entrée vide"] = Case("NTL-LMED-107", Error, "removeEntries[0]", m => m.RemoveEntries.Add("")),
        ["LMED-108 commande vide"] = Case("NTL-LMED-108", Error, "startCommands[0]", m => m.StartCommands.Add(" ")),
        ["LMED-109 entrée par défaut absente"] = Case("NTL-LMED-109", Warning, "menuDefault", m => m.MenuDefault = "Absente", LinuxSamples.UbuntuServer()),
        ["LMED-109 numéro absent"] = Case("NTL-LMED-109", Warning, "menuDefault", m => m.MenuDefault = "7", LinuxSamples.UbuntuServer()),
        ["LMED-110 entrée absente"] = Case("NTL-LMED-110", Warning, "removeEntries[0]", m => m.RemoveEntries.Add("Absente"), LinuxSamples.UbuntuServer()),
        ["LMED-111 plus d'entrée"] = Case("NTL-LMED-111", Warning, "removeEntries", m => m.RemoveEntries.Add("Try*"), LinuxSamples.UbuntuServer()),
        ["LMED-112 étiquette longue"] = Output("NTL-LMED-112", Error, "iso.label", o => o.Iso.Label = new string('A', 33)),
        ["LMED-113 étiquette corrigée"] = Output("NTL-LMED-113", Warning, "iso.label", o => o.Iso.Label = "UN AUTRE", Fedora),
        ["LMED-114 paquet impossible"] = Case("NTL-LMED-114", Error, "packages[0]", m => m.Packages.Add("a b")),
        ["LMED-115 sans noyau ajouté"] = Case("NTL-LMED-115", Warning, "installedKernel", m => m.InstalledKernel = true),
        ["LMED-116 aucun résultat"] = Output("NTL-LMED-116", Warning, "iso.enabled", o => o.Iso.Enabled = false),
        ["LMED-117 pas une session live"] = Case("NTL-LMED-117", Warning, "startCommands", m => m.StartCommands.Add("true"), Fedora),
        ["LMED-118 autre installeur"] = Case("NTL-LMED-118", Warning, "whitelabel", m => m.Whitelabel = @"C:\a.yaml", LinuxSamples.UbuntuServer()),
        ["LMED-119 sans support"] = Case("NTL-LMED-119", Warning, "packages", m => m.Packages.Add("tree"), LinuxSamples.Arch()),
    };

    private static RuleCase Case(string code, Core.Validation.IssueSeverity severity, string property, Action<LinuxMediaOptions> change, LinuxImageInfo? image = null) =>
        LinuxRuleCase.Of(code, severity, "media." + property, l => change(l.Media), image);

    private static RuleCase Output(string code, Core.Validation.IssueSeverity severity, string property, Action<LinuxOutputOptions> change, LinuxImageInfo? image = null) =>
        LinuxRuleCase.Of(code, severity, "output." + property, l => change(l.Output), image);
}
