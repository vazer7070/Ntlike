using Ntlike.App.Services.Integrate;

namespace Ntlike.App.Tests.ViewModels.Integrate;

public class PatternEditingTests
{
    private static readonly IReadOnlyList<string>[] All = [["a1"], ["a2"], ["b1", "oem1.inf"]];

    [Fact]
    public void AKeepPatternWinsOverARemovalPattern()
    {
        Assert.Equal(new PatternHit(PatternState.Matched, "a*"), PatternEditing.Find(["a*", "!a2"], ["a1"]));
        Assert.Equal(PatternState.Kept, PatternEditing.Find(["!a2", "a*"], ["A2"]).State);
        Assert.Equal(PatternState.None, PatternEditing.Find(["a*"], ["b1"]).State);
        Assert.Equal(PatternState.Matched, PatternEditing.Find(["oem1.inf"], ["b1", "oem1.inf"]).State);
    }

    [Fact]
    public void IncludingAnItemKeepsWhatAWildcardProtected()
    {
        List<string> patterns = ["*", "!a*"];

        PatternEditing.Include(patterns, ["a1"], All);

        Assert.Equal(PatternState.Matched, PatternEditing.Find(patterns, ["a1"]).State);
        Assert.Equal(PatternState.Kept, PatternEditing.Find(patterns, ["a2"]).State);
        Assert.Equal(["*", "!a2"], patterns);
    }

    [Fact]
    public void ExcludingAnItemRemovesItsNameOrAddsAnException()
    {
        List<string> named = ["b1", "a1"];
        PatternEditing.Exclude(named, ["a1"]);
        Assert.Equal(["b1"], named);

        List<string> wildcard = ["a*"];
        PatternEditing.Exclude(wildcard, ["a1"]);
        Assert.Equal(["a*", "!a1"], wildcard);

        PatternEditing.Include(wildcard, ["a1"], All);
        Assert.Equal(["a*"], wildcard);
    }

    [Fact]
    public void UnmatchedPatternsAreListed() => Assert.Equal(["zz*"], PatternEditing.Unmatched(["a*", "zz*", "oem1.inf"], All));

    [Theory]
    [InlineData("*", true)]
    [InlineData("!a*", true)]
    [InlineData("nom avec espace", true)]
    [InlineData("!", false)]
    [InlineData("a\"b", false)]
    public void OnlyUnusablePatternsAreRefused(string pattern, bool isValid) => Assert.Equal(isValid, PatternEditing.Validate(pattern) is null);
}
