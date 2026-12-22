using Ntlike.Core.Components;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Components;

public class PlanningSupportTests
{
    [Theory]
    [InlineData(@"D:\Mises à jour\kb.msu", @"'D:\Mises à jour\kb.msu'")]
    [InlineData(@"D:\L'atelier", @"'D:\L''atelier'")]
    [InlineData("D:\\L\u2019atelier", "'D:\\L\u2019\u2019atelier'")]
    [InlineData("\u2018a\u201Ab\u201Bc", "'\u2018\u2018a\u201A\u201Ab\u201B\u201Bc'")]
    public void PowerShellLiteral_DoublesEveryApostrophe(string value, string expected)
    {
        var literal = PlanningSupport.PowerShellLiteral(value);

        Assert.Equal(expected, literal);
        ScriptChecks.AssertPowerShell51("$path = " + literal + "\r\n");
    }
}
