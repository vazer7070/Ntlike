using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Tests.Deployment.Fog;

public class FogIdentifiersTests
{
    [Theory]
    [InlineData("fog.local", "https://fog.local/fog", "https://fog.local/fog/api/v1/")]
    [InlineData("http://10.0.0.5/fog", "http://10.0.0.5/fog", "http://10.0.0.5/fog/api/v1/")]
    [InlineData("http://10.0.0.5/fog/", "http://10.0.0.5/fog", "http://10.0.0.5/fog/api/v1/")]
    [InlineData("https://fog.local/fog/management/index.php?node=home", "https://fog.local/fog", "https://fog.local/fog/api/v1/")]
    [InlineData("https://fog.local/fog/api/v1/host/3", "https://fog.local/fog", "https://fog.local/fog/api/v1/")]
    [InlineData("https://fog.local/fog/index.php", "https://fog.local/fog", "https://fog.local/fog/api/v1/")]
    [InlineData("https://fog.local", "https://fog.local/fog", "https://fog.local/fog/api/v1/")]
    [InlineData("https://fog.local:8443/deploiement", "https://fog.local:8443/deploiement", "https://fog.local:8443/deploiement/api/v1/")]
    [InlineData("  HTTPS://FOG.LOCAL/fog  ", "https://fog.local/fog", "https://fog.local/fog/api/v1/")]
    public void ServerAddress_IsNormalizedToWebRootAndApiV1(string input, string webRoot, string apiBase)
    {
        var address = FogServerAddress.Parse(input);

        Assert.Equal(webRoot, address.ServerUrl);
        Assert.Equal(apiBase, address.ApiBaseUri.ToString());
        Assert.Equal(new Uri(apiBase), FogServerAddress.NormalizeApiBase(input));
        Assert.Equal(apiBase + "host", address.Api("/host").ToString());
        Assert.Equal(webRoot + "/management/other/ca.cert.der", address.CaCertificateDerUri.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ftp://fog.local/fog")]
    [InlineData("https://")]
    [InlineData("https://fog local/fog")]
    public void ServerAddress_InvalidUrls_AreRejected(string? input)
    {
        Assert.False(FogServerAddress.TryParse(input, out _));
        if (input is not null)
        {
            Assert.Throws<FormatException>(() => FogServerAddress.Parse(input));
        }
    }

    [Fact]
    public void ServerAddress_HostOverride_ReplacesAuthority()
    {
        var address = FogServerAddress.Parse("https://fog-server/fog", hostOverride: "10.1.2.3");

        Assert.Equal("https://10.1.2.3/fog", address.ServerUrl);
        Assert.Equal("10.1.2.3", address.Authority);
        Assert.True(address.IsHttps);
        Assert.Equal("/fog", address.WebRootPath);
    }

    [Theory]
    [InlineData("00:1A:2B:3C:4D:5E")]
    [InlineData("00-1a-2b-3c-4d-5e")]
    [InlineData("001a.2b3c.4d5e")]
    [InlineData("001A2B3C4D5E")]
    [InlineData(" 00:1a:2b:3c:4d:5e ")]
    public void MacAddress_IsNormalizedToLowercaseColons(string input)
    {
        Assert.True(FogMacAddress.TryNormalize(input, out var mac));
        Assert.Equal("00:1a:2b:3c:4d:5e", mac);
        Assert.Equal("00:1a:2b:3c:4d:5e", FogMacAddress.Normalize(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("00:1a:2b:3c:4d")]
    [InlineData("00:1a:2b-3c:4d:5e")]
    [InlineData("00:1a:2b:3c:4d:5g")]
    [InlineData("001a2b3c4d5e6f")]
    public void MacAddress_InvalidValues_AreRejected(string? input)
    {
        Assert.False(FogMacAddress.TryNormalize(input, out _));
    }

    [Theory]
    [InlineData("PC01", true)]
    [InlineData("SALLE-B_12.lab", true)]
    [InlineData("A23456789012345", true)]
    [InlineData("A234567890123456", false)]
    [InlineData("PC 01", false)]
    [InlineData("Poste-É1", false)]
    [InlineData("", false)]
    [InlineData("pc/01", false)]
    public void HostName_FollowsFogRule(string name, bool valid)
    {
        Assert.Equal(valid, FogHostNames.IsValid(name));
        Assert.Equal(valid, FogHostNames.Validate(name) is null);
    }

    [Fact]
    public void HostName_TooLong_HasSpecificMessage()
    {
        Assert.Contains("15 caractères", FogHostNames.Validate("NOM-BEAUCOUP-TROP-LONG"), StringComparison.Ordinal);
    }

    [Fact]
    public void Credentials_AutoMode_PrefersOAuth_ThenLegacy_ThenBearer()
    {
        var oauth = FogCredentials.FromPreset(new FogOptions
        {
            ApiToken = SecretValue.FromPlain("fog_abc"),
            OAuthClientId = " ntlike ",
            OAuthClientSecret = SecretValue.FromPlain("x"),
            OAuthScope = "host.read",
        });
        var legacy = FogCredentials.FromPreset(new FogOptions { ApiToken = SecretValue.FromPlain("Z2xvYmFs"), UserToken = SecretValue.FromPlain("dXNlcg==") });
        var bearerDespiteUserToken = FogCredentials.FromPreset(new FogOptions { ApiToken = SecretValue.FromPlain("fog_abc"), UserToken = SecretValue.FromPlain("dXNlcg==") });
        var bearer = FogCredentials.FromPreset(new FogOptions { ApiToken = SecretValue.FromEnvironment("FOG_TOKEN") });

        var client = Assert.IsType<FogOAuthClientCredentials>(oauth);
        Assert.Equal("ntlike", client.ClientId);
        Assert.Equal("host.read", client.Scope);
        Assert.IsType<FogLegacyTokenCredentials>(legacy);
        Assert.IsType<FogBearerTokenCredentials>(bearerDespiteUserToken);
        Assert.IsType<FogBearerTokenCredentials>(bearer);
        Assert.Null(FogCredentials.FromPreset(new FogOptions()));
    }

    [Theory]
    [InlineData(FogAuthMode.BearerToken)]
    [InlineData(FogAuthMode.OAuthClientCredentials)]
    [InlineData(FogAuthMode.LegacyTokens)]
    public void Credentials_ExplicitModeWithoutValues_Throws(FogAuthMode mode)
    {
        var error = Assert.Throws<InvalidOperationException>(() => FogCredentials.FromPreset(new FogOptions { AuthMode = mode, UserToken = SecretValue.FromPlain("u") }));
        Assert.Contains("demandée", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Credentials_ToString_NeverRevealsSecrets()
    {
        var credentials = new FogCredentials[]
        {
            new FogBearerTokenCredentials { Token = SecretValue.FromPlain("fog_tres_secret") },
            new FogOAuthClientCredentials { ClientId = "id", ClientSecret = SecretValue.FromPlain("tres_secret") },
            new FogLegacyTokenCredentials { ApiToken = SecretValue.FromPlain("tres_secret"), UserToken = SecretValue.FromPlain("tres_secret") },
        };

        Assert.All(credentials, c => Assert.DoesNotContain("tres_secret", c.ToString(), StringComparison.Ordinal));
        var options = new FogApiClientOptions { Server = FogServerAddress.Parse("https://fog.local/fog"), Credentials = credentials[0] };
        Assert.DoesNotContain("tres_secret", options.ToString(), StringComparison.Ordinal);
    }
}
