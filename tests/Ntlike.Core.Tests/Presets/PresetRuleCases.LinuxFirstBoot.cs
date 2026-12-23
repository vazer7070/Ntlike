using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles du premier démarrage.</summary>
internal sealed class LinuxFirstBootRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LFBT-101 attente"] = LinuxRuleCase.Of("NTL-LFBT-101", Error, "firstBoot.networkTimeoutSeconds", l => l.FirstBoot.NetworkTimeoutSeconds = -1),
        ["LFBT-102 redémarrages"] = LinuxRuleCase.Of("NTL-LFBT-102", Error, "firstBoot.maximumRestarts", l => l.FirstBoot.MaximumRestarts = -1),
    };
}
