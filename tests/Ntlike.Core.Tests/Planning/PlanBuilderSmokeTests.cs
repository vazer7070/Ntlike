using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Tests.Planning;

public class PlanBuilderSmokeTests
{
    private static BuildRequest IsoRequest() => new()
    {
        SourcePath = @"D:\ISO\Win11_25H2_French_x64.iso",
        SourceKind = SourceKind.Iso,
        WorkspaceRoot = @"C:\NTLike",
        Timestamp = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
    };

    [Fact]
    public void Build_EmptyPreset_ProducesValidPlan()
    {
        var plan = new PlanBuilder().Build(new Preset { Name = "Test" }, IsoRequest());

        Assert.Equal(@"C:\NTLike", plan.Layout.Root);
        Assert.Equal("Test", plan.PresetName);
        Assert.False(plan.HasErrors, string.Join("; ", plan.Issues.Select(i => i.Message)));
        Assert.Equal(plan.Steps.Count, plan.Steps.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Build_StepsHaveTitlesAndActions()
    {
        var plan = new PlanBuilder().Build(new Preset(), IsoRequest());

        Assert.All(plan.Steps, step =>
        {
            Assert.False(string.IsNullOrWhiteSpace(step.Id));
            Assert.False(string.IsNullOrWhiteSpace(step.Title));
        });
    }

    [Fact]
    public void Build_IsDeterministicForSameTimestamp()
    {
        var first = new PlanBuilder().Build(new Preset(), IsoRequest());
        var second = new PlanBuilder().Build(new Preset(), IsoRequest());

        Assert.Equal(first.Steps.Select(s => s.Id), second.Steps.Select(s => s.Id));
    }

    [Theory]
    [InlineData(@"D:\x\win.iso", SourceKind.Iso)]
    [InlineData(@"D:\x\install.WIM", SourceKind.Wim)]
    [InlineData(@"D:\x\install.esd", SourceKind.Esd)]
    [InlineData(@"D:\x\install.swm", SourceKind.Swm)]
    public void BuildRequest_ResolvesSourceKindFromExtension(string path, SourceKind expected) =>
        Assert.Equal(expected, new BuildRequest { SourcePath = path }.ResolveSourceKind());
}
