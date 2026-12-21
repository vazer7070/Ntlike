using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Utilities;

public class CommandLineTests
{
    [Theory]
    [InlineData("abc", "abc")]
    [InlineData("a b", "\"a b\"")]
    [InlineData("", "\"\"")]
    [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
    [InlineData(@"C:\dir with space\", "\"C:\\dir with space\\\\\"")]
    [InlineData(@"C:\nospace\", @"C:\nospace\")]
    public void Quote(string input, string expected) => Assert.Equal(expected, CommandLine.Quote(input));

    [Fact]
    public void Option_AlwaysQuotesValue() =>
        Assert.Equal("/ImageFile:\"C:\\a b\\install.wim\"", CommandLine.Option("ImageFile", @"C:\a b\install.wim"));

    [Fact]
    public void Option_TrailingBackslashIsEscaped() =>
        Assert.Equal("/MountDir:\"C:\\Mount\\\\\"", CommandLine.Option("/MountDir", @"C:\Mount\"));

    public static TheoryData<string[]> RoundTripCases => new()
    {
        new[] { "plain", "with space", "" },
        new[] { @"C:\path\", @"C:\path with space\", "quote\"inside" },
        new[] { "\\\\server\\share", "a\\\\\"b", "tab\tchar" },
        new[] { "/Add-Driver", "/Driver:\"C:\\Drivers\"", "/Recurse" },
    };

    [Theory]
    [MemberData(nameof(RoundTripCases))]
    public void Split_IsInverseOfJoin(string[] arguments) =>
        Assert.Equal(arguments, CommandLine.Split(CommandLine.Join(arguments)));

    [Fact]
    public void Split_HandlesDoubledQuotesInsideQuotedArgument() =>
        Assert.Equal(["a\"b", "c"], CommandLine.Split("\"a\"\"b\" c"));
}
