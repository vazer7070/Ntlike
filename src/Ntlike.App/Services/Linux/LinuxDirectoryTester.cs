using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ntlike.App.Services.Unattend;
using Ntlike.Core.Linux.Domain;

namespace Ntlike.App.Services.Linux;

/// <summary>Lecture d'une page <c>http://</c> d'un serveur du réseau.</summary>
public interface IServerPageReader
{
    /// <summary>Contenu, ou null si le serveur ne la donne pas.</summary>
    Task<byte[]?> ReadAsync(Uri address, CancellationToken cancellationToken = default);
}

/// <summary>Lit sans mandataire ni redirection : le serveur est sur le réseau du poste.</summary>
public sealed class ServerPageReader : IServerPageReader, IDisposable
{
    private readonly HttpClient _client = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(8),
        MaxResponseContentBufferSize = 1 << 20,
    };

    public async Task<byte[]?> ReadAsync(Uri address, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _client.GetAsync(address, cancellationToken).ConfigureAwait(false);
            return response.StatusCode == HttpStatusCode.OK ? await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }

    public void Dispose() => _client.Dispose();
}

/// <summary>Essaie l'annuaire d'une image Linux depuis cet ordinateur : Active Directory, FreeIPA ou LDAP.</summary>
public sealed class LinuxDirectoryTester(DomainControllerTester controllers, ISrvLookup dns, ITcpProbe tcp, ILdapProbe ldap, IServerPageReader pages)
{
    private const int MaxServers = 4;
    private const int KerberosPort = 88;

    /// <param name="options">Choix du preset.</param>
    /// <param name="password">Mot de passe du compte de lecture LDAP.</param>
    /// <param name="authority">Contenu du certificat de l'autorité ; null = aucun.</param>
    public Task<TestOutcome> TestAsync(LinuxDomainOptions options, string? password, byte[]? authority, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Directory switch
        {
            LinuxDirectory.FreeIpa => TestFreeIpaAsync(options, cancellationToken),
            LinuxDirectory.Ldap => TestLdapAsync(options, password, authority, cancellationToken),
            _ => controllers.TestAsync(options.Domain, cancellationToken),
        };
    }

    /// <summary>Un serveur annoncé par le DNS, ou celui du preset, répond et donne le certificat de FreeIPA.</summary>
    private async Task<TestOutcome> TestFreeIpaAsync(LinuxDomainOptions options, CancellationToken cancellationToken)
    {
        var record = "_ldap._tcp." + options.Domain.Trim().Trim('.');
        List<string> servers;
        if (options.Server?.Trim() is { Length: > 0 } given)
        {
            servers = [given];
        }
        else
        {
            var (found, failure) = await FindAsync(record, "Aucun serveur FreeIPA dans le DNS.", cancellationToken);
            if (failure is not null)
            {
                return failure;
            }

            servers = [.. found.Select(r => r.Target)];
        }

        foreach (var server in servers.Take(MaxServers))
        {
            if (await tcp.ConnectAsync(server, 443, cancellationToken) is not { } elapsed)
            {
                continue;
            }

            if (Certificates(await pages.ReadAsync(new Uri($"http://{server}/ipa/config/ca.crt"), cancellationToken)) is not [var first, ..])
            {
                return new TestOutcome(false, $"{server} répond, mais ce n'est pas un serveur FreeIPA.", $"http://{server}/ipa/config/ca.crt");
            }

            using var certificate = X509CertificateLoader.LoadCertificate(first);
            var milliseconds = Math.Max(1, (long)elapsed.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
            return new TestOutcome(true, $"{server} répond (FreeIPA, {milliseconds} ms)", certificate.Subject);
        }

        return new TestOutcome(false, servers.Count == 1 ? $"{servers[0]} ne répond pas (port 443)." : "Aucun serveur FreeIPA ne répond (port 443).", string.Join('\n', servers));
    }

    /// <summary>Chaque serveur est essayé ; le premier en échec donne le résultat.</summary>
    private async Task<TestOutcome> TestLdapAsync(LinuxDomainOptions options, string? password, byte[]? authority, CancellationToken cancellationToken)
    {
        var certificates = Certificates(authority);
        if (authority is not null && certificates.Count == 0)
        {
            return new TestOutcome(false, "Certificat de l'autorité illisible.");
        }

        var servers = LinuxLdapDirectory.Servers(options);
        if (servers.Count == 0)
        {
            var (found, failure) = await FindAsync($"_ldap._tcp.{LinuxLdapDirectory.Domain(options)}", "Aucun serveur LDAP dans le DNS.", cancellationToken);
            if (failure is not null)
            {
                return failure;
            }

            servers = [.. found.Take(MaxServers).Select(r => new LinuxLdapServer(r.Target, r.Port, r.Port == 636))];
        }

        var isDirectory = options.Ldap.Schema == LinuxLdapSchema.ActiveDirectory;
        var account = password is { Length: > 0 } && options.Account?.Trim() is { Length: > 0 } name ? name : null;
        var lines = new List<string>();
        TestOutcome? first = null, wrong = null;
        foreach (var server in servers)
        {
            var question = new LdapQuestion(
                server, options.Ldap.StartTls, options.Ldap.VerifyCertificate, certificates, account, account is null ? null : password, LinuxLdapDirectory.SearchBase(options),
                isDirectory ? "user" : "posixAccount", isDirectory ? "sAMAccountName" : "uid");
            var outcome = await AskAsync(question, options.Ldap.SignIn, cancellationToken);
            lines.Add(outcome.Detail is { Length: > 0 } detail && !outcome.IsSuccess ? $"{outcome.Message}\n{detail}" : outcome.Message);
            first ??= outcome;
            wrong ??= outcome.IsSuccess ? null : outcome;
        }

        if (wrong is null && options.Ldap.SignIn == LinuxLdapSignIn.Kerberos && await CheckKerberosAsync(options, cancellationToken) is { } silent)
        {
            return silent;
        }

        return (wrong ?? first!) with { Detail = string.Join('\n', lines) };
    }

    private async Task<TestOutcome> AskAsync(LdapQuestion question, LinuxLdapSignIn signIn, CancellationToken cancellationToken)
    {
        var host = question.Server.Host;
        try
        {
            var answer = await ldap.AskAsync(question, cancellationToken);
            if (answer.User is null)
            {
                return new TestOutcome(false, $"{host} : aucun compte sous la base de recherche.", question.SearchBase);
            }

            if (!answer.IsEncrypted && signIn == LinuxLdapSignIn.Ldap)
            {
                // SSSD n'envoie jamais le mot de passe d'une session en clair.
                try
                {
                    await ldap.CheckEncryptionAsync(question, cancellationToken);
                }
                catch (LdapProbeException ex)
                {
                    return new TestOutcome(false, $"{host} : aucune session ne s'ouvrira, {ex.Message}.", ex.Detail);
                }
            }

            return new TestOutcome(true, $"{host} répond ({(answer.IsEncrypted ? "chiffré" : "en clair")}, compte trouvé : {answer.User})");
        }
        catch (LdapProbeException ex)
        {
            return new TestOutcome(false, $"{host} : {ex.Message}.", ex.Detail);
        }
    }

    private async Task<TestOutcome?> CheckKerberosAsync(LinuxDomainOptions options, CancellationToken cancellationToken)
    {
        var given = LinuxLdapServer.Parse(options.Ldap.KerberosServer);
        var (host, port) = (given?.Host, given is null or { Port: 389 } ? KerberosPort : given.Port);
        if (host is null)
        {
            var realm = options.Realm?.Trim() is { Length: > 0 } name ? name.ToLowerInvariant() : LinuxLdapDirectory.Domain(options);
            var (found, failure) = await FindAsync($"_kerberos._tcp.{realm}", "Aucun serveur Kerberos dans le DNS.", cancellationToken);
            if (failure is not null)
            {
                return failure;
            }

            (host, port) = (found[0].Target, found[0].Port);
        }

        return await tcp.ConnectAsync(host, port, cancellationToken) is null ? new TestOutcome(false, $"{host} ne répond pas (Kerberos, port {port}).") : null;
    }

    private async Task<(IReadOnlyList<SrvRecord> Records, TestOutcome? Failure)> FindAsync(string record, string nothing, CancellationToken cancellationToken)
    {
        try
        {
            var records = await dns.LookupAsync(record, cancellationToken);
            return (records, records.Count == 0 ? new TestOutcome(false, nothing, record) : null);
        }
        catch (IOException ex)
        {
            return ([], new TestOutcome(false, ex.Message, record));
        }
    }

    /// <summary>Certificats d'un fichier PEM, DER ou PKCS #7, en DER ; vide s'il est illisible.</summary>
    internal static List<byte[]> Certificates(byte[]? content)
    {
        if (content is not { Length: > 0 })
        {
            return [];
        }

        var certificates = new X509Certificate2Collection();
        try
        {
            if (content.AsSpan().IndexOf("-----BEGIN CERTIFICATE-----"u8) >= 0)
            {
                certificates.ImportFromPem(System.Text.Encoding.Latin1.GetString(content));
            }
            else if (X509Certificate2.GetCertContentType(content) == X509ContentType.Pkcs7)
            {
#pragma warning disable SYSLIB0057 // X509CertificateLoader ne lit pas PKCS #7.
                certificates.Import(content);
#pragma warning restore SYSLIB0057
            }
            else
            {
                certificates.Add(X509CertificateLoader.LoadCertificate(content));
            }
        }
        catch (CryptographicException)
        {
            return [];
        }

        var bytes = certificates.Select(c => c.RawData).ToList();
        foreach (var certificate in certificates)
        {
            certificate.Dispose();
        }

        return bytes;
    }
}
