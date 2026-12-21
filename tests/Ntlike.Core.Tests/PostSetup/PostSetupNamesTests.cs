using System.Text;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.PostSetup;

public class PostSetupNamesTests
{
    [Theory]
    [InlineData("7-Zip", "7-zip")]
    [InlineData("Notepad++", "notepad-plus-plus")]
    [InlineData("Démo « Atelier » l’été", "demo-atelier-l-ete")]
    [InlineData("Œuvre Æsthétique Straße Øl Łódź", "oeuvre-aesthetique-strasse-ol-lodz")]
    [InlineData("  --Jonction__au   domaine--  ", "jonction-au-domaine")]
    [InlineData("中文", "x")]
    [InlineData(null, "x")]
    public void Slug_IsLowercaseAsciiKebabCase(string? value, string expected) =>
        Assert.Equal(expected, PostSetupNames.Slug(value, "x"));

    [Fact]
    public void Slug_IsTruncatedWithoutTrailingDash()
    {
        var slug = PostSetupNames.Slug(new string('a', 39) + " b", "x");

        Assert.Equal(new string('a', 39), slug);
        Assert.True(PostSetupNames.Slug(new string('é', 100), "x").Length <= 40);
    }

    [Theory]
    [InlineData(1, "7-Zip", "01-7-zip")]
    [InlineData(12, null, "12-logiciel")]
    [InlineData(123, "Git", "123-git")]
    public void Key_PrefixesTheOrderNumber(int number, string? name, string expected) =>
        Assert.Equal(expected, PostSetupNames.Key(number, name, "logiciel"));

    [Theory]
    [InlineData("setup (x64).exe", "setup__x64_.exe")]
    [InlineData("CON.exe", "_CON.exe")]
    [InlineData("nul", "_nul")]
    [InlineData("Installé.msi", "Installe.msi")]
    [InlineData("...", "defaut.exe")]
    [InlineData("", "defaut.exe")]
    [InlineData("..\\..\\evil.exe", "evil.exe")]
    public void SafeFileName_KeepsOnlyPortableCharacters(string value, string expected) =>
        Assert.Equal(expected, PostSetupNames.SafeFileName(value, "defaut.exe"));

    [Fact]
    public void SafeFileName_KeepsTheExtensionOfLongNames()
    {
        var name = PostSetupNames.SafeFileName(new string('a', 120) + ".msixbundle", "x");

        Assert.Equal(80, name.Length);
        Assert.EndsWith(".msixbundle", name, StringComparison.Ordinal);
    }
}

public class PowerShellLiteralTests
{
    [Theory]
    [InlineData(null, "$null")]
    [InlineData("", "''")]
    [InlineData("l'été", "'l''été'")]
    [InlineData("l’été ‘x’ ‚y‛", "'l’’été ‘‘x’’ ‚‚y‛‛'")]
    [InlineData("$env:PATH `n \"x\"", "'$env:PATH `n \"x\"'")]
    [InlineData("a\0b", "'ab'")]
    public void Quote_ProducesAVerbatimSingleQuotedString(string? value, string expected) =>
        Assert.Equal(expected, PowerShellLiteral.Quote(value));

    [Fact]
    public void Scalars_UseInvariantFormatting()
    {
        Assert.Equal("$true", PowerShellLiteral.Bool(true));
        Assert.Equal("$false", PowerShellLiteral.Bool(false));
        Assert.Equal("-12", PowerShellLiteral.Int(-12));
        Assert.Equal("@(0, 3010, 1641)", PowerShellLiteral.IntArray([0, 3010, 1641]));
        Assert.Equal("@()", PowerShellLiteral.IntArray([]));
        Assert.Equal("@('a', 'l''b')", PowerShellLiteral.StringArray(["a", "l'b"]));
    }

    [Theory]
    [InlineData("a\r\nb\tc", 200, "a b c")]
    [InlineData("  a  \u2028 b ", 200, "a b")]
    [InlineData("abcdef", 3, "abc…")]
    [InlineData(null, 10, "")]
    public void SingleLine_CollapsesWhitespaceAndTruncates(string? value, int maxLength, string expected) =>
        Assert.Equal(expected, PowerShellLiteral.SingleLine(value, maxLength));

    [Fact]
    public void NormalizeNewLines_ProducesCrlfOnly() =>
        Assert.Equal("a\r\nb\r\nc\r\nd\r\n\r\n", PowerShellLiteral.NormalizeNewLines("a\nb\rc\r\nd\n\r"));

    [Fact]
    public void Code_UsesAHereStringWhenItCannotBeClosedEarly()
    {
        Assert.Equal("@'\r\nWrite-Output 'x'\r\n  @'\r\n'@", PowerShellLiteral.Code("Write-Output 'x'\n  @'\n\n"));
        Assert.True(PowerShellLiteral.CanUseHereString("x = '@'"));
    }

    [Theory]
    [InlineData("'@")]
    [InlineData("\t'@ suite")]
    [InlineData("\u2018@")]
    [InlineData("a\0b")]
    public void Code_FallsBackToBase64(string line)
    {
        var code = "Write-Output 1\r\n" + line;

        var literal = PowerShellLiteral.Code(code);

        Assert.StartsWith("([System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('", literal, StringComparison.Ordinal);
        var base64 = literal.Split('\'')[1];
        Assert.Equal(code, Encoding.UTF8.GetString(Convert.FromBase64String(base64)));
    }

    [Fact]
    public void Literals_RoundTripThroughPowerShell()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        string[] values = ["l'été", "‘a’ ‚b‛", "$x `$y \"z\"", "@'\r\n'@", "fin'"];
        var script = new StringBuilder("$ErrorActionPreference = 'Stop'\r\n$values = @(\r\n");
        foreach (var value in values)
        {
            script.Append("    ").Append(PowerShellLiteral.Quote(value)).Append("\r\n");
        }

        script.Append(")\r\n$code = ").Append(PowerShellLiteral.Code("$a = @'\r\nx\r\n'@\r\n$a")).Append("\r\n");
        script.Append("$values += & ([scriptblock]::Create($code))\r\n");
        script.Append("$values | ForEach-Object { [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($_)) }\r\n");

        var output = PowerShellRunner.Run(script.ToString());

        Assert.Equal(0, output.ExitCode);
        var decoded = output.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(b => Encoding.UTF8.GetString(Convert.FromBase64String(b)))
            .ToList();
        Assert.Equal([.. values, "x"], decoded);
    }
}
