using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Tests.Presets;

namespace Ntlike.Core.Tests.Linux.Identity;

/// <summary>Claviers du produit contre les listes des vrais installeurs (TestData/Linux/installers).</summary>
public sealed class LinuxKeyboardNamesTests
{
    internal static Dictionary<string, HashSet<string>> Installer(string file) =>
        File.ReadLines(Path.Combine(AppContext.BaseDirectory, "TestData", "Linux", "installers", file)).Where(l => l[0] != '#').Select(l => l.Split(' '))
            .ToDictionary(w => w[0], w => w.Skip(1).Append(string.Empty).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);

    /// <summary>Règles de <c>KeyboardModel.validate_setting</c>, et de ce que le produit propose ou qu'une personne saisit.</summary>
    [Theory]
    [InlineData("subiquity-keyboards-26.04.txt")]
    [InlineData("subiquity-keyboards-24.04.txt")]
    [InlineData("console-setup-keyboards-20.04.txt")]
    public void No_keyboard_is_refused(string file)
    {
        var installer = Installer(file);
        var source = File.ReadAllText(PresetTestFiles.InRepo("src/Ntlike.App/Services/Linux/LinuxChoices.cs")).ReplaceLineEndings("\n");
        var (layouts, variants) = (Table("Keyboards"), Table("KeyboardVariants"));
        Assert.InRange(layouts.Count, 30, 60);
        Assert.InRange(variants.Count, 12, 30);
        foreach (var layout in layouts.Concat(["us,ru", "us,fr,ru", "xx", "fr,xx", "xx,fr"]))
        {
            foreach (var variant in variants.Concat([string.Empty, ",", "oss,", ",dvorak", "bepo,intl,phonetic", "xx"]).Append(null))
            {
                if (LinuxKeyboardNames.ForInstaller(layout, variant) is not var (names, given))
                {
                    Assert.Equal("xx", layout);
                    continue;
                }

                var pairs = names.Split(',').Zip(given.Split(','), (l, v) => (l, v)).ToList();
                Assert.Equal((names.Split(',').Length, names.Split(',').Length), (given.Split(',').Length, pairs.Count));
                Assert.All(pairs, p => Assert.True(installer.TryGetValue(p.l, out var known) && known.Contains(p.v), $"{layout}/{variant} : {p}"));
            }
        }

        // Chaque variante proposée existe pour l'un des claviers proposés.
        Assert.All(variants, v => Assert.Contains(layouts, l => LinuxKeyboardNames.HasVariant(l, v)));

        List<string> Table(string name) =>
            [.. Regex.Matches(Regex.Match(source, $@"IReadOnlyList<InternationalChoice> {name} \{{ get; \}} =\s*\[(.*?)\n    \];", RegexOptions.Singleline).Groups[1].Value, "new\\(\"([^\"]+)\"").Select(m => m.Groups[1].Value)];
    }

    [Theory]
    [InlineData("fr", "oss", "fr", "oss")]
    [InlineData("fr,us", null, "fr,us", ",")]
    [InlineData("fr,us", "oss", "fr,us", "oss,")]
    [InlineData("us", "bepo", "us", "")]
    [InlineData("us,xx,fr", ",,bepo", "us,fr", ",bepo")]
    public void Pair_the_installer_knows_is_kept(string layout, string? variant, string expected, string expectedVariant) =>
        Assert.Equal((expected, expectedVariant), LinuxKeyboardNames.ForInstaller(layout, variant));
}
