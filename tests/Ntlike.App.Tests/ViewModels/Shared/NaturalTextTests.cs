using Ntlike.App.ViewModels.Shared;

namespace Ntlike.App.Tests.ViewModels.Shared;

/// <summary>Ordre des colonnes de versions, de noms numérotés et de comptes.</summary>
public class NaturalTextTests
{
    [Theory]
    [InlineData("10.0.26100.900", "10.0.26100.1742")]
    [InlineData("9.1", "10.0")]
    [InlineData("26100", "26100.1")]
    [InlineData("oem2.inf", "oem10.inf")]
    [InlineData("2/12", "10/12")]
    [InlineData("1:2.36.1-8", "1:2.36.1-10")]
    [InlineData("éclair", "zèbre")]
    [InlineData("12", "(inconnu)")]
    [InlineData("1.2", "1.-")]
    [InlineData("2026-12-09T08:00:00", "2026-12-10T07:00:00")]
    public void NumbersCompareAsNumbers(string first, string second)
    {
        Assert.True(NaturalText.Of(first)!.CompareTo(NaturalText.Of(second)) < 0);
        Assert.True(NaturalText.Of(second)!.CompareTo(NaturalText.Of(first)) > 0);
        Assert.Equal(0, NaturalText.Of(first)!.CompareTo(NaturalText.Of(first)));
    }

    [Fact]
    public void AMissingTextComesFirst()
    {
        Assert.Null(NaturalText.Of(null));
        Assert.Null(NaturalText.Of(string.Empty));
        Assert.True(NaturalText.Of("1")!.CompareTo(null) > 0);
    }
}
