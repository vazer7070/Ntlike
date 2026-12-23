using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles des logiciels hors dépôts.</summary>
internal sealed class LinuxSoftwareRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LSOF-101 source"] = Of("NTL-LSOF-101", Error, "source", i => i.Source = ""),
        ["LSOF-102 famille"] = LinuxRuleCase.Of("NTL-LSOF-102", Error, "software.items[0].source", l => Item(l, i => i.Source = "outil.rpm"), LinuxSamples.UbuntuServer()),
        ["LSOF-103 http"] = Of("NTL-LSOF-103", Warning, "source", i => i.Source = "http://exemple.fr/outil.deb"),
        ["LSOF-104 identifiants"] = Of("NTL-LSOF-104", Error, "source", i => i.Source = "https://a:b@exemple.fr/outil.deb"),
        ["LSOF-105 empreinte"] = Of("NTL-LSOF-105", Error, "sha256", i => i.Sha256 = "abc"),
        ["LSOF-106 destination"] = Of("NTL-LSOF-106", Error, "destination", i => { i.Kind = LinuxSoftwareKind.Archive; i.Destination = "opt/outil"; }),
        ["LSOF-107 snap"] = Of("NTL-LSOF-107", Info, "moment", i => { i.Kind = LinuxSoftwareKind.Snap; i.Source = "outil"; }),
        ["LSOF-108 installateur"] = Of("NTL-LSOF-108", Info, "arguments", i => { i.Kind = LinuxSoftwareKind.Installer; i.Source = "outil.run"; }),
        ["LSOF-109 dossier"] = Of("NTL-LSOF-109", Warning, "copyWholeFolder", i => { i.Source = "https://exemple.fr/outil.deb"; i.CopyWholeFolder = true; }),
        ["LSOF-110 délai"] = Of("NTL-LSOF-110", Error, "timeoutMinutes", i => i.TimeoutMinutes = -1),
        ["LSOF-111 conditions"] = Of("NTL-LSOF-111", Warning, "conditions", i => i.Conditions = new DeploymentConditions { Models = ["Latitude*"] }),
        ["LSOF-112 build"] = Of("NTL-LSOF-112", Warning, "conditions", i => { i.Moment = LinuxMoment.FirstBoot; i.Conditions = new DeploymentConditions { MinimumBuild = 1 }; }),
        ["LSOF-113 secret"] = Of("NTL-LSOF-113", Warning, "secretArguments", i => { i.Kind = LinuxSoftwareKind.AppImage; i.Source = "outil.AppImage"; i.SecretArguments = SecretValue.FromPlain("x"); }),
        ["LSOF-114 snapin seulement"] = Of("NTL-LSOF-114", Warning, "snapin", i => i.Snapin = SoftwareSnapin.Only),
    };

    private static RuleCase Of(string code, IssueSeverity severity, string property, Action<LinuxSoftwareItem> change) =>
        LinuxRuleCase.Of(code, severity, "software.items[0]." + property, l => Item(l, change));

    private static void Item(LinuxOptions options, Action<LinuxSoftwareItem> change)
    {
        var item = new LinuxSoftwareItem { Name = "Outil", Source = "outil.deb" };
        change(item);
        options.Software.Items.Add(item);
    }
}
