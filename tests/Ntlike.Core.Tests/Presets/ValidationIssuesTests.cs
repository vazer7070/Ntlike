using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Presets;

public class ValidationIssuesTests
{
    private static ValidationIssue Issue(IssueSeverity severity, string code, string? path) => new(severity, code, code + " " + path) { Path = path };

    private static string[] Merged(ValidationIssue preset, ValidationIssue plan) => ValidationIssues.Merge([preset], [plan]).Select(i => i.Code).ToArray();

    [Theory]
    [InlineData("output.splitImage", "Output.SplitImage")]
    [InlineData("registry.operations[0].key", "registry.operations[0]")]
    [InlineData("deployment.network.winPEOptionalComponents[0]", "Deployment.Network.WinPEOptionalComponents")]
    public void ErrorOfThePreset_IsNotRepeatedByThePlan(string preset, string plan) =>
        Assert.Equal(["NTL-A-101"], Merged(Issue(IssueSeverity.Error, "NTL-A-101", preset), Issue(IssueSeverity.Error, "NTL-A-001", plan)));

    [Theory]
    [InlineData("updates.packages[0].targets", "updates.packages[1]")]
    [InlineData("updates.packages[1]", "updates.packages[10]")]
    [InlineData("output.isoPath", null)]
    public void ErrorElsewhere_IsKept(string preset, string? plan) =>
        Assert.Equal(
            ["NTL-A-101", "NTL-A-001"],
            Merged(Issue(IssueSeverity.Error, "NTL-A-101", preset), Issue(IssueSeverity.Error, "NTL-A-001", plan)));

    [Fact]
    public void WarningOnThePartOfAnElement_DoesNotHideAnotherWarning() =>
        Assert.Equal(
            ["NTL-UPD-102", "NTL-UPD-007"],
            Merged(Issue(IssueSeverity.Warning, "NTL-UPD-102", "updates.packages[0].targets"), Issue(IssueSeverity.Warning, "NTL-UPD-007", "updates.packages[0]")));

    [Fact]
    public void SameRule_KeepsTheMostSerious()
    {
        Assert.Equal(["NTL-NET-103"], Merged(Issue(IssueSeverity.Warning, "NTL-NET-103", "deployment.network.shareUser"), Issue(IssueSeverity.Warning, "NTL-NET-005", "Deployment.Network.ShareUser")));
        Assert.Equal(["NTL-NET-005"], Merged(Issue(IssueSeverity.Warning, "NTL-NET-103", "deployment.network.shareUser"), Issue(IssueSeverity.Error, "NTL-NET-005", "Deployment.Network.ShareUser")));
    }

    [Fact]
    public void SameRuleOnAnotherElement_IsKept() =>
        Assert.Equal(
            ["NTL-UNATT-126", "NTL-UNATT-023"],
            Merged(Issue(IssueSeverity.Warning, "NTL-UNATT-126", "unattend.localAccounts[0].password"), Issue(IssueSeverity.Warning, "NTL-UNATT-023", "unattend.localAccounts[1].password")));

    [Fact]
    public void SameRemarkForEveryEdition_IsReportedOnce()
    {
        var remark = Issue(IssueSeverity.Warning, "NTL-REG-019", "registry.tweaks");
        var other = Issue(IssueSeverity.Warning, "NTL-REG-019", "registry.tweaks[1]");

        Assert.Equal([remark, other], ValidationIssues.Merge([], [remark, other, remark with { }]));
    }
}
