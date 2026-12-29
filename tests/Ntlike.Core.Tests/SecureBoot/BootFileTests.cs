using System.Security.Cryptography.X509Certificates;
using Ntlike.Core.Imaging;
using Ntlike.Core.SecureBoot;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.SecureBoot;

/// <summary>Autorités d'essai, à la place de celles de Microsoft.</summary>
internal static class TestBoot
{
    public static TestBootAuthority Windows2011 { get; } = new("Essai Windows 2011");

    public static TestBootAuthority Windows2023 { get; } = new("Essai Windows 2023");

    public static TestBootAuthority Uefi2011 { get; } = new("Essai UEFI 2011");

    public static TestBootAuthority Uefi2023 { get; } = new("Essai UEFI 2023");

    public static TestBootAuthority Site { get; } = new("Site Contoso");

    public static BootFileReader Reader(params X509Certificate2[] site) => new(site, new Dictionary<BootAuthority, X509Certificate2>
    {
        [BootAuthority.WindowsPca2011] = Windows2011.Certificate,
        [BootAuthority.WindowsUefiCa2023] = Windows2023.Certificate,
        [BootAuthority.MicrosoftUefiCa2011] = Uefi2011.Certificate,
        [BootAuthority.MicrosoftUefiCa2023] = Uefi2023.Certificate,
    });

    public static BootFile Read(TestBootFile file, string name = "bootmgfw.efi", params X509Certificate2[] site) =>
        Reader(site).Read(file.ToArray(), name) ?? throw new InvalidDataException(name);
}

public class BootFileTests
{
    private const string ArmManager = "075EEA060589548BA060B2FEED10DA3C20C7FE9B17CD026B94E8A683B8115238";

    private const string RecentLoader = "86A9482509A434CA61EA4D12B6010A9013E5D3FBFF09B14799EBC87C124BCFF0";

    private static readonly Guid BootManager = new("9d132b61-59d5-4388-ab1c-185c3cb2eb92");

    private static string Verdicts(BootFile file, BootFile? shim = null) => string.Concat(FirmwareTrust.Families.Select(t => t.Check(file, shim).Starts ? 'o' : 'n'));

    [Fact]
    public void Certificates_AreThoseOfMicrosoft()
    {
        // Empreintes SHA-1 publiées par Microsoft (« Windows Secure Boot Key Creation and Management Guidance »).
        var published = new Dictionary<BootAuthority, string>
        {
            [BootAuthority.WindowsPca2011] = "580A6F4CC4E4B669B9EBDC1B2B3E087B80D0678D",
            [BootAuthority.WindowsUefiCa2023] = "45A0FA32604773C82433C3B7D59E7466B3AC0C67",
            [BootAuthority.MicrosoftUefiCa2011] = "46DEF63B5CE61CF8BA0DE2E6639C1019D0ED14F3",
            [BootAuthority.MicrosoftUefiCa2023] = "B5EEB4A6706048073F0ED296E7F580A790B59EAA",
            [BootAuthority.MicrosoftOptionRomCa2023] = "3FB39E2B8BD183BF9E4594E72183CA60AFCD4277",
            [BootAuthority.MicrosoftKek2011] = "31590BFD89C9D74ED087DFAC66334B3931254B30",
            [BootAuthority.MicrosoftKek2023] = "459AB6FB5E284D272D5E3E6ABC8ED663829D632B",
        };

        Assert.Equal(published, BootAuthorities.Certificates.ToDictionary(c => c.Key, c => c.Value.Thumbprint));
        Assert.All(BootAuthorities.Certificates, c => Assert.Equal(c.Key, BootAuthorities.Of(c.Value)));
        Assert.Null(BootAuthorities.Of(TestBoot.Site.Certificate));
    }

    [Fact]
    public void BootManager_IsRead()
    {
        var file = TestBoot.Read(new TestBootFile().SecurityVersion(7, 3).SignedBy(TestBoot.Windows2011));

        Assert.True(file.IsEfi);
        Assert.Equal(ImageArchitecture.Amd64, file.Architecture);
        Assert.Equal("Windows Production PCA 2011", file.SignedBy);
        Assert.Equal("Essai Windows 2011 Signer", Assert.Single(file.Signatures).Signer);
        Assert.Equal("SVN 7.3", file.Level);
        Assert.Equal("oon", Verdicts(file));
        Assert.Equal("Windows Production PCA 2011 révoqué", FirmwareTrust.Revoked2011.Check(file).Reason);
    }

    [Theory]
    [InlineData(2023, "noo")]
    [InlineData(0, "nnn")]
    public void Families_FollowTheAuthority(int year, string expected)
    {
        var file = new TestBootFile();
        Assert.Equal(expected, Verdicts(TestBoot.Read(year == 0 ? file : file.SignedBy(TestBoot.Windows2023))));
    }

    [Theory]
    [InlineData(3, "bootx64.efi", "non")]
    [InlineData(5, "bootx64.efi", "noo")]
    [InlineData(3, "cdboot.efi", "noo")]
    public void Revocation_AsksForAMinimumVersion(ushort major, string name, string expected) =>
        Assert.Equal(expected, Verdicts(TestBoot.Read(new TestBootFile().SecurityVersion(major, 0).SignedBy(TestBoot.Windows2023), name)));

    [Fact]
    public void SeveralSignatures_OneIsEnough_ButARevokedOneBlocks()
    {
        var shim = TestBoot.Read(new TestBootFile().Sbat(("shim", 4)).Vendor(TestBoot.Site.Certificate).SignedBy(TestBoot.Uefi2011, TestBoot.Uefi2023), "shimx64.efi");
        var windows = TestBoot.Read(new TestBootFile().SignedBy(TestBoot.Windows2023, TestBoot.Windows2011));

        Assert.Equal("Microsoft UEFI CA 2011 + Microsoft UEFI CA 2023", shim.SignedBy);
        Assert.Equal("shim 4", shim.Level);
        Assert.Equal("ooo", Verdicts(shim));

        // Règle du micrologiciel : une signature d'une autorité révoquée refuse le fichier, même bien signé par ailleurs.
        Assert.Equal("oon", Verdicts(windows));
    }

    [Fact]
    public void ChangedFile_IsNotSigned()
    {
        var content = new TestBootFile().Text("contenu").SignedBy(TestBoot.Windows2011).ToArray();
        content[0x600] ^= 1;

        var file = TestBoot.Reader().Read(content, "bootmgfw.efi")!;

        Assert.Equal("signature fausse", file.SignedBy);
        Assert.Equal("fichier modifié après la signature", Assert.Single(file.Signatures).Problem);
        Assert.Equal("nnn", Verdicts(file));
    }

    [Fact]
    public void Checksum_DoesNotCount()
    {
        var content = new TestBootFile().SignedBy(TestBoot.Windows2011).ToArray();
        content[0x80 + 24 + 64] ^= 1;

        Assert.True(Assert.Single(TestBoot.Reader().Read(content, "a.efi")!.Signatures).IsValid);
    }

    [Fact]
    public void SecondLoader_IsAcceptedByItsShimOnly()
    {
        var shim = TestBoot.Read(new TestBootFile().Sbat(("shim", 4)).Vendor(TestBoot.Site.Certificate).SignedBy(TestBoot.Uefi2011), "shimx64.efi");
        var loader = TestBoot.Read(new TestBootFile().Sbat(("grub", 5)).SignedBy(TestBoot.Site), "grubx64.efi");

        Assert.Equal("Site Contoso", loader.SignedBy);
        Assert.Equal("nnn", Verdicts(loader));
        Assert.Equal("ooo", Verdicts(loader, shim));
        Assert.Equal("accepté par shimx64.efi", FirmwareTrust.Both.Check(loader, shim).Reason);
        Assert.Equal("autorité inconnue", FirmwareTrust.Both.Check(loader).Reason);

        // Un shim que le micrologiciel refuse n'ouvre rien.
        var unsigned = TestBoot.Read(new TestBootFile().Sbat(("shim", 4)).Vendor(TestBoot.Site.Certificate), "shimx64.efi");
        Assert.Equal("shimx64.efi : non signé", FirmwareTrust.Both.Check(loader, unsigned).Reason);
    }

    [Fact]
    public void SiteCertificate_IsRecognized()
    {
        var file = TestBoot.Read(new TestBootFile().SignedBy(TestBoot.Site), "ipxe.efi", TestBoot.Site.Certificate);

        Assert.Equal(BootAuthority.Site, Assert.Single(file.Authorities));
        Assert.True(FirmwareTrust.Of("site", SignatureDatabase.Read(TestSignatureList.Certificates(TestBoot.Site.Certificate))).Check(file).Starts);
    }

    /// <summary>Les trois SVN de <c>dbx_info_msft_latest.json</c> (microsoft/secureboot_objects, 1er décembre 2026).</summary>
    [Fact]
    public void Database_ReadsTheVersionsPublishedByMicrosoft()
    {
        var dbx = SignatureDatabase.Read(TestSignatureList.Hashes(
            Convert.FromHexString("01612B139DD5598843AB1C185C3CB2EB9200000C000000000000000000000000"),
            Convert.FromHexString("019D2EF8E827E15841A4884C18ABE2F284000003000000000000000000000000"),
            Convert.FromHexString("01C2CA99C9FE7F6F4981279E2A8A535976000003000000000000000000000000")));

        Assert.Equal(
            [new(BootManagerKind.BootManager, new SecurityVersion(12, 0)), new(BootManagerKind.Media, new SecurityVersion(3, 0)), new(BootManagerKind.Wds, new SecurityVersion(3, 0))],
            dbx.SecurityVersions);
        Assert.Equal(0, dbx.HashCount);
    }

    [Fact]
    public void Database_IsRead_WithItsHashesAndVersions()
    {
        var old = TestBoot.Read(new TestBootFile().SecurityVersion(7, 0).SignedBy(TestBoot.Windows2023));
        var recent = TestBoot.Read(new TestBootFile().SecurityVersion(8, 0).SignedBy(TestBoot.Windows2023));
        var db = SignatureDatabase.Read(TestSignatureList.Certificates(TestBoot.Windows2011.Certificate, TestBoot.Windows2023.Certificate));
        var dbx = SignatureDatabase.Read(
        [
            .. TestSignatureList.Certificates(TestBoot.Windows2011.Certificate),
            .. TestSignatureList.Hashes(new byte[32], TestSignatureList.SecurityVersion(BootManager, 8, 0)),
        ]);
        var pc = FirmwareTrust.Of("PC", db, dbx);

        Assert.Equal(1, dbx.HashCount);
        Assert.Equal([new RequiredSecurityVersion(BootManagerKind.BootManager, new SecurityVersion(8, 0))], dbx.SecurityVersions);
        Assert.Equal("SVN 7.0, minimum 8.0", pc.Check(old).Reason);
        Assert.True(pc.Check(recent).Starts);
        Assert.Equal("Windows Production PCA 2011 révoqué", pc.Check(TestBoot.Read(new TestBootFile().SignedBy(TestBoot.Windows2011)) with { SecurityVersion = null }).Reason);

        var byHash = FirmwareTrust.Of("PC", db, SignatureDatabase.Read(TestSignatureList.Hashes(Convert.FromHexString(recent.Hash))));
        Assert.Equal("empreinte révoquée", byHash.Check(recent).Reason);
    }

    [Theory]
    [InlineData("cdboot.efi", "BOOTX64.EFI", BootManagerKind.Media)]
    [InlineData("bootmgr.exe", "cdboot.efi", BootManagerKind.BootManager)]
    [InlineData("wdsmgfw.efi", "a.efi", BootManagerKind.Wds)]
    [InlineData("autre.exe", "wdsmgfw.efi", BootManagerKind.Wds)]
    [InlineData("", "bootx64.efi", BootManagerKind.BootManager)]
    public void Manager_IsKnownByItsOriginalName(string original, string name, BootManagerKind expected)
    {
        var file = TestBoot.Read(original.Length == 0 ? new TestBootFile() : new TestBootFile().OriginalName(original), name);

        Assert.Equal((original, expected), (file.OriginalName, file.Kind));
    }

    [Fact]
    public void Files_RevokedByMicrosoft_StartNowhere()
    {
        // Un shim révoqué en 2020 ; un gestionnaire de démarrage ARM64 et un chargeur x64 révoqués en 2018 et en 2026 sont dans la même liste.
        var shim = TestBoot.Read(new TestBootFile().Vendor(TestBoot.Site.Certificate).SignedBy(TestBoot.Uefi2011), "shimx64.efi");
        var revoked = shim with { Hash = "80B4D96931BF0D02FD91A61E19D14F1DA452E66DB2408CA8604D411F92659F0A" };

        Assert.Equal(676, SignatureDatabase.Published.HashCount);
        Assert.All([ArmManager, RecentLoader], h => Assert.True(SignatureDatabase.Published.Contains(shim with { Hash = h })));
        Assert.Equal(("ooo", "nnn"), (Verdicts(shim), Verdicts(revoked)));
        Assert.Equal("empreinte révoquée", FirmwareTrust.Only2011.Check(revoked).Reason);

        // Un fichier dbx s'ajoute à cette liste, sans la remplacer.
        var both = SignatureDatabase.Published.With(SignatureDatabase.Read(TestSignatureList.Hashes(Convert.FromHexString(shim.Hash))));
        Assert.True(both.Contains(shim) && both.Contains(revoked));
        Assert.False(SignatureDatabase.Published.Contains(shim));
    }

    [Fact]
    public void Database_AcceptsTheFormsOfFilesAndVariables()
    {
        var list = TestSignatureList.Certificates(TestBoot.Site.Certificate);
        byte[] attributes = [0x27, 0, 0, 0, .. list];

        // En-tête de DBXUpdate.bin : date, puis WIN_CERTIFICATE_UEFI_GUID.
        byte[] update =
        [
            .. new byte[16], 32, 0, 0, 0, 0, 2, 0xF1, 0x0E, .. new Guid("4aafd29d-68df-49ee-8aa9-347d375665a7").ToByteArray(), .. new byte[8], .. list,
        ];

        Assert.All(new[] { list, attributes, update }, d => Assert.Equal("Site Contoso", BootAuthorities.Name(Assert.Single(SignatureDatabase.Read(d).Certificates))));
        Assert.Throws<InvalidDataException>(() => SignatureDatabase.Read([1, 2, 3]));
        Assert.Throws<InvalidDataException>(() => SignatureDatabase.Read(list[..^1]));
        Assert.Empty(SignatureDatabase.Read([]).Certificates);
    }

    [Fact]
    public void DamagedFiles_AreNeverAnError()
    {
        var content = new TestBootFile().SecurityVersion(7, 0).Sbat(("shim", 4)).Vendor(TestBoot.Site.Certificate).SignedBy(TestBoot.Windows2011).ToArray();
        var reader = TestBoot.Reader();
        for (var length = 0; length < content.Length; length += 37)
        {
            reader.Read(content[..length], "a.efi");
        }

        var random = new Random(7);
        for (var i = 0; i < 400; i++)
        {
            var changed = content.ToArray();
            for (var n = 0; n < 4; n++)
            {
                changed[random.Next(0x400)] = (byte)random.Next(256);
            }

            reader.Read(changed, "a.efi");
        }

        Assert.Null(reader.Read("texte"u8.ToArray(), "a.efi"));
    }
}
