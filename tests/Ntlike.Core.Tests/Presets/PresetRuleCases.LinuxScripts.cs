using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles de <c>linux.scripts</c>.</summary>
internal sealed class LinuxScriptRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LSCR-101 vide"] = Case("NTL-LSCR-101", Error, "path", s => s.Content = null),
        ["LSCR-102 guillemet"] = Case("NTL-LSCR-102", Error, "arguments", s => s.Arguments = "'a"),
        ["LSCR-103 secret lisible"] = Case("NTL-LSCR-103", Warning, "secretArguments", s => (s.Moment, s.SecretArguments) = (LinuxScriptMoment.FirstLogin, SecretValue.PromptAtBuild())),
        ["LSCR-104 conditions"] = Case("NTL-LSCR-104", Warning, "conditions", s => s.Conditions = new DeploymentConditions()),
        ["LSCR-110 build"] = Case("NTL-LSCR-110", Warning, "conditions", s => (s.Moment, s.Conditions) = (LinuxScriptMoment.FirstBoot, new DeploymentConditions { MinimumBuild = 22000 })),
        ["LSCR-105 redémarrage"] = Case("NTL-LSCR-105", Warning, "restartAfter", s => s.RestartAfter = RestartBehavior.Always),
        ["LSCR-106 délai"] = Case("NTL-LSCR-106", Error, "timeoutMinutes", s => s.TimeoutMinutes = -1),
        ["LSCR-107 sans racine"] = Case("NTL-LSCR-107", Warning, "moment", s => s.Moment = LinuxScriptMoment.Build, new() { Kind = LinuxImageKind.Anaconda, Family = LinuxFamily.RedHat }),
        ["LSCR-108 code"] = Case("NTL-LSCR-108", Error, "successExitCodes[1]", s => s.SuccessExitCodes.Add(256)),
        ["LSCR-109 marque sans secret"] = Case("NTL-LSCR-109", Warning, "arguments", s => s.Arguments = "-p {secret}"),
    };

    private static RuleCase Case(string code, Core.Validation.IssueSeverity severity, string property, Action<LinuxScriptItem> change, LinuxImageInfo? image = null) => LinuxRuleCase.Of(
        code, severity, "scripts.items[0]." + property,
        l =>
        {
            var script = new LinuxScriptItem { Name = "Essai", Content = "true" };
            change(script);
            l.Scripts.Items.Add(script);
        },
        image);
}
