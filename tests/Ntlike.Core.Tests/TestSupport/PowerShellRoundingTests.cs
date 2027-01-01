using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Tests.Presets;

namespace Ntlike.Core.Tests.TestSupport;

/// <summary>
/// Le premier nombre donné à <c>[math]::Max</c> ou <c>[math]::Min</c> décide du calcul : avec un entier, PowerShell arrondit la fraction
/// qui suit, et refuse un nombre de plus de 32 bits. <c>[math]::Max(2, 2.2)</c> vaut 2.
/// </summary>
public sealed partial class PowerShellRoundingTests
{
    [Theory]
    [InlineData("[math]::Max($Width / $image.Width, $Height / $image.Height)", 1)]
    [InlineData("[int][Math]::Min(300, 15 * [Math]::Pow(2, $i - 1))", 1)]
    [InlineData("[System.Math]::Max(1, $free * 1.5)", 1)]
    [InlineData("[math]::Min($size, 4GB)", 1)]
    [InlineData("[math]::Min($buffer.Length, $total - $done)", 1)]
    [InlineData("[Math]::Max(0, $stream.Length - 1MB)", 1)]
    [InlineData("[Math]::Min(1MB, $stream.Length)", 1)]
    [InlineData("[Math]::Min([long]1MB, $stream.Length)", 0)]
    [InlineData("[Math]::Min(100, $searcher.GetTotalHistoryCount())", 0)]
    [InlineData("[math]::Max(1, [math]::Min(4, $used / $all))", 2)]
    [InlineData("[math]::Max([double]$Width / $w, [double]$Height / $h)", 0)]
    [InlineData("[Math]::Min(100.0, $done / $total)", 0)]
    [InlineData("[Math]::Min([long]$free, 4GB)", 0)]
    [InlineData("[Math]::Min([long]4GB, $free)", 0)]
    [InlineData("[Math]::Max($least, [Math]::Min($wanted, [Math]::Floor(($free - $kept) / 128) * 128))", 0)]
    [InlineData("[Math]::Min([int]($a / 2), [int]($b / 2))", 0)]
    [InlineData("$text.Substring(0, [Math]::Min(200, (Get-Text '/)').Length))", 0)]
    [InlineData("[Math]::Min($Width, $Height) / 2", 0)]
    public void A_rounded_number_is_found(string script, int expected) => Assert.Equal(expected, Rounded(script).Count);

    /// <summary>Scripts livrés, scripts écrits par le code, et essais sur un vrai Windows.</summary>
    [Fact]
    public void No_script_rounds_a_number_without_wanting_it()
    {
        var files = new[] { "src", Path.Combine("tests", "EndToEnd") }
            .SelectMany(folder => Directory.EnumerateFiles(PresetTestFiles.InRepo(folder), "*", SearchOption.AllDirectories))
            .Where(path => Path.GetExtension(path) is ".ps1" or ".cs" && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList();

        Assert.Contains(files, path => path.EndsWith("Appearance.ps1", StringComparison.Ordinal));
        Assert.Empty(files.SelectMany(path => Rounded(File.ReadAllText(path)).Select(call => Path.GetFileName(path) + " : " + call)));
    }

    /// <summary>Appels qui arrondiraient une fraction ou refuseraient un grand nombre.</summary>
    private static List<string> Rounded(string script)
    {
        var calls = new List<string>();
        foreach (Match call in Choice().Matches(script))
        {
            var arguments = Arguments(script, call.Index + call.Length, out var end);
            Assert.True(arguments.Count == 2, "Appel illisible : " + script[call.Index..end]);
            var values = arguments.ConvertAll(WithoutWholeNumbers);
            var first = values[0].TrimStart(' ', '(');
            if ((values.Exists(v => Fraction().IsMatch(v)) && !FractionFirst().IsMatch(first))
                || (values.Exists(v => Large().IsMatch(v)) && !LargeFirst().IsMatch(first)))
            {
                calls.Add(script[call.Index..end]);
            }
        }

        return calls;
    }

    /// <summary>Arguments d'un appel, à partir de sa parenthèse ouverte ; <paramref name="end"/> suit la parenthèse fermante.</summary>
    private static List<string> Arguments(string text, int start, out int end)
    {
        var arguments = new List<string>();
        var (depth, from, quote) = (1, start, '\0');
        for (end = start; end < text.Length && depth > 0; end++)
        {
            var c = text[end];
            if (quote != '\0')
            {
                quote = c == quote ? '\0' : quote;
            }
            else if (c is '\'' or '"')
            {
                quote = c;
            }
            else if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                depth--;
            }

            if (quote == '\0' && (depth == 0 || (depth == 1 && c == ',')))
            {
                arguments.Add(text[from..end]);
                from = end + 1;
            }
        }

        return arguments;
    }

    /// <summary>Vide les textes entre guillemets, puis remplace par 0 ce qui donne un nombre entier : arrondi demandé ou conversion.</summary>
    private static string WithoutWholeNumbers(string argument)
    {
        argument = Literal().Replace(argument, "''");
        while (WholeNumber().Match(argument) is { Success: true } match)
        {
            _ = Arguments(argument, match.Index + match.Length, out var end);
            argument = string.Create(CultureInfo.InvariantCulture, $"{argument[..match.Index]}0{argument[end..]}");
        }

        return argument;
    }

    [GeneratedRegex(@"\[(system\.)?math\]::(max|min)\(", RegexOptions.IgnoreCase)]
    private static partial Regex Choice();

    [GeneratedRegex("'[^']*'|\"[^\"]*\"")]
    private static partial Regex Literal();

    [GeneratedRegex(@"(\[(system\.)?math\]::(ceiling|floor|round|truncate)|\[u?(int|int32|long|int64)\])\(", RegexOptions.IgnoreCase)]
    private static partial Regex WholeNumber();

    [GeneratedRegex(@"/|::(pow|sqrt|exp|log|log10)\(|\d\.\d", RegexOptions.IgnoreCase)]
    private static partial Regex Fraction();

    [GeneratedRegex(@"^(\[(double|decimal|single|float)\]|\d+\.\d)", RegexOptions.IgnoreCase)]
    private static partial Regex FractionFirst();

    /// <summary>Taille d'un fichier, d'un disque ou de ce qu'il en reste : elle peut dépasser 32 bits.</summary>
    [GeneratedRegex(@"\d(KB|MB|GB|TB|PB)\b|\b\d{10,}\b|\$\w*(total|done|free|size|bytes|needed|room|left)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Large();

    [GeneratedRegex(@"^(\[(long|int64|uint64|double|decimal)\]|\d{10,}|\d+\.\d)", RegexOptions.IgnoreCase)]
    private static partial Regex LargeFirst();
}
