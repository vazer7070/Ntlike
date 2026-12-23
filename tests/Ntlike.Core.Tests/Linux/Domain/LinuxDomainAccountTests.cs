using System.Text;
using Ntlike.Core.Domain;
using Ntlike.Core.Linux.Domain;

namespace Ntlike.Core.Tests.Linux.Domain;

public sealed class LinuxDomainAccountTests
{
    /// <summary>Exemples de la RFC 3962, annexe B.</summary>
    [Theory]
    [InlineData(17, 1, "42263C6E89F4FC28B8DF68EE09799F15")]
    [InlineData(18, 1, "FE697B52BC0D3CE14432BA036A92E65BBB52280990A2FA27883998D72AF30161")]
    [InlineData(17, 1200, "4C01CD46D632D01E6DBE230A01ED642A")]
    [InlineData(18, 1200, "55A6AC740AD17B4846941051E1E8B0A7548D93B0AB30A8BC3FF16280382B8C2A")]
    public void AesKeysFollowTheStandard(int encryption, int iterations, string expected) =>
        Assert.Equal(expected, Convert.ToHexString(KerberosKeytab.StringToKey(encryption, "password", "ATHENA.MIT.EDUraeburn", iterations)));

    [Fact]
    public void AKeytabIsReadBackAsItWasWritten()
    {
        var bytes = KerberosKeytab.ForComputer("Poste1", "Exemple.local", "secret");

        Assert.True(KerberosKeytab.IsKeytab(bytes));
        var keys = KerberosKeytab.Read(bytes)!;
        Assert.Equal(
            ["POSTE1$ 18", "POSTE1$ 17", "host/POSTE1 18", "host/POSTE1 17", "host/poste1.exemple.local 18", "host/poste1.exemple.local 17"],
            keys.Select(k => $"{k.Principal} {k.Encryption}"));
        Assert.All(keys, k => Assert.Equal(("EXEMPLE.LOCAL", 2), (k.Realm, k.Version)));
        Assert.Equal(KerberosKeytab.StringToKey(18, "secret", "EXEMPLE.LOCALhostposte1.exemple.local"), keys[0].Key);
        Assert.DoesNotContain(Convert.ToHexString(keys[0].Key), keys[0].ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ATruncatedKeytabIsRefused()
    {
        var bytes = KerberosKeytab.ForComputer("poste1", "exemple.local", "secret");

        Assert.Null(KerberosKeytab.Read(bytes.AsSpan(0, bytes.Length - 3)));
        Assert.Null(KerberosKeytab.Read("bonjour"u8));
        Assert.False(KerberosKeytab.IsKeytab("bonjour"u8));
    }

    [Fact]
    public void TheOfflineJoinFileGivesTheComputerAccount()
    {
        var account = OfflineJoinAccount.Read(OfflineDomainBlob.Read(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(LinuxDomainSamples.OfflineJoin)).ToArray()).Blob);

        Assert.NotNull(account);
        Assert.Equal(("essai.ntlike.test", "ESSAI", "BLOB3", 120), (account.Domain, account.NetbiosDomain, account.Computer, account.Password.Length));
        Assert.DoesNotContain(account.Password, account.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnotherFileIsNotAnOfflineJoin()
    {
        Assert.Null(OfflineJoinAccount.Read(null));
        Assert.Null(OfflineJoinAccount.Read("pas du base64"));
        Assert.Null(OfflineJoinAccount.Read(Convert.ToBase64String(new byte[400])));
        Assert.Null(OfflineJoinAccount.Read(LinuxDomainSamples.OfflineJoin[..400]));
    }

    [Theory]
    [InlineData("dupont", false, "dupont", null)]
    [InlineData(" @Postes Linux ", true, "Postes Linux", null)]
    [InlineData("%admins", true, "admins", null)]
    [InlineData(@"EXEMPLE\dupont", false, "dupont", null)]
    [InlineData(@"court\dupont", false, "dupont", null)]
    [InlineData("dupont@exemple.local", false, "dupont", null)]
    [InlineData("@groupe@autre.local", true, "groupe", "autre.local")]
    [InlineData(@"@AUTRE\groupe", true, "groupe", "AUTRE")]
    public void MembersAreReadInEveryForm(string text, bool isGroup, string name, string? domain) =>
        Assert.Equal(new LinuxDomainMember(isGroup, name, domain), LinuxDomainMember.Parse(text, "exemple.local", "COURT"));

    [Theory]
    [InlineData("")]
    [InlineData("@")]
    [InlineData(@"EXEMPLE\")]
    [InlineData("a:b")]
    [InlineData("a@b c")]
    [InlineData("a\nb")]
    public void ImpossibleMembersAreRefused(string text) => Assert.Null(LinuxDomainMember.Parse(text, "exemple.local"));
}
