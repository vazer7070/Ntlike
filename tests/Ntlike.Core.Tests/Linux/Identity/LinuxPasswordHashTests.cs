using Ntlike.Core.Linux.Identity;

namespace Ntlike.Core.Tests.Linux.Identity;

public sealed class LinuxPasswordHashTests
{
    /// <summary>Exemples de la spécification d'Ulrich Drepper, et deux mots de passe passés à « openssl passwd -6 ».</summary>
    [Theory]
    [InlineData("Hello world!", "saltstring", 5000, "$6$saltstring$svn8UoSVapNtMuq1ukKS4tPQd8iKwSMHWjlO/O817G3uBnIFNjnQJuesI68OTLiBFdcbYEdFCoEOfaS35inz1")]
    [InlineData("Hello world!", "saltstringsaltst", 10000, "$6$rounds=10000$saltstringsaltst$OW1/O6BYHV6BcXZu8QVeXbDWra3Oeqh0sbHbbMCVNSnCM/UrjmM0Dp8vOuZeHBy/YTBmSK6H9qs/y3RnOaw5v.")]
    [InlineData("This is just a test", "toolongsaltstrin", 5000, "$6$toolongsaltstrin$lQ8jolhgVRVhY4b5pZKaysCLi0QBxGoNeKQzQ3glMhwllF7oGDZxUhx1yxdYcz/e1JSbq3y6JMxxl8audkUEm0")]
    public void Sha512_crypt_matches_the_specification(string password, string salt, int rounds, string expected) =>
        Assert.Equal(expected, LinuxPasswordHash.Sha512(password, salt, rounds));

    [Theory]
    [InlineData("$6$saltstring$svn8UoSVapNtMuq1ukKS4tPQd8iKwSMHWjlO")]
    [InlineData("$y$j9T$F5Jx5fExrKuPp53xLKQ..1$X3DX6M94c7o.9agCG9G317fhZg9SqC.5i5rd.RhAtQ7")]
    public void Hashes_are_kept(string hash) => Assert.Equal(hash, LinuxPasswordHash.Of(hash));

    [Fact]
    public void Each_hash_has_its_own_salt()
    {
        var first = LinuxPasswordHash.Of("mot de passe é");

        Assert.StartsWith("$6$", first, StringComparison.Ordinal);
        Assert.NotEqual(first, LinuxPasswordHash.Of("mot de passe é"));
        Assert.Equal(first, LinuxPasswordHash.Sha512("mot de passe é", first.Split('$')[2], 5000));
    }
}
