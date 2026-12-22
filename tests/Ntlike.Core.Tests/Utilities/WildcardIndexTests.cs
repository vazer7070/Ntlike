using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Utilities;

public class WildcardIndexTests
{
    [Fact]
    public void First_pattern_added_wins()
    {
        var index = Index("Contoso.B", "contoso.*", "*", "Contoso.A*");
        Assert.Equal(1, index.FirstMatch("Contoso.A_1.0"));
        Assert.Equal(0, index.FirstMatch("CONTOSO.b"));
        Assert.Equal(2, index.FirstMatch("Fabrikam"));
        Assert.Equal(2, index.FirstMatch(string.Empty));
        Assert.Equal(-1, index.FirstMatch(null));
        Assert.Equal(-1, Index("Contoso.B", "?ontoso.C").FirstMatch("Contoso.A"));
        Assert.Equal(-1, Index().FirstMatch("Contoso.A"));
    }

    /// <summary>Même résultat qu'une comparaison de chaque motif, sur des noms et des motifs tirés au hasard.</summary>
    [Fact]
    public void Same_result_as_comparing_every_pattern()
    {
        var random = new Random(20261222);
        for (var round = 0; round < 300; round++)
        {
            var patterns = Enumerable.Range(0, random.Next(1, 12)).Select(_ => Text(random, "aAbéÉ*?", 6)).ToArray();
            var index = Index(patterns);
            for (var i = 0; i < 30; i++)
            {
                var name = Text(random, "aAbBéÉ", 6);
                Assert.True(
                    Array.FindIndex(patterns, p => Wildcard.IsMatch(name, p)) == index.FirstMatch(name),
                    $"« {name} » avec {string.Join(", ", patterns)}");
            }
        }
    }

    private static WildcardIndex Index(params string[] patterns)
    {
        var index = new WildcardIndex();
        foreach (var pattern in patterns)
        {
            index.Add(pattern);
        }

        Assert.Equal(patterns.Length, index.Count);
        return index;
    }

    private static string Text(Random random, string alphabet, int length) =>
        string.Concat(Enumerable.Range(0, random.Next(length + 1)).Select(_ => alphabet[random.Next(alphabet.Length)]));
}
