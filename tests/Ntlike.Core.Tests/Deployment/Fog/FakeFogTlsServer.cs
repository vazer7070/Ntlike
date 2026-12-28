using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>Serveur FOG en HTTPS sur <c>localhost</c>, au certificat signé par sa propre autorité, pour les scripts exécutés par pwsh.</summary>
internal sealed class FakeFogTlsServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly X509Certificate2 _authority;
    private readonly X509Certificate2 _certificate;

    /// <param name="authority">Autorité publiée par le serveur.</param>
    /// <param name="issuer">Autorité qui signe vraiment le certificat, si elle diffère.</param>
    /// <param name="dnsName">Nom écrit dans le certificat.</param>
    public FakeFogTlsServer(X509Certificate2 authority, X509Certificate2? issuer = null, string dnsName = "localhost")
    {
        _authority = authority;
        using var ephemeral = FogCertificatePinningTests.CreateLeaf(dnsName, issuer ?? authority);

        // Windows n'accepte pas une clé éphémère côté serveur : le certificat passe par un PKCS #12.
        _certificate = X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pkcs12), null);
        _listener.Start();
        _ = Task.Run(AcceptAsync);
    }

    public string Url => $"https://localhost:{((IPEndPoint)_listener.LocalEndpoint).Port}/fog";

    /// <summary>Réponse de chaque <c>MÉTHODE route</c> (route après <c>/fog/</c>, sans paramètres) ; 404 si elle manque.</summary>
    public Dictionary<string, string> Routes { get; } = [];

    /// <summary>Réponse selon la requête complète, pour simuler une seconde page ou une écriture confirmée.</summary>
    public Func<string, string?>? Reply { get; set; }

    /// <summary>Requêtes reçues : en-têtes et corps.</summary>
    public List<string> Requests { get; } = [];

    public void Dispose()
    {
        _listener.Dispose();
        _certificate.Dispose();
    }

    private async Task AcceptAsync()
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
                        await ServeAsync(client.GetStream());
                    }
                    catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException)
                    {
                        // Certificat refusé par le client.
                    }
                }
            });
        }
    }

    private async Task ServeAsync(NetworkStream stream)
    {
        await using var tls = new SslStream(stream);
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            // L'autorité n'est pas envoyée : le client doit la connaître.
            ServerCertificateContext = SslStreamCertificateContext.Create(_certificate, null, offline: true),
        });
        var request = string.Empty;
        var buffer = new byte[8192];
        while (!IsComplete(request))
        {
            var count = await tls.ReadAsync(buffer);
            if (count == 0)
            {
                return;
            }

            request += Encoding.Latin1.GetString(buffer, 0, count);
        }

        lock (Requests)
        {
            Requests.Add(request);
        }

        var line = request.Split(' ', 3);
        var call = line[0] + " " + line[1].Split('?')[0]["/fog/".Length..];
        var json = Reply?.Invoke(line[0] + " " + line[1]) ?? Routes.GetValueOrDefault(call);
        var body = call == "GET management/other/ca.cert.der" ? _authority.RawData : json is null ? null : Encoding.UTF8.GetBytes(json);
        var status = body is null ? "404 Not Found" : "200 OK";
        body ??= """{"title":"Introuvable","code":"route.not_found","detail":"rien ici"}"""u8.ToArray();
        await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
        await tls.WriteAsync(body);
        await tls.ShutdownAsync();
    }

    private static bool IsComplete(string request)
    {
        var end = request.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (end < 0)
        {
            return false;
        }

        var length = request[..end].Split("\r\n").Where(h => h.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)).Select(h => int.Parse(h[15..], null)).FirstOrDefault();
        return request.Length >= end + 4 + length;
    }
}
