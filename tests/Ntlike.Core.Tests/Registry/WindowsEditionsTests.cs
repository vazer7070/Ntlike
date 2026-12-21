using Ntlike.Core.Registry;
using static Ntlike.Core.Tests.Registry.RegistryTestSupport;

namespace Ntlike.Core.Tests.Registry;

public class WindowsEditionsTests
{
    [Theory]
    [InlineData("Core", WindowsEditions.Home)]
    [InlineData("CoreN", WindowsEditions.Home)]
    [InlineData("CoreSingleLanguage", WindowsEditions.Home)]
    [InlineData("CoreCountrySpecific", WindowsEditions.Home)]
    [InlineData("Professional", WindowsEditions.Professional)]
    [InlineData("ProfessionalN", WindowsEditions.Professional)]
    [InlineData("ProfessionalWorkstation", WindowsEditions.Professional)]
    [InlineData("ProfessionalEducation", WindowsEditions.Professional)]
    [InlineData("Enterprise", WindowsEditions.Enterprise)]
    [InlineData("EnterpriseN", WindowsEditions.Enterprise)]
    [InlineData("EnterpriseS", WindowsEditions.Enterprise)]
    [InlineData("IoTEnterpriseS", WindowsEditions.Enterprise)]
    [InlineData("ServerRdsh", WindowsEditions.Enterprise)]
    [InlineData("Education", WindowsEditions.Education)]
    [InlineData("EducationN", WindowsEditions.Education)]
    [InlineData("ServerStandard", WindowsEditions.Server)]
    [InlineData("ServerDatacenterCor", WindowsEditions.Server)]
    [InlineData(" professional ", WindowsEditions.Professional)]
    [InlineData("CloudEdition", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void FamilyOf_classifies_edition_ids(string? editionId, string? family)
    {
        Assert.Equal(family, WindowsEditions.FamilyOf(editionId));
    }

    [Theory]
    [InlineData("Professional", "Professional", "Client", true)]
    [InlineData("professional", "ProfessionalWorkstation", "Client", true)]
    [InlineData("Home", "Professional", "Client", false)]
    [InlineData("Enterprise", "Enterprise", "Client", true)]
    [InlineData("Enterprise", "ServerRdsh", "Client", true)]
    [InlineData("Education", "ProfessionalEducation", "Client", false)]
    [InlineData("Server", "ServerStandard", "Server Core", true)]
    [InlineData("Server", "ServerStandard", null, true)]
    [InlineData("Server", null, "Server", true)]
    [InlineData("Server", "Professional", "Client", false)]
    [InlineData("Server", "ServerRdsh", "Client", false)]
    [InlineData("Client", "Professional", "Client", true)]
    [InlineData("Client", "ServerRdsh", "Client", true)]
    [InlineData("Client", "ServerStandard", "Server", false)]
    [InlineData("Client", null, "WindowsPE", false)]
    [InlineData("Enterprise", null, "Server", false)]
    [InlineData("EnterpriseS", "EnterpriseS", "Client", true)]
    [InlineData("enterprises", "EnterpriseS", "Client", true)]
    [InlineData("EnterpriseS", "Enterprise", "Client", false)]
    public void Matches_known_editions(string token, string? editionId, string? installationType, bool expected)
    {
        Assert.Equal(expected, WindowsEditions.Matches(token, Edition(editionId, installationType)));
    }

    [Theory]
    [InlineData("Enterprise", null, "Client")]
    [InlineData("Enterprise", null, null)]
    [InlineData("EnterpriseS", null, "Client")]
    [InlineData("Server", null, null)]
    [InlineData("Client", null, null)]
    public void Matches_is_unknown_without_edition_information(string token, string? editionId, string? installationType)
    {
        Assert.Null(WindowsEditions.Matches(token, Edition(editionId, installationType)));
        Assert.Null(WindowsEditions.Matches(token, null));
    }

    [Fact]
    public void Matches_rejects_empty_tokens()
    {
        Assert.Throws<ArgumentException>(() => WindowsEditions.Matches(" ", null));
    }

    [Fact]
    public void MatchesAny_combines_tokens()
    {
        string[] restricted = [WindowsEditions.Enterprise, WindowsEditions.Education, WindowsEditions.Server];

        Assert.True(WindowsEditions.MatchesAny(restricted, Edition("Education")));
        Assert.True(WindowsEditions.MatchesAny(restricted, Edition("ServerDatacenter", "Server")));
        Assert.False(WindowsEditions.MatchesAny(restricted, Edition("Professional")));
        Assert.Null(WindowsEditions.MatchesAny(restricted, Edition(null, "Client")));
        Assert.Null(WindowsEditions.MatchesAny(restricted, null));
        Assert.False(WindowsEditions.MatchesAny([], Edition("Professional")));
    }

    [Theory]
    [InlineData("Enterprise", true)]
    [InlineData("EnterpriseS", true)]
    [InlineData("IoTEnterpriseS", true)]
    [InlineData("Pro N", false)]
    [InlineData("Pro-N", false)]
    [InlineData("Éducation", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidToken_accepts_ascii_letters_and_digits(string? token, bool valid)
    {
        Assert.Equal(valid, WindowsEditions.IsValidToken(token));
    }

    [Fact]
    public void Describe_names_the_edition()
    {
        Assert.Equal("EnterpriseS", WindowsEditions.Describe(Edition("EnterpriseS")));
        Assert.Equal("Server Core", WindowsEditions.Describe(Edition(null, "Server Core")));
        Assert.Equal("édition inconnue", WindowsEditions.Describe(Edition(null, null)));
        Assert.Equal("édition inconnue", WindowsEditions.Describe(null));
    }

    [Fact]
    public void Families_are_the_documented_tokens()
    {
        Assert.Equal(["Home", "Professional", "Enterprise", "Education", "Server", "Client"], WindowsEditions.Families);
        Assert.All(WindowsEditions.Families, f => Assert.True(WindowsEditions.IsValidToken(f)));
    }
}
