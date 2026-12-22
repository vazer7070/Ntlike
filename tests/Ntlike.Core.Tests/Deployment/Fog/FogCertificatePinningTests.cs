using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ntlike.Core.Deployment.Fog;

namespace Ntlike.Core.Tests.Deployment.Fog;

public sealed class FogCertificatePinningTests : IDisposable
{
    private readonly X509Certificate2 _ca;
    private readonly X509Certificate2 _otherCa;
    private readonly X509Certificate2 _leaf;
    private readonly X509Certificate2 _foreignLeaf;
    private readonly X509Certificate2 _selfSignedServer;

    public FogCertificatePinningTests()
    {
        _ca = CreateCa("CN=FOG Server CA");
        _otherCa = CreateCa("CN=Autre CA");
        _leaf = CreateLeaf("fog.example.test", _ca);
        _foreignLeaf = CreateLeaf("fog.example.test", _otherCa);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=fog.example.test", key, HashAlgorithmName.SHA256);
        _selfSignedServer = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    public void Dispose()
    {
        _ca.Dispose();
        _otherCa.Dispose();
        _leaf.Dispose();
        _foreignLeaf.Dispose();
        _selfSignedServer.Dispose();
    }

    [Theory]
    [InlineData("AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89")]
    [InlineData("sha256:abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789")]
    [InlineData("ABCDEF01 23456789-ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789")]
    public void Fingerprint_IsNormalizedToLowercaseHex(string input)
    {
        Assert.True(FogCertificatePinning.TryNormalizeFingerprint(input, out var normalized));
        Assert.Equal("abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789", normalized);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abcdef")]
    [InlineData("zz:cd:ef:01:23:45:67:89:ab:cd:ef:01:23:45:67:89:ab:cd:ef:01:23:45:67:89:ab:cd:ef:01:23:45:67:89")]
    [InlineData("da39a3ee5e6b4b0d3255bfef95601890afd80709")]
    public void Fingerprint_InvalidValues_AreRejected(string? input)
    {
        Assert.False(FogCertificatePinning.TryNormalizeFingerprint(input, out _));
        Assert.False(FogCertificatePinning.FingerprintsEqual(input, input));
    }

    [Fact]
    public void ComputeFingerprint_IsSha256OfDer_AndComparisonIgnoresFormatting()
    {
        var expected = Convert.ToHexStringLower(SHA256.HashData(_ca.RawData));

        Assert.Equal(expected, FogCertificatePinning.ComputeFingerprint(_ca));
        Assert.Equal(expected, FogCertificatePinning.ComputeFingerprint(_ca.RawData));
        var colonUpper = string.Join(':', Enumerable.Range(0, 32).Select(i => expected.Substring(i * 2, 2).ToUpperInvariant()));
        Assert.True(FogCertificatePinning.FingerprintsEqual(expected, colonUpper));
        Assert.True(FogCertificatePinning.MatchesFingerprint(_ca, colonUpper));
        Assert.False(FogCertificatePinning.MatchesFingerprint(_otherCa, colonUpper));
    }

    [Fact]
    public void Validate_AcceptsLeafChainingToPinnedRootPresentedByServer()
    {
        var pin = FogCertificatePinning.ComputeFingerprint(_ca);

        Assert.True(FogCertificatePinning.Validate(_leaf, [_ca], SslPolicyErrors.RemoteCertificateChainErrors, pin));
    }

    [Fact]
    public void Validate_AcceptsLeafWithKnownPinnedRoot_WhenServerPresentsOnlyLeaf()
    {
        var pin = FogCertificatePinning.ComputeFingerprint(_ca);

        Assert.True(FogCertificatePinning.Validate(_leaf, [], SslPolicyErrors.RemoteCertificateChainErrors, pin, _ca));
        Assert.False(FogCertificatePinning.Validate(_leaf, [], SslPolicyErrors.RemoteCertificateChainErrors, pin));
    }

    [Fact]
    public void Validate_RejectsOtherRootOrForgedChain()
    {
        var pin = FogCertificatePinning.ComputeFingerprint(_ca);

        // Le serveur présente la racine épinglée, mais le certificat est signé par une autre autorité.
        Assert.False(FogCertificatePinning.Validate(_foreignLeaf, [_ca, _otherCa], SslPolicyErrors.RemoteCertificateChainErrors, pin));
        Assert.False(FogCertificatePinning.Validate(_foreignLeaf, [], SslPolicyErrors.None, pin, _ca));
        // Racine fournie qui ne correspond pas à l'empreinte.
        Assert.False(FogCertificatePinning.Validate(_leaf, [], SslPolicyErrors.None, pin, _otherCa));
        Assert.False(FogCertificatePinning.Validate(_leaf, [_otherCa], SslPolicyErrors.RemoteCertificateChainErrors, FogCertificatePinning.ComputeFingerprint(_otherCa)));
    }

    [Theory]
    [InlineData(SslPolicyErrors.RemoteCertificateNameMismatch)]
    [InlineData(SslPolicyErrors.RemoteCertificateNotAvailable)]
    public void Validate_RejectsNameMismatchOrMissingCertificate_EvenWhenPinned(SslPolicyErrors errors)
    {
        var pin = FogCertificatePinning.ComputeFingerprint(_ca);

        Assert.False(FogCertificatePinning.Validate(_leaf, [_ca], errors | SslPolicyErrors.RemoteCertificateChainErrors, pin));
        Assert.False(FogCertificatePinning.Validate(null, [_ca], SslPolicyErrors.None, pin));
    }

    [Fact]
    public void Validate_AcceptsPinnedSelfSignedServerCertificate()
    {
        var pin = FogCertificatePinning.ComputeFingerprint(_selfSignedServer);

        Assert.True(FogCertificatePinning.Validate(_selfSignedServer, [], SslPolicyErrors.RemoteCertificateChainErrors, pin));
        Assert.False(FogCertificatePinning.Validate(_selfSignedServer, [], SslPolicyErrors.RemoteCertificateChainErrors, FogCertificatePinning.ComputeFingerprint(_ca)));
    }

    [Fact]
    public void CreateCallback_UsesPinnedRoot()
    {
        var callback = FogCertificatePinning.CreateCallback(FogCertificatePinning.ComputeFingerprint(_ca).ToUpperInvariant(), _ca);

        Assert.True(callback(this, _leaf, null, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(callback(this, _foreignLeaf, null, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(callback(this, null, null, SslPolicyErrors.RemoteCertificateNotAvailable));
        Assert.Throws<FormatException>(() => FogCertificatePinning.CreateCallback("pas une empreinte"));
    }

    /// <summary>Windows ne contrôle pas le nom quand la chaîne est incomplète : NTLike le fait à sa place.</summary>
    [Theory]
    [InlineData("fog.example.test", SslPolicyErrors.RemoteCertificateChainErrors, false)]
    [InlineData("FOG.example.test", SslPolicyErrors.RemoteCertificateChainErrors, false)]
    [InlineData("localhost", SslPolicyErrors.RemoteCertificateChainErrors, true)]
    [InlineData("192.0.2.10", SslPolicyErrors.RemoteCertificateChainErrors, true)]
    [InlineData("nom interdit", SslPolicyErrors.RemoteCertificateChainErrors, true)]
    [InlineData("localhost", SslPolicyErrors.None, false)]
    public void MissingNameCheck_IsDone(string host, SslPolicyErrors errors, bool mismatch)
    {
        var completed = FogCertificatePinning.CompleteNameCheck(_leaf, host, errors);

        Assert.Equal(mismatch ? errors | SslPolicyErrors.RemoteCertificateNameMismatch : errors, completed);
        Assert.Equal(!mismatch, FogCertificatePinning.Validate(_leaf, [], completed, FogCertificatePinning.ComputeFingerprint(_ca), _ca));
    }

    [Fact]
    public void LoadCertificate_ReadsDerAndPem()
    {
        var pem = PemEncoding.WriteString("CERTIFICATE", _ca.RawData);

        using var der = FogCertificatePinning.LoadCertificate(_ca.RawData);
        using var fromPem = FogCertificatePinning.LoadCertificate(System.Text.Encoding.ASCII.GetBytes(pem));

        Assert.Equal(_ca.Thumbprint, der.Thumbprint);
        Assert.Equal(_ca.Thumbprint, fromPem.Thumbprint);
    }

    [Fact]
    public async Task DownloadPinnedCa_AcceptsMatchingCertificate_AndRejectsOthers()
    {
        var server = new FakeFogServer();
        server.On(HttpMethod.Get, "/fog/management/other/ca.cert.der", _ => new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(_ca.RawData) });
        var address = FogServerAddress.Parse(FakeFogServer.ServerUrl);

        using var root = await FogApiClient.DownloadPinnedCaAsync(address, FogCertificatePinning.ComputeFingerprint(_ca), server);
        var error = await Assert.ThrowsAsync<FogCertificateException>(() => FogApiClient.DownloadPinnedCaAsync(address, FogCertificatePinning.ComputeFingerprint(_otherCa), server));

        Assert.Equal(_ca.Thumbprint, root.Thumbprint);
        Assert.Contains("n'a pas l'empreinte attendue", error.Message, StringComparison.Ordinal);
        Assert.Equal("https://fog.example.test/fog/management/other/ca.cert.der", server.Requests[0].Uri.ToString());
        Assert.Null(server.Requests[0].Header("Authorization"));
    }

    [Fact]
    public void Options_WithCertificateOnly_PinItsFingerprint()
    {
        var options = new FogApiClientOptions { Server = FogServerAddress.Parse(FakeFogServer.ServerUrl), PinnedCaCertificate = _ca };

        Assert.Equal(FogCertificatePinning.ComputeFingerprint(_ca), options.EffectivePinnedFingerprint);
        using var handler = FogApiClient.CreateHandler(options);
        Assert.NotNull(handler.SslOptions.RemoteCertificateValidationCallback);
        Assert.False(handler.AllowAutoRedirect);
    }

    [Fact]
    public void FromPreset_LoadsCaFile_AndChecksFingerprint()
    {
        var directory = Directory.CreateTempSubdirectory("ntlike-fog-ca-");
        try
        {
            var path = Path.Combine(directory.FullName, "ca.cert.der");
            File.WriteAllBytes(path, _ca.RawData);
            var preset = new Ntlike.Core.Presets.FogOptions { ServerUrl = FakeFogServer.ServerUrl, CaCertificatePath = path };

            var options = FogApiClientOptions.FromPreset(preset);
            Assert.Equal(_ca.Thumbprint, options.PinnedCaCertificate?.Thumbprint);

            preset.CaFingerprint = FogCertificatePinning.ComputeFingerprint(_otherCa);
            Assert.Throws<FogCertificateException>(() => FogApiClientOptions.FromPreset(preset));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static X509Certificate2 CreateCa(string subject)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
    }

    internal static X509Certificate2 CreateLeaf(string dnsName, X509Certificate2 issuer)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=" + dnsName, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(dnsName);
        request.CertificateExtensions.Add(san.Build());
        var serial = RandomNumberGenerator.GetBytes(8);
        using var certificate = request.Create(issuer, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddYears(1), serial);
        return certificate.CopyWithPrivateKey(key);
    }
}
