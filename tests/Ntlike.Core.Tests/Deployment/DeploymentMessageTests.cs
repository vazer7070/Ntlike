using Ntlike.Core.Deployment;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Deployment;

/// <summary>Messages de WDS, du kit réseau, du PXE, du disque virtuel, de la capture et des pilotes : une phrase courte.</summary>
public class DeploymentMessageTests
{
    private const int MaximumLength = 120;

    private static readonly string[] Prefixes = ["NTL-WDS-", "NTL-NET-", "NTL-PXE-", "NTL-VHD-", "NTL-FOG-03", "NTL-FOG-13", "NTL-FOG-14"];

    [Fact]
    public void Messages_AreShort()
    {
        var issues = new List<ValidationIssue>();
        foreach (var rule in PresetValidatorRuleTests.RuleCases.Values)
        {
            var preset = new Preset { Name = "Messages" };
            rule.Arrange(preset);
            issues.AddRange(PresetValidator.Validate(preset, rule.Context));
            var context = Deploy.Global(preset);
            _ = DeploymentPlanner.CreateArtifacts(context).ToList();
            issues.AddRange(context.Issues);
        }

        var own = issues.Where(i => Prefixes.Any(p => i.Code.StartsWith(p, StringComparison.Ordinal))).ToList();
        Assert.True(own.Select(i => i.Code).Distinct().Count() > 60);
        Assert.Empty(own.Where(i => i.Message.Length > MaximumLength).Select(i => $"{i.Code} ({i.Message.Length}) {i.Message}").Distinct());
    }
}
