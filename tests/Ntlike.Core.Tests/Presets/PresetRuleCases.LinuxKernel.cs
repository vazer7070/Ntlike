using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Kernel;
using Ntlike.Core.Security;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles de <c>linux.kernel</c>.</summary>
internal sealed class LinuxKernelRuleCases : IRuleCaseSource
{
    private static readonly LinuxImageInfo Fedora = new() { Kind = LinuxImageKind.Anaconda, Family = LinuxFamily.RedHat, Distribution = "fedora" };

    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LKRN-101 paquet impossible"] = Case("NTL-LKRN-101", Error, "install[0]", k => k.Install.Add("linux generic")),
        ["LKRN-101 motif impossible"] = Case("NTL-LKRN-101", Error, "remove[0]", k => k.Remove.Add("a b")),
        ["LKRN-102 plus de noyau"] = Case("NTL-LKRN-102", Warning, "remove[0]", k => k.Remove.Add("*")),
        ["LKRN-103 guillemet"] = Case("NTL-LKRN-103", Error, "parameters[0]", k => k.Parameters.Add("a=\"b")),
        ["LKRN-103 retrait vide"] = Case("NTL-LKRN-103", Error, "removeParameters[0]", k => k.RemoveParameters.Add(" ")),
        ["LKRN-104 ajouté et retiré"] = Case("NTL-LKRN-104", Warning, "removeParameters[0]", k => (k.Parameters, k.RemoveParameters) = (["quiet splash"], ["splash"])),
        ["LKRN-105 module"] = Case("NTL-LKRN-105", Error, "loadModules[0]", k => k.LoadModules.Add("nvme.ko/x")),
        ["LKRN-105 options"] = Case("NTL-LKRN-105", Error, "moduleOptions[0].module", k => k.ModuleOptions.Add(new() { Options = "a=1" })),
        ["LKRN-106 chargé et bloqué"] = Case("NTL-LKRN-106", Warning, "blockModules[0]", k => (k.LoadModules, k.BlockModules) = (["snd_hda"], ["snd-hda"])),
        ["LKRN-107 sans option"] = Case("NTL-LKRN-107", Error, "moduleOptions[0].options", k => k.ModuleOptions.Add(new() { Module = "iwlwifi" })),
        ["LKRN-108 pilote vide"] = Case("NTL-LKRN-108", Error, "drivers[0].path", k => k.Drivers.Add(new())),
        ["LKRN-108 paquet impossible"] = Case("NTL-LKRN-108", Error, "drivers[0].package", k => k.Drivers.Add(new() { Package = "a b" })),
        ["LKRN-109 autre distribution"] = Case("NTL-LKRN-109", Warning, "drivers[0].path", k => k.Drivers.Add(new() { Path = @"C:\x\pilote.deb" }), Fedora),
        ["LKRN-110 recommandés"] = Case("NTL-LKRN-110", Warning, "recommendedDrivers", k => k.RecommendedDrivers = true, Fedora),
        ["LKRN-111 sans certificat"] = Case("NTL-LKRN-111", Error, "signing.certificateFile", k => k.Signing.EnrollmentPassword = SecretValue.PromptAtBuild()),
        ["LKRN-112 microprogramme vide"] = Case("NTL-LKRN-112", Error, "firmware[0]", k => k.Firmware.Add("")),
        ["LKRN-113 pas un pilote"] = Case("NTL-LKRN-113", Warning, "drivers[0].path", k => k.Drivers.Add(new() { Path = @"C:\x\setup.run" })),
        ["LKRN-114 clé non jointe"] = Case("NTL-LKRN-114", Warning, "signing.keyFile", k => (k.Signing.KeyFile, k.Signing.CertificateFile) = ("k", "c"), Fedora),
        ["LKRN-115 rien à signer"] = Case("NTL-LKRN-115", Info, "signing.keyFile", k => (k.Signing.KeyFile, k.Signing.CertificateFile) = ("k", "c")),
    };

    private static RuleCase Case(string code, Core.Validation.IssueSeverity severity, string property, Action<LinuxKernelOptions> change, LinuxImageInfo? image = null) =>
        LinuxRuleCase.Of(code, severity, "kernel." + property, l => change(l.Kernel), image);
}
