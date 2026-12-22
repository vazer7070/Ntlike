using Ntlike.Core.Unattend;

namespace Ntlike.Core.Tests.Unattend;

/// <summary>Règles de validation des valeurs du fichier de réponses (sources : docs/dev/research/unattend.md).</summary>
public sealed class UnattendValidationTests
{
    [Theory]
    [InlineData("PC-0001")]
    [InlineData("a1")]
    [InlineData("ABCDEFGHIJKLMNO")]
    [InlineData("1PC")]
    [InlineData("W11-COMPTA-07")]
    public void Valid_computer_names(string name) => Assert.Null(UnattendValidation.CheckComputerName(name));

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("ABCDEFGHIJKLMNOP")]
    [InlineData("12345")]
    [InlineData("DC")]
    [InlineData("domain")]
    [InlineData("-PC")]
    [InlineData("PC-")]
    [InlineData("PC_01")]
    [InlineData("PC 01")]
    [InlineData("PC.01")]
    [InlineData("PÉ01")]
    [InlineData("*")]
    public void Invalid_computer_names(string name) => Assert.NotNull(UnattendValidation.CheckComputerName(name));

    [Theory]
    [InlineData("PC-{SERIAL:8}", null)]
    [InlineData("{MAC}", null)]
    [InlineData("LAB-{RANDOM:4}", null)]
    [InlineData("COMPTA-{SERIAL:8}", null)]
    [InlineData("SALLE-INFO-{SERIAL}", null)]
    [InlineData("COMPTA-{SERIAL:9}", "16 caractères au moins")]
    [InlineData("SALLE-INFORMATIQUE-{SERIAL}", "20 caractères au moins")]
    [InlineData("PC-0001", "aucun jeton")]
    [InlineData("PC-{SERIE}", "jeton inconnu")]
    [InlineData("PC_{SERIAL}", "texte fixe")]
    [InlineData("PC-{RANDOM:16}", "longueur")]
    [InlineData("PC-{RANDOM:0}", "longueur")]
    [InlineData("", "vide")]
    public void Computer_name_patterns(string pattern, string? expectedError)
    {
        var error = UnattendValidation.CheckComputerNamePattern(pattern);
        if (expectedError is null)
        {
            Assert.Null(error);
        }
        else
        {
            Assert.NotNull(error);
            Assert.Contains(expectedError, error, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("PC-{SERIAL:8}", 11)]
    [InlineData("PC-{SERIAL}", 18)]
    [InlineData("PC-{RANDOM}", 9)]
    [InlineData("{mac:6}-{random:3}", 10)]
    public void Computer_name_pattern_lengths(string pattern, int expected) => Assert.Equal(expected, UnattendValidation.ComputerNamePatternMaxLength(pattern));

    [Theory]
    [InlineData("itadmin", true)]
    [InlineData("Jean Dupont", true)]
    [InlineData("ABCDEFGHIJKLMNOPQRST", true)]
    [InlineData("ABCDEFGHIJKLMNOPQRSTU", false)]
    [InlineData("it/admin", false)]
    [InlineData("it@admin", false)]
    [InlineData("it%admin", false)]
    [InlineData("Administrator", false)]
    [InlineData("guest", false)]
    [InlineData("...", false)]
    [InlineData("", false)]
    public void Account_names(string name, bool valid) => Assert.Equal(valid, UnattendValidation.CheckAccountName(name) is null);

    [Theory]
    [InlineData("WORKGROUP", true)]
    [InlineData("COMPTA", true)]
    [InlineData("GROUPE-DE-TRAVAIL", false)]
    [InlineData("COMPTA;RH", false)]
    [InlineData("", false)]
    public void Workgroup_names(string name, bool valid) => Assert.Equal(valid, UnattendValidation.CheckWorkgroupName(name) is null);

    [Theory]
    [InlineData("corp.contoso.local", true)]
    [InlineData("CORP", true)]
    [InlineData("contoso.com", true)]
    [InlineData("corp..local", false)]
    [InlineData("-corp.local", false)]
    [InlineData("corp_ad.local", false)]
    [InlineData("", false)]
    public void Domain_names(string name, bool valid) => Assert.Equal(valid, UnattendValidation.CheckDomainName(name) is null);

    [Theory]
    [InlineData("VK7JG-NPHTM-C97JM-9MPGT-3V66T", true)]
    [InlineData("vk7jg-nphtm-c97jm-9mpgt-3v66t", true)]
    [InlineData(" VK7JG-NPHTM-C97JM-9MPGT-3V66T ", true)]
    [InlineData("VK7JGNPHTMC97JM9MPGT3V66T", false)]
    [InlineData("VK7JG-NPHTM-C97JM-9MPGT", false)]
    [InlineData("VK7JG-NPHTM-C97JM-9MPGT-3V66!", false)]
    [InlineData("", false)]
    public void Product_keys(string key, bool valid) => Assert.Equal(valid, UnattendValidation.CheckProductKey(key) is null);

    [Fact]
    public void Product_keys_are_normalized_to_upper_case() =>
        Assert.Equal("VK7JG-NPHTM-C97JM-9MPGT-3V66T", UnattendValidation.NormalizeProductKey(" vk7jg-nphtm-c97jm-9mpgt-3v66t "));

    [Theory]
    [InlineData("fr-FR", true)]
    [InlineData("en-US", true)]
    [InlineData("zh-CN", true)]
    [InlineData("sr-Latn-RS", true)]
    [InlineData("fr_FR", false)]
    [InlineData("français", false)]
    [InlineData("", false)]
    public void Language_tags(string tag, bool valid) => Assert.Equal(valid, UnattendValidation.CheckLanguageTag(tag) is null);

    [Theory]
    [InlineData("040c:0000040c", true)]
    [InlineData("040C:0000040C", true)]
    [InlineData("fr-FR", true)]
    [InlineData("040c:0000040c;0409:00000409", true)]
    [InlineData("040c", false)]
    [InlineData("040c:040c", false)]
    [InlineData("", false)]
    public void Input_locales(string value, bool valid) => Assert.Equal(valid, UnattendValidation.CheckInputLocale(value) is null);

    [Theory]
    [InlineData("OU=Postes,DC=corp,DC=contoso,DC=local", true)]
    [InlineData("OU=Postes,OU=Paris,DC=contoso,DC=com", true)]
    [InlineData("CN=Computers,DC=contoso,DC=com", true)]
    [InlineData("Postes", false)]
    [InlineData("OU=Postes", false)]
    [InlineData("", false)]
    public void Organizational_units(string dn, bool valid) => Assert.Equal(valid, UnattendValidation.CheckOrganizationalUnit(dn) is null);

    [Fact]
    public void Domain_is_derived_from_the_distinguished_name() =>
        Assert.Equal("corp.contoso.local", UnattendValidation.DomainFromDistinguishedName("OU=Postes,DC=corp,DC=contoso,DC=local"));

    [Theory]
    [InlineData("svc-join", true)]
    [InlineData("svc-join@corp.contoso.local", true)]
    [InlineData(@"CORP\svc-join", false)]
    [InlineData("svc-join@", false)]
    [InlineData("@corp.local", false)]
    [InlineData(" svc-join", false)]
    [InlineData("svc:join", false)]
    [InlineData("", false)]
    public void Join_usernames(string username, bool valid) => Assert.Equal(valid, UnattendValidation.CheckJoinUsername(username) is null);
}

/// <summary>Masquage des mots de passe : base64 de l'UTF-16 LE du mot de passe suivi du nom de l'élément (vecteurs de la recherche).</summary>
public sealed class UnattendPasswordTests
{
    [Theory]
    [InlineData("P@ss", UnattendPasswordKind.Password, "UABAAHMAcwBQAGEAcwBzAHcAbwByAGQA")]
    [InlineData("P@ss", UnattendPasswordKind.AdministratorPassword, "UABAAHMAcwBBAGQAbQBpAG4AaQBzAHQAcgBhAHQAbwByAFAAYQBzAHMAdwBvAHIAZAA=")]
    [InlineData("", UnattendPasswordKind.Password, "UABhAHMAcwB3AG8AcgBkAA==")]
    [InlineData("admin", UnattendPasswordKind.Password, "YQBkAG0AaQBuAFAAYQBzAHMAdwBvAHIAZAA=")]
    [InlineData("admin", UnattendPasswordKind.AdministratorPassword, "YQBkAG0AaQBuAEEAZABtAGkAbgBpAHMAdAByAGEAdABvAHIAUABhAHMAcwB3AG8AcgBkAA==")]
    public void Encode_matches_the_known_vectors(string password, UnattendPasswordKind kind, string expected)
    {
        Assert.Equal(expected, UnattendPassword.Encode(password, kind));
        Assert.True(UnattendPassword.TryDecode(expected, kind, out var decoded));
        Assert.Equal(password, decoded);
    }

    [Fact]
    public void Suffix_is_the_element_name()
    {
        Assert.Equal("Password", UnattendPassword.Suffix(UnattendPasswordKind.Password));
        Assert.Equal("AdministratorPassword", UnattendPassword.Suffix(UnattendPasswordKind.AdministratorPassword));
    }

    [Theory]
    [InlineData("not base64")]
    [InlineData("UABhAHMAcwB3AG8AcgBkAA")]
    [InlineData("YQBkAG0AaQBuAA==")]
    public void Decode_rejects_values_without_the_suffix(string value) =>
        Assert.False(UnattendPassword.TryDecode(value, UnattendPasswordKind.Password, out _));

    [Fact]
    public void Non_ascii_passwords_round_trip()
    {
        var encoded = UnattendPassword.Encode("Été2026€", UnattendPasswordKind.Password);
        Assert.True(UnattendPassword.TryDecode(encoded, UnattendPasswordKind.Password, out var decoded));
        Assert.Equal("Été2026€", decoded);
    }
}
