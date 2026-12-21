using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Security;
using Ntlike.Platform.Windows;

namespace Ntlike.Core.Tests.Platform;

public class DpapiSecretProtectorTests
{
    private static readonly string[] Samples =
    [
        string.Empty,
        "P@ssw0rd!",
        "Mot de passe « été » à l'œuvre ✓",
        "Clé 🔐 𝄞 \"guillemets\" 'apostrophes' $(Get-Date) %PATH%",
        new string('x', 10_000),
    ];

    [Fact]
    public void Identity_IsTheUserScope()
    {
        var protector = new DpapiSecretProtector();

        Assert.Equal("dpapi-user", DpapiSecretProtector.UserScopeId);
        Assert.Equal(DpapiSecretProtector.UserScopeId, protector.Id);
        Assert.Equal(OperatingSystem.IsWindows(), protector.IsAvailable);
    }

    [NonWindowsFact]
    public void OutsideWindows_ProtectionIsNotSupported()
    {
        var protector = new DpapiSecretProtector();

        Assert.Throws<PlatformNotSupportedException>(() => protector.Protect("secret"));
        Assert.Throws<PlatformNotSupportedException>(() => protector.Unprotect("AAAA"));
        Assert.Throws<PlatformNotSupportedException>(() => protector.CreateSecret("secret"));
    }

    [NonWindowsFact]
    public void OutsideWindows_ResolverReportsAnUnavailableProtector()
    {
        var resolver = new SecretResolver([new DpapiSecretProtector()]);
        var secret = SecretValue.FromProtected(DpapiSecretProtector.UserScopeId, "AAAA");

        var error = Assert.Throws<SecretResolutionException>(() => resolver.Resolve(secret, "Mot de passe administrateur"));

        Assert.Contains("dpapi-user", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ArgumentsAreRequired()
    {
        var protector = new DpapiSecretProtector();

        Assert.Throws<ArgumentNullException>(() => protector.Protect(null!));
        Assert.Throws<ArgumentNullException>(() => protector.Unprotect(null!));
    }

    [Theory]
    [InlineData("pas du base64 !")]
    [InlineData("QUJD=")]
    [InlineData("")]
    [InlineData("   ")]
    public void DecodePayload_RejectsUnusablePayloads(string payload)
    {
        var error = Assert.Throws<CryptographicException>(() => DpapiSecretProtector.DecodePayload(payload));

        Assert.Contains("charge utile", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DecodePayload_ToleratesSurroundingWhitespace()
    {
        Assert.Equal("ABC"u8.ToArray(), DpapiSecretProtector.DecodePayload("  QUJD\r\n"));
    }

    [WindowsFact]
    public void RoundTrip_RestoresTheText()
    {
        var protector = new DpapiSecretProtector();

        foreach (var sample in Samples)
        {
            var payload = protector.Protect(sample);

            Assert.Equal(sample, protector.Unprotect(payload));
        }
    }

    [WindowsFact]
    public void Payload_IsBase64WithoutThePlainText()
    {
        var protector = new DpapiSecretProtector();

        var first = protector.Protect("NTLikeSecretValue42");
        var second = protector.Protect("NTLikeSecretValue42");

        Assert.NotEmpty(Convert.FromBase64String(first));
        Assert.DoesNotContain("NTLikeSecretValue42", first, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "NTLikeSecretValue42",
            Encoding.UTF8.GetString(Convert.FromBase64String(first)),
            StringComparison.Ordinal);
        Assert.NotEqual(first, second);
    }

    [WindowsFact]
    public void TamperedPayload_IsRejected()
    {
        var protector = new DpapiSecretProtector();
        var bytes = Convert.FromBase64String(protector.Protect("secret"));
        bytes[^1] ^= 0x5A;

        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(Convert.ToBase64String(bytes)));
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void PayloadWithoutNtlikeEntropy_IsRejected()
    {
        var foreign = Convert.ToBase64String(
            ProtectedData.Protect("secret"u8.ToArray(), optionalEntropy: null, DataProtectionScope.CurrentUser));

        Assert.ThrowsAny<CryptographicException>(() => new DpapiSecretProtector().Unprotect(foreign));
    }

    [WindowsFact]
    public void CreateSecret_IsResolvedByTheStandardResolver()
    {
        var protector = new DpapiSecretProtector();
        var secret = protector.CreateSecret("Azerty123!");

        Assert.Equal(SecretStorage.Protected, secret.Storage);
        Assert.Equal(DpapiSecretProtector.UserScopeId, secret.Protector);
        Assert.Equal("(chiffré : dpapi-user)", secret.ToString());
        Assert.Equal("Azerty123!", new SecretResolver([protector]).Resolve(secret, "Mot de passe administrateur"));
    }
}
