using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Ntlike.Core.Deployment.Fog;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>Échecs de connexion réels (sockets locaux) : le message français dit quoi vérifier.</summary>
public sealed class FogConnectionExceptionTests : IDisposable
{
    private readonly X509Certificate2 _ca = FogCertificatePinningTests.CreateCa("CN=FOG Server CA");
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    private int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public void Dispose()
    {
        _listener.Dispose();
        _ca.Dispose();
    }

    [Fact]
    public async Task UnknownAuthority_ExplainsHowToPinTheFogAuthority()
    {
        StartTls("localhost");

        var error = await FailureAsync($"https://localhost:{Port}/fog");

        Assert.True(error.IsCertificateError);
        Assert.Contains("empreinte de l'autorité", error.Message, StringComparison.Ordinal);
        Assert.Contains("FOG Configuration > Certificates", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SSL", error.Message, StringComparison.Ordinal);
        Assert.IsType<HttpRequestException>(error.InnerException);
    }

    [Fact]
    public async Task OtherAuthorityThanThePinnedOne_IsRefused()
    {
        using var expected = FogCertificatePinningTests.CreateCa("CN=Autre CA");
        StartTls("localhost");

        var error = await FailureAsync($"https://localhost:{Port}/fog", o => o with { PinnedCaCertificate = expected });

        Assert.True(error.IsCertificateError);
        Assert.Contains("ne dépend pas de l'autorité épinglée", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CertificateOfAnotherName_IsNamedAsTheCause(bool pinned)
    {
        StartTls("fog.example.test");

        var error = await FailureAsync($"https://localhost:{Port}/fog", o => pinned ? o with { PinnedCaCertificate = _ca } : o);

        Assert.True(error.IsCertificateError);
        Assert.Contains("n'est pas établi pour « localhost »", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PlainServerOnAnHttpsAddress_IsNotReportedAsACertificateProblem()
    {
        Start(async stream => await stream.WriteAsync("HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\n\r\n"u8.ToArray()));

        var error = await FailureAsync($"https://localhost:{Port}/fog");

        Assert.False(error.IsCertificateError);
        Assert.Contains($"localhost:{Port}", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClosedPort_IsReportedAsRefused()
    {
        _listener.Start();
        var port = Port;
        _listener.Stop();

        var error = await FailureAsync($"https://127.0.0.1:{port}/fog");

        Assert.Equal(HttpRequestError.ConnectionError, error.HttpRequestError);
        Assert.StartsWith($"127.0.0.1:{port} refuse la connexion", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SilentServer_IsReportedAfterTheTimeout_ButACancellationStaysACancellation()
    {
        Start(async _ => await Task.Delay(TimeSpan.FromSeconds(20)));
        var options = Options($"http://127.0.0.1:{Port}/fog") with { RequestTimeout = TimeSpan.FromSeconds(1) };
        using var client = new FogApiClient(options);

        var error = await Assert.ThrowsAsync<FogConnectionException>(() => client.GetSystemInfoAsync());

        Assert.Contains("n'a pas répondu en 1 s", error.Message, StringComparison.Ordinal);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetSystemInfoAsync(cancellation.Token));
    }

    [Theory]
    [InlineData(HttpRequestError.NameResolutionError, "est introuvable")]
    [InlineData(HttpRequestError.ResponseEnded, "n'a pas répondu comme un serveur web")]
    [InlineData(HttpRequestError.Unknown, "Connexion à fog.example.test:443 impossible : cause d'origine")]
    public void OtherFailures_AreExplained(HttpRequestError kind, string expected)
    {
        Assert.True(FogServerAddress.TryParse("fog.example.test", out var server));

        var error = FogConnectionException.FromRequest(server, new HttpRequestException(kind, "enveloppe", new IOException("cause d'origine")));

        Assert.Equal(kind, error.HttpRequestError);
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.Same(error, FogConnectionException.FromRequest(server, error));
    }

    [Fact]
    public async Task PublishedAuthority_IsReadWithoutTrustingTheServer()
    {
        var requests = new List<string>();
        StartTls("autre.example.test", request =>
        {
            requests.Add(request);
            return (200, _ca.RawData);
        });
        Assert.True(FogServerAddress.TryParse($"https://localhost:{Port}/fog", out var server));

        var authority = await FogApiClient.ReadPublishedAuthorityAsync(server);

        Assert.Equal(FogCertificatePinning.ComputeFingerprint(_ca), authority.Fingerprint);
        Assert.Equal("FOG Server CA", authority.Name);
        Assert.Equal(_ca.NotAfter.ToUniversalTime(), authority.ExpiresAt);
        var request = Assert.Single(requests);
        Assert.StartsWith("GET /fog/management/other/ca.cert.der ", request, StringComparison.Ordinal);
        Assert.DoesNotContain("Authorization", request, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(404, "réponse 404")]
    [InlineData(200, "n'est pas un certificat valide")]
    public async Task PublishedAuthority_MissingOrUnreadable_IsExplained(int status, string expected)
    {
        StartTls("localhost", _ => (status, "<html></html>"u8.ToArray()));
        Assert.True(FogServerAddress.TryParse($"https://localhost:{Port}/fog", out var server));

        var error = await Assert.ThrowsAsync<FogCertificateException>(() => FogApiClient.ReadPublishedAuthorityAsync(server));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    private static FogApiClientOptions Options(string url)
    {
        Assert.True(FogServerAddress.TryParse(url, out var server));
        return new FogApiClientOptions { Server = server, RequestTimeout = TimeSpan.FromSeconds(15) };
    }

    private static async Task<FogConnectionException> FailureAsync(string url, Func<FogApiClientOptions, FogApiClientOptions>? change = null)
    {
        var options = Options(url);
        using var client = new FogApiClient(change?.Invoke(options) ?? options);
        return await Assert.ThrowsAsync<FogConnectionException>(() => client.GetSystemInfoAsync());
    }

    private void Start(Func<Stream, Task> serve)
    {
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync();
                }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        try
                        {
                            await serve(client.GetStream());
                        }
                        catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException)
                        {
                            // Le client a refusé le certificat ou fermé la connexion.
                        }
                    }
                });
            }
        });
    }

    private void StartTls(string dnsName, Func<string, (int Status, byte[] Body)>? respond = null)
    {
        using var ephemeral = FogCertificatePinningTests.CreateLeaf(dnsName, _ca);

        // Windows n'accepte pas une clé éphémère côté serveur : le certificat passe par un PKCS #12.
        var certificate = X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pkcs12), null);
        Start(async stream =>
        {
            await using var tls = new SslStream(stream);
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificateContext = SslStreamCertificateContext.Create(certificate, new X509Certificate2Collection(_ca), offline: true),
            });
            var request = new StringBuilder();
            var buffer = new byte[4096];
            while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var count = await tls.ReadAsync(buffer);
                if (count == 0)
                {
                    return;
                }

                request.Append(Encoding.ASCII.GetString(buffer, 0, count));
            }

            var (status, body) = respond?.Invoke(request.ToString()) ?? (200, "{}"u8.ToArray());
            await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
            await tls.WriteAsync(body);
        });
    }
}
