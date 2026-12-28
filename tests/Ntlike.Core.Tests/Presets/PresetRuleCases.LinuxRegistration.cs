using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Registration;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles de l'abonnement.</summary>
internal sealed class LinuxRegistrationRuleCases : IRuleCaseSource
{
    private static readonly LinuxImageInfo Ubuntu = LinuxSamples.UbuntuServer();
    private static readonly LinuxImageInfo RedHat = LinuxSamples.AlmaLinux() with { Distribution = "rhel" };
    private static readonly LinuxImageInfo RedHatDisk = new() { Kind = LinuxImageKind.Disk, Family = LinuxFamily.RedHat, Distribution = "rhel" };

    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LSUB-101 sans jeton"] = LinuxRuleCase.Of("NTL-LSUB-101", Warning, "registration.key", l => l.Registration.Enable.Add("esm-infra"), Ubuntu),
        ["LSUB-102 sans organisation"] = LinuxRuleCase.Of("NTL-LSUB-102", Error, "registration.organization", l => Key(l), RedHat),
        ["LSUB-103 sans mot de passe"] = LinuxRuleCase.Of("NTL-LSUB-103", Error, "registration.password", l => l.Registration.Account = "moi", RedHat),
        ["LSUB-103 sans compte"] = LinuxRuleCase.Of("NTL-LSUB-103", Error, "registration.account", l => l.Registration.Password = SecretValue.FromPlain("x"), RedHat),
        ["LSUB-104 serveur"] = LinuxRuleCase.Of("NTL-LSUB-104", Error, "registration.server", l => Key(l).Server = "ftp://satellite", Ubuntu),
        ["LSUB-105 AlmaLinux"] = LinuxRuleCase.Of("NTL-LSUB-105", Warning, "registration", l => Key(l), LinuxSamples.AlmaLinux()),
        ["LSUB-106 programme retiré"] = LinuxRuleCase.Of("NTL-LSUB-106", Warning, "registration", l => { Key(l); l.Packages.Remove.Add("ubuntu-pro-client*"); }, Ubuntu),
        ["LSUB-107 clé et compte"] = LinuxRuleCase.Of("NTL-LSUB-107", Warning, "registration.account",
            l => (Key(l).Organization, l.Registration.Account, l.Registration.Password) = ("exemple", "moi", SecretValue.FromPlain("x")), RedHat),
        ["LSUB-108 autre éditeur"] = LinuxRuleCase.Of("NTL-LSUB-108", Warning, "registration.organization", l => Key(l).Organization = "exemple", Ubuntu),
        ["LSUB-108 sans serveur"] = LinuxRuleCase.Of("NTL-LSUB-108", Warning, "registration.serverCertificate", l => Key(l).ServerCertificate = @"D:\ca.pem", Ubuntu),
        ["LSUB-109 nom"] = LinuxRuleCase.Of("NTL-LSUB-109", Error, "registration.enable[0]", l => Key(l).Enable.Add("esm infra"), Ubuntu),
        ["LSUB-110 activé et désactivé"] = LinuxRuleCase.Of("NTL-LSUB-110", Warning, "registration.enable[0]", l => { Key(l).Enable.Add("usg"); l.Registration.Disable.Add("usg"); }, Ubuntu),
        ["LSUB-111 sans autorité"] = LinuxRuleCase.Of("NTL-LSUB-111", Warning, "registration.serverCertificate", l => (Key(l).Organization, l.Registration.Server) = ("exemple", "satellite.exemple.fr"), RedHat),
        ["LSUB-112 sans installeur"] = LinuxRuleCase.Of("NTL-LSUB-112", Warning, "registration.when", l => (Key(l).Organization, l.Registration.When) = ("exemple", LinuxRegistrationTime.Install), RedHatDisk),
        ["LSUB-113 paquets"] = LinuxRuleCase.Of("NTL-LSUB-113", Warning, "packages.install", l => { Key(l).Organization = "exemple"; l.Packages.Install.Add("htop"); }, RedHatDisk),
        ["LSUB-114 clé lisible"] = LinuxRuleCase.Of("NTL-LSUB-114", Warning, "registration.key", l => { Key(l).Organization = "exemple"; l.Install.Enabled = true; }, RedHat with { Edition = "boot" }),
        ["LSUB-115 autorité"] = LinuxRuleCase.Of("NTL-LSUB-115", Warning, "registration.serverCertificate",
            l => { (Key(l).Server, l.Registration.ServerCertificate) = ("rmt.exemple.fr", @"D:\ca.pem"); l.Install.Enabled = true; }, LinuxSamples.Leap16() with { Distribution = "sles", Edition = "online" }),
    };

    private static LinuxRegistrationOptions Key(LinuxOptions options)
    {
        options.Registration.Key = SecretValue.FromPlain("cle");
        return options.Registration;
    }
}
