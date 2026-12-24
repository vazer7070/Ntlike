using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;

namespace Ntlike.Core.Tests.Catalog;

public partial class EmbeddedTemplatesTests
{
    [Theory]
    [InlineData("Common/GeneratedHeader.txt")]
    [InlineData(@"Common\GeneratedHeader.txt")]
    [InlineData("Common.GeneratedHeader.txt")]
    public void ReadText_FindsTemplatesInSubfoldersWhateverTheSeparator(string name)
    {
        Assert.True(EmbeddedTemplates.Exists(name));
        Assert.Contains("NTLike", EmbeddedTemplates.ReadText(name));
    }

    [Fact]
    public void ListFiles_ContainsCommonHeader()
    {
        Assert.Contains(EmbeddedTemplates.ListFiles(), n => EmbeddedTemplates.NormalizeResourceName(n) == "Common.GeneratedHeader.txt");
    }

    [Fact]
    public void ReadText_MissingTemplateThrows()
    {
        Assert.False(EmbeddedTemplates.Exists("Common/Absent.txt"));
        Assert.Throws<FileNotFoundException>(() => EmbeddedTemplates.ReadText("Common/Absent.txt"));
    }

    /// <summary>
    /// Les étapes s'exécutent sous « pipefail » : un programme dont le lecteur s'arrête dès qu'il a trouvé est tué, et la recherche réussie passe
    /// pour un échec, de temps en temps. Écrire <c>grep -q … &lt;&lt;&lt;"$(…)"</c> et <c>| sed -n 1p</c>.
    /// </summary>
    [Fact]
    public void Linux_steps_never_stop_reading_a_pipe()
    {
        var scripts = EmbeddedTemplates.ListFiles().Select(EmbeddedTemplates.NormalizeResourceName)
            .Where(n => n.StartsWith("Linux.", StringComparison.Ordinal) && n.EndsWith(".sh", StringComparison.Ordinal)).ToList();
        Assert.True(scripts.Count > 40, $"{scripts.Count} script(s) lu(s)");
        var found = scripts
            .SelectMany(n => EmbeddedTemplates.ReadText(n).Split('\n').Select((line, i) => $"{n}:{i + 1} {line.Trim()}"))
            .Where(l => EarlyReader().IsMatch(l) && !l.Contains("|| true", StringComparison.Ordinal))
            .ToList();

        Assert.True(found.Count == 0, string.Join(Environment.NewLine, found));
    }

    /// <summary>Ces fichiers sont lus à la suite par le même shell : une deuxième fonction du même nom remplacerait la première sans rien dire.</summary>
    [Fact]
    public void Linux_functions_are_defined_once()
    {
        var functions = EmbeddedTemplates.ListFiles().Select(EmbeddedTemplates.NormalizeResourceName)
            .Where(n => (n.StartsWith("Linux.common.", StringComparison.Ordinal) || n.StartsWith("Linux.host.", StringComparison.Ordinal)) && n.EndsWith(".sh", StringComparison.Ordinal))
            .SelectMany(n => ShellFunction().Matches(EmbeddedTemplates.ReadText(n)).Select(m => (Name: m.Groups[1].Value, File: n)))
            .GroupBy(f => f.Name, StringComparer.Ordinal)
            .ToList();

        Assert.True(functions.Count > 300, $"{functions.Count} fonction(s) lue(s)");
        Assert.True(functions.TrueForAll(f => f.Count() == 1), string.Join(Environment.NewLine, functions.Where(f => f.Count() > 1).Select(f => $"{f.Key} : {string.Join(", ", f.Select(p => p.File))}")));
    }

    [GeneratedRegex(@"^(\w+)\(\)", RegexOptions.Multiline)]
    private static partial Regex ShellFunction();

    [GeneratedRegex(@"(?<!\|)\| *(grep +(-\w+ +)*-\w*q|head -|(ntl_)?awk\b((?!END).)*\bexit\b|sed\b.*[0-9/{;] *q\b)")]
    private static partial Regex EarlyReader();
}
