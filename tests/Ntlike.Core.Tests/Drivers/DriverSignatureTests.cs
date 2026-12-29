using System.Text;
using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Signing;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Tests.Drivers;

public class DriverSignatureTests
{
    private static readonly byte[] Inf = Encoding.UTF8.GetBytes(InfParserTests.ContosoNet);

    /// <summary>Catalogue de Microsoft livré avec le paquet NuGet Microsoft.NETCore.App.Host (licence MIT).</summary>
    private static byte[] RealCatalog() => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "dotnet-apphost.cat"));

    private static DriverSignature Read(byte[]? catalog, byte[]? inf = null)
    {
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\net\contoso.inf", inf ?? Inf);
        if (catalog is not null)
        {
            inputs.AddBytes(@"D:\net\contoso.cat", catalog);
        }

        return new DriverSignatureReader(inputs).Read(DriverScanner.ReadInf(inputs, @"D:\net\contoso.inf"));
    }

    [Fact]
    public void RealCatalogOfMicrosoft_IsIntact()
    {
        var catalog = DriverCatalog.Read(RealCatalog());

        Assert.NotNull(catalog);
        Assert.Null(catalog.Problem);
        Assert.True(catalog.Count > 0);
        Assert.Contains("O=Microsoft Corporation", catalog.Signer!.Subject, StringComparison.Ordinal);
        Assert.False(catalog.Contains(Inf));
    }

    [Fact]
    public void RealCatalog_ChangedByOneByte_IsNoLongerValid()
    {
        var bytes = RealCatalog();
        var catalog = DriverCatalog.Read(bytes)!;
        var index = bytes.AsSpan().IndexOf(catalog.Signer!.RawData);

        // Un octet d'une empreinte du début : la liste, avant les certificats.
        var changed = Enumerable.Range(150, index - 200).Select(i =>
        {
            var copy = bytes.ToArray();
            copy[i] ^= 0x01;
            return DriverCatalog.Read(copy);
        }).ToList();

        Assert.All(changed, c => Assert.True(c is null || c.Problem is not null));
        Assert.Contains(changed, c => c?.Problem == "contenu modifié après la signature");
    }

    [Theory]
    [InlineData(TestCatalog.Whql, DriverSignatureKind.Microsoft)]
    [InlineData(TestCatalog.Attestation, DriverSignatureKind.Attestation)]
    [InlineData(null, DriverSignatureKind.Vendor)]
    public void Kind_ComesFromTheUsagesOfTheSigner(string? usage, DriverSignatureKind kind)
    {
        using var certificate = TestCatalog.Certificate("Contoso", usage is null ? [] : [usage]);

        var signature = Read(TestCatalog.Build(certificate, [Inf]));

        Assert.Equal("Contoso", signature.Signer);
        if (OperatingSystem.IsWindows())
        {
            // Le certificat d'essai n'a pas d'autorité connue de Windows : les usages de Microsoft n'y prouvent rien.
            Assert.False(signature.IsTrusted);
            Assert.Equal(usage is null ? DriverSignatureKind.Vendor : DriverSignatureKind.Broken, signature.Kind);
        }
        else
        {
            Assert.Null(signature.IsTrusted);
            Assert.Equal(kind, signature.Kind);
        }
    }

    [Fact]
    public void HashesWrittenAsText_AreRead()
    {
        using var certificate = TestCatalog.Certificate("Contoso");

        Assert.Equal(DriverSignatureKind.Vendor, Read(TestCatalog.Build(certificate, [Inf], asText: true)).Kind);
    }

    [Fact]
    public void ChangedInf_IsBroken()
    {
        using var certificate = TestCatalog.Certificate("Contoso");

        var signature = Read(TestCatalog.Build(certificate, [Inf]), [.. Inf, (byte)'\n']);

        Assert.Equal(DriverSignatureKind.Broken, signature.Kind);
        Assert.Contains("contoso.cat", signature.Reason, StringComparison.Ordinal);
        Assert.False(signature.IsValid);
    }

    [Fact]
    public void MissingCatalogOrSignature_IsNone()
    {
        Assert.Equal((DriverSignatureKind.None, "contoso.cat absent"), (Read(null).Kind, Read(null).Reason));
        Assert.Equal(DriverSignatureKind.None, Read(TestCatalog.Build(null, [Inf])).Kind);
    }

    [Fact]
    public void UnreadableCatalogOrMissingCertificate_IsBroken()
    {
        using var certificate = TestCatalog.Certificate("Contoso");

        Assert.Equal(DriverSignatureKind.Broken, Read([1, 2, 3]).Kind);
        Assert.Equal(DriverSignatureKind.Broken, Read(TestCatalog.Build(certificate, [Inf], hasCertificate: false)).Kind);
    }

    [Fact]
    public void InfWithoutCatalog_IsNone()
    {
        var inf = Encoding.UTF8.GetBytes(InfParserTests.LegacyInf(catalog: string.Empty));

        var signature = Read(null, inf);

        Assert.Equal(DriverSignatureKind.None, signature.Kind);
        Assert.NotNull(signature.SecureBootEffect);
    }
}
