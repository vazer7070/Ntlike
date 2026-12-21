using Ntlike.Core.Dism.Parsing;

namespace Ntlike.Core.Tests.Dism.Parsing;

public class DismProgressTests
{
    [Theory]
    [InlineData("[==========================100.0%==========================]", 100.0, "")]
    [InlineData("[==========================100.0%==========================] The restore operation completed successfully.", 100.0, "The restore operation completed successfully.")]
    [InlineData("[==                         4.0%                           ]", 4.0, "")]
    [InlineData("  [=============             45,5%                           ]  ", 45.5, "")]
    [InlineData("[                           0.0%                           ]", 0.0, "")]
    [InlineData("[=====  12%  ]", 12.0, "")]
    [InlineData("[==========                 37.1%", 37.1, "")]
    public void TryParse_ReadsPercentAndTail(string line, double expected, string expectedTail)
    {
        Assert.True(DismProgress.TryParse(line, out var percent, out var tail));
        Assert.Equal(expected, percent, 3);
        Assert.Equal(expectedTail, tail);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Index : 1")]
    [InlineData("The operation completed successfully.")]
    [InlineData("[foo]")]
    [InlineData("45.0%")]
    [InlineData("Error: 87")]
    public void TryParse_RejectsOtherLines(string? line)
    {
        Assert.False(DismProgress.TryParse(line, out _, out _));
        Assert.False(DismProgress.IsProgressLine(line));
    }

    [Fact]
    public void TryParse_ClampsAboveHundred()
    {
        Assert.True(DismProgress.TryParse("[====250.0%====]", out var percent, out _));
        Assert.Equal(100, percent);
    }
}
