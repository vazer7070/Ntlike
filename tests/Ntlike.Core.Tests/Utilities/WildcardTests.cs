using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Utilities;

public class WildcardTests
{
    [Theory]
    [InlineData("Microsoft.BingNews_4.2.27001.0_neutral_~_8wekyb3d8bbwe", "Microsoft.BingNews_*", true)]
    [InlineData("microsoft.bingnews_4.2", "Microsoft.BingNews_*", true)]
    [InlineData("App.Support.QuickAssist~~~~0.0.1.0", "App.Support.QuickAssist~~~~*", true)]
    [InlineData("abc", "A?C", true)]
    [InlineData("abc", "ab", false)]
    [InlineData("abc", "*c", true)]
    [InlineData("abc", "*b", false)]
    [InlineData("", "*", true)]
    [InlineData("x", "", false)]
    [InlineData("Package_for_KB5034441~31bf3856ad364e35~amd64~~19041.3920.1.1", "Package_for_KB*~*~amd64~~*", true)]
    public void IsMatch(string input, string pattern, bool expected) => Assert.Equal(expected, Wildcard.IsMatch(input, pattern));

    [Fact]
    public void IsMatch_NullNeverMatches()
    {
        Assert.False(Wildcard.IsMatch(null, "*"));
        Assert.False(Wildcard.IsMatch("x", null));
    }

    [Fact]
    public void IsMatchAny() =>
        Assert.True(Wildcard.IsMatchAny("Microsoft.ZuneMusic_1", ["Microsoft.Bing*", "Microsoft.Zune*"]));

    [Theory]
    [InlineData("a*", true)]
    [InlineData("a?", true)]
    [InlineData("abc", false)]
    public void HasWildcards(string pattern, bool expected) => Assert.Equal(expected, Wildcard.HasWildcards(pattern));
}
