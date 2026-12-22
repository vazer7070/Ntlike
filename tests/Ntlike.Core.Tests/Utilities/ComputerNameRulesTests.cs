using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Utilities;

/// <summary>Règles communes des noms d'ordinateur (source : conventions de nommage Active Directory de Microsoft Learn).</summary>
public sealed class ComputerNameRulesTests
{
    [Theory]
    [InlineData("PC-0001")]
    [InlineData("AB")]
    [InlineData("PC")]
    [InlineData("1A")]
    [InlineData("a1")]
    [InlineData("ABCDEFGHIJKLMNO")]
    [InlineData("SERVER1")]
    [InlineData("PC-SERVER")]
    [InlineData("BA1")]
    public void Accepted_names(string name)
    {
        Assert.Empty(ComputerNameRules.Problems(name));
        Assert.Null(ComputerNameRules.Check(name));
        Assert.Null(UnattendValidation.CheckComputerName(name));
    }

    [Theory]
    [InlineData(null, ComputerNameProblem.Empty, "vide")]
    [InlineData(" ", ComputerNameProblem.Empty, "vide")]
    [InlineData("A", ComputerNameProblem.TooShort, "au moins 2 caractères")]
    [InlineData("ABCDEFGHIJKLMNOP", ComputerNameProblem.TooLong, "dépasse 15 caractères")]
    [InlineData("PC_01", ComputerNameProblem.InvalidCharacters, "lettres non accentuées")]
    [InlineData("PÉ01", ComputerNameProblem.InvalidCharacters, "lettres non accentuées")]
    [InlineData("PC.01", ComputerNameProblem.InvalidCharacters, "lettres non accentuées")]
    [InlineData("-PC", ComputerNameProblem.EdgeHyphen, "tiret")]
    [InlineData("PC-", ComputerNameProblem.EdgeHyphen, "tiret")]
    [InlineData("0123456", ComputerNameProblem.DigitsOnly, "uniquement de chiffres")]
    [InlineData("SY", ComputerNameProblem.Reserved, "descripteurs de sécurité")]
    [InlineData("sy", ComputerNameProblem.Reserved, "descripteurs de sécurité")]
    [InlineData("gw", ComputerNameProblem.Reserved, "RFC 952")]
    [InlineData("Server", ComputerNameProblem.Reserved, "mot réservé de Windows")]
    public void Refused_names(string? name, ComputerNameProblem problem, string reason)
    {
        Assert.Equal([problem], ComputerNameRules.Problems(name));
        Assert.Contains(reason, ComputerNameRules.Check(name), StringComparison.Ordinal);
        Assert.Equal(ComputerNameRules.Check(name), UnattendValidation.CheckComputerName(name));
    }

    [Fact]
    public void Every_problem_of_a_name_is_listed()
    {
        Assert.Equal([ComputerNameProblem.TooShort, ComputerNameProblem.DigitsOnly], ComputerNameRules.Problems("7"));
        Assert.Equal([ComputerNameProblem.TooLong, ComputerNameProblem.InvalidCharacters, ComputerNameProblem.EdgeHyphen], ComputerNameRules.Problems("-SALLE INFORMATIQUE"));
    }

    [Fact]
    public void Reserved_lists_match_the_published_tables()
    {
        Assert.Equal(66, ComputerNameRules.SddlSidStrings.Count);
        Assert.Equal(ComputerNameRules.SddlSidStrings.Order(StringComparer.Ordinal), ComputerNameRules.SddlSidStrings);
        Assert.All(ComputerNameRules.SddlSidStrings, s => Assert.Matches("^[A-Z]{2}$", s));
        Assert.Equal(["GATEWAY", "GW", "TAC"], ComputerNameRules.RfcReservedNames);
        Assert.Equal(19, ComputerNameRules.WindowsReservedWords.Count);

        var all = ComputerNameRules.ReservedNameList.Split(' ');
        Assert.Equal(66 + 3 + 19, all.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(all, name => Assert.True(ComputerNameRules.IsReserved(name.ToLowerInvariant())));
        Assert.False(ComputerNameRules.IsReserved("PC"));
    }

    [Fact]
    public void Safe_prefix_makes_every_reserved_name_valid() =>
        Assert.All(ComputerNameRules.ReservedNameList.Split(' '), name => Assert.Null(ComputerNameRules.Check(ComputerNameRules.SafePrefix + name)));
}
