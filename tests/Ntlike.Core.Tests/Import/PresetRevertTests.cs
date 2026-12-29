using Ntlike.Core.Import;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Tests.Import;

/// <summary>Annuler une ligne de « Modifications ».</summary>
public sealed class PresetRevertTests
{
    [Fact]
    public void EverySetting_GoesBackToItsFirstValue_OneByOne()
    {
        var empty = new Preset();
        foreach (var path in PresetFiller.Paths)
        {
            var preset = PresetFiller.With(path);
            var differences = PresetComparison.Compare(empty, preset);
            var all = PresetComparison.Revert(empty, preset, differences);
            Assert.True(PresetComparison.Compare(empty, all).Count == 0, path);
            foreach (var difference in differences.Count == 1 ? [] : differences)
            {
                var left = PresetComparison.Compare(empty, PresetComparison.Revert(empty, preset, [difference]));
                Assert.True(left.Count == differences.Count - 1, $"{path} : {string.Join(" | ", left)}");
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void AnyChange_CanBeReverted_InBothDirections(int seed)
    {
        var random = new Random(seed);
        var before = PresetFiller.Full();
        var after = PresetFiller.Full();
        for (var i = 0; i < 60; i++)
        {
            PresetUndoTests.Edit(after, random);
        }

        foreach (var (first, second) in new[] { (before, after), (after, before) })
        {
            var text = PresetSerializer.Save(second);
            var differences = PresetComparison.Compare(first, second);
            Assert.NotEmpty(differences);

            Assert.Empty(PresetComparison.Compare(first, PresetComparison.Revert(first, second, differences)));
            Assert.Empty(PresetComparison.Compare(second, PresetComparison.Revert(first, second, [])));
            Assert.Equal(text, PresetSerializer.Save(second));
        }
    }

    [Fact]
    public void ListItems_ComeBackWhereTheyWere()
    {
        var (before, after) = (new Preset(), new Preset());
        before.Components.RemoveAppx.AddRange(["A", "B", "C", "D"]);
        after.Components.RemoveAppx.AddRange(["D", "X", "A", "C"]);
        var differences = PresetComparison.Compare(before, after);

        var removed = differences.Single(d => d.Kind == PresetDifferenceKind.Removed);
        Assert.Equal(["D", "X", "A", "B", "C"], PresetComparison.Revert(before, after, [removed]).Components.RemoveAppx);
        var order = differences.Single(d => d.Kind == PresetDifferenceKind.Reordered);
        Assert.Equal(["A", "X", "C", "D"], PresetComparison.Revert(before, after, [order]).Components.RemoveAppx);
        Assert.Equal(["A", "B", "C", "D"], PresetComparison.Revert(before, after, differences).Components.RemoveAppx);
    }
}
