using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles de <c>linux.files</c>.</summary>
internal sealed class LinuxFileRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LFIC-101 chemin"] = LinuxRuleCase.Of("NTL-LFIC-101", Error, "files.remove[0]", l => l.Files.Remove.Add("etc/motd")),
        ["LFIC-101 nom de fichier absent"] = LinuxRuleCase.Of("NTL-LFIC-101", Error, "files.write[0].path", l => l.Files.Write.Add(new() { Path = "/etc/" })),
        ["LFIC-102 essentiel"] = LinuxRuleCase.Of("NTL-LFIC-102", Warning, "files.remove[0]", l => l.Files.Remove.Add("/usr")),
        ["LFIC-103 sans effet"] = LinuxRuleCase.Of("NTL-LFIC-103", Warning, "files.remove[0]", l => l.Files.Remove.AddRange(["!/opt/a", "/opt"])),
        ["LFIC-104 droits"] = LinuxRuleCase.Of("NTL-LFIC-104", Error, "files.write[0].mode", l => l.Files.Write.Add(new() { Path = "/etc/x", Mode = "999" })),
        ["LFIC-105 propriétaire"] = LinuxRuleCase.Of("NTL-LFIC-105", Error, "files.permissions[0].owner", l => l.Files.Permissions.Add(new() { Path = "/etc/x", Owner = "a b" })),
        ["LFIC-106 source"] = LinuxRuleCase.Of("NTL-LFIC-106", Error, "files.copy[0].source", l => l.Files.Copy.Add(new() { Path = "/etc/x" })),
        ["LFIC-107 en mémoire"] = LinuxRuleCase.Of("NTL-LFIC-107", Warning, "files.links[0].path", l => l.Files.Links.Add(new() { Path = "/run/x", Target = "/x" })),
        ["LFIC-108 rien à chercher"] = LinuxRuleCase.Of("NTL-LFIC-108", Error, "files.edit[0].find", l => l.Files.Edit.Add(new() { Path = "/etc/x" })),
        ["LFIC-109 expression"] = LinuxRuleCase.Of("NTL-LFIC-109", Error, "files.edit[0].find", l => l.Files.Edit.Add(new() { Path = "/etc/x", Find = "(a", Regex = true })),
        ["LFIC-110 lien"] = LinuxRuleCase.Of("NTL-LFIC-110", Error, "files.links[0].target", l => l.Files.Links.Add(new() { Path = "/opt/x", Target = "/opt/x" })),
        ["LFIC-111 rien à changer"] = LinuxRuleCase.Of("NTL-LFIC-111", Warning, "files.permissions[0]", l => l.Files.Permissions.Add(new() { Path = "/opt/x" })),
        ["LFIC-112 deux fois"] = LinuxRuleCase.Of("NTL-LFIC-112", Warning, "files.write[1].path", l => l.Files.Write.AddRange([new() { Path = "/etc/x" }, new() { Path = "/etc/x" }])),
    };
}
