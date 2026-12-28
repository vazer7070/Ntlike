using System.Formats.Asn1;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Ntlike.Core.Linux.Domain;

namespace Ntlike.App.Services.Linux;

/// <summary>Question posée à un serveur LDAP.</summary>
/// <param name="Server">Serveur.</param>
/// <param name="StartTls">Chiffrer une liaison <c>ldap://</c>.</param>
/// <param name="VerifyCertificate">Refuser un certificat qui n'est pas valable.</param>
/// <param name="Authority">Certificats de l'autorité ; vide = celles de cet ordinateur.</param>
/// <param name="Account">Nom complet du compte de lecture ; null = anonyme.</param>
/// <param name="SearchBase">Base de recherche.</param>
/// <param name="UserClass">Classe des comptes.</param>
/// <param name="UserName">Attribut du nom d'un compte.</param>
public sealed record LdapQuestion(
    LinuxLdapServer Server, bool StartTls, bool VerifyCertificate, IReadOnlyList<byte[]> Authority, string? Account, string? Password, string SearchBase, string UserClass, string UserName)
{
    /// <summary>Le mot de passe n'est jamais écrit.</summary>
    public override string ToString() => Server.ToString();
}

/// <summary>Réponse d'un serveur LDAP.</summary>
/// <param name="IsEncrypted">La liaison est chiffrée.</param>
/// <param name="User">Premier compte trouvé ; null si aucun.</param>
public sealed record LdapAnswer(bool IsEncrypted, string? User);

/// <summary>Serveur LDAP qui refuse une étape ; le message convient à l'écran.</summary>
public sealed class LdapProbeException(string message, string? detail = null) : IOException(message)
{
    /// <summary>Réponse du serveur.</summary>
    public string? Detail { get; } = detail;
}

/// <summary>Essai d'un serveur LDAP.</summary>
public interface ILdapProbe
{
    /// <summary>Connexion, chiffrement, ouverture de session, puis recherche d'un compte.</summary>
    /// <exception cref="LdapProbeException">Le serveur ne répond pas ou refuse.</exception>
    Task<LdapAnswer> AskAsync(LdapQuestion question, CancellationToken cancellationToken = default);

    /// <summary>Le serveur accepte-t-il StartTLS avec un certificat valable ?</summary>
    /// <exception cref="LdapProbeException">Le serveur ne répond pas ou refuse.</exception>
    Task CheckEncryptionAsync(LdapQuestion question, CancellationToken cancellationToken = default);
}

/// <summary>Client LDAP minimal (RFC 4511) : StartTLS, liaison simple et recherche, sans dépendre du client LDAP du système.</summary>
public sealed class LdapProbe : ILdapProbe
{
    private const int MaxMessage = 1 << 20;
    private const string StartTlsRequest = "1.3.6.1.4.1.1466.20037";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public async Task<LdapAnswer> AskAsync(LdapQuestion question, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(question);
        return await RunAsync(question, question.StartTls, async (stream, token) =>
        {
            await BindAsync(stream, question.Account, question.Password, token).ConfigureAwait(false);
            return new LdapAnswer(stream is SslStream, await SearchAsync(stream, question, token).ConfigureAwait(false));
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task CheckEncryptionAsync(LdapQuestion question, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(question);
        return RunAsync(question, startTls: true, (_, _) => Task.FromResult(true), cancellationToken);
    }

    private static async Task<T> RunAsync<T>(LdapQuestion question, bool startTls, Func<Stream, CancellationToken, Task<T>> ask, CancellationToken cancellationToken)
    {
        var server = question.Server;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        using var client = new TcpClient();
        try
        {
            try
            {
                await client.ConnectAsync(server.Host, server.Port, timeout.Token).ConfigureAwait(false);
            }
            catch (SocketException ex)
            {
                throw new LdapProbeException(ex.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData ? "nom inconnu du DNS" : $"pas de réponse (port {server.Port})", ex.Message);
            }

            Stream stream = client.GetStream();
            if (server.IsTls)
            {
                stream = await EncryptAsync(stream, question, timeout.Token).ConfigureAwait(false);
            }
            else if (startTls)
            {
                await SendAsync(stream, 1, w =>
                {
                    using (w.PushSequence(new Asn1Tag(TagClass.Application, 23)))
                    {
                        w.WriteOctetString(Encoding.ASCII.GetBytes(StartTlsRequest), new Asn1Tag(TagClass.ContextSpecific, 0));
                    }
                }, timeout.Token).ConfigureAwait(false);
                var (code, detail) = Result(await ReceiveAsync(stream, timeout.Token).ConfigureAwait(false));
                if (code != 0)
                {
                    throw new LdapProbeException("StartTLS refusé", Describe(code, detail));
                }

                stream = await EncryptAsync(stream, question, timeout.Token).ConfigureAwait(false);
            }

            await using (stream.ConfigureAwait(false))
            {
                return await ask(stream, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LdapProbeException($"pas de réponse (port {server.Port})");
        }
        catch (Exception ex) when (ex is AsnContentException or SocketException or (IOException and not LdapProbeException))
        {
            throw new LdapProbeException("réponse incompréhensible", ex.Message);
        }
    }

    private static async Task<Stream> EncryptAsync(Stream inner, LdapQuestion question, CancellationToken cancellationToken)
    {
        string? refusal = null;
        var stream = new SslStream(inner, leaveInnerStreamOpen: false);
        try
        {
            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = question.Server.Host,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
                {
                    refusal = question.VerifyCertificate ? Refusal(question, certificate, chain, errors) : null;
                    return refusal is null;
                },
            }, cancellationToken).ConfigureAwait(false);
            return stream;
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw new LdapProbeException(refusal is null ? "chiffrement impossible" : "certificat refusé", refusal ?? ex.Message);
        }
    }

    private static string? Refusal(LdapQuestion question, X509Certificate? certificate, X509Chain? received, SslPolicyErrors errors)
    {
        if (certificate is not X509Certificate2 server)
        {
            return "Le serveur n'a pas de certificat.";
        }

        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            return $"Le certificat est celui de {server.GetNameInfo(X509NameType.DnsName, false)}.";
        }

        if (question.Authority.Count == 0)
        {
            return errors == SslPolicyErrors.None ? null : $"Autorité inconnue de cet ordinateur, ou certificat expiré : {server.GetNameInfo(X509NameType.SimpleName, true)}.";
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        foreach (var authority in question.Authority)
        {
            chain.ChainPolicy.CustomTrustStore.Add(X509CertificateLoader.LoadCertificate(authority));
        }

        foreach (var element in received?.ChainElements ?? Enumerable.Empty<X509ChainElement>())
        {
            chain.ChainPolicy.ExtraStore.Add(element.Certificate);
        }

        return chain.Build(server) ? null : string.Join(' ', chain.ChainStatus.Select(s => s.StatusInformation.Trim())) is { Length: > 0 } text ? text : "Autorité différente de celle du fichier.";
    }

    private static async Task BindAsync(Stream stream, string? account, string? password, CancellationToken cancellationToken)
    {
        await SendAsync(stream, 2, w =>
        {
            using (w.PushSequence(new Asn1Tag(TagClass.Application, 0)))
            {
                w.WriteInteger(3);
                w.WriteOctetString(Encoding.UTF8.GetBytes(account ?? string.Empty));
                w.WriteOctetString(Encoding.UTF8.GetBytes(account is null ? string.Empty : password ?? string.Empty), new Asn1Tag(TagClass.ContextSpecific, 0));
            }
        }, cancellationToken).ConfigureAwait(false);
        var (code, detail) = Result(await ReceiveAsync(stream, cancellationToken).ConfigureAwait(false));
        if (code != 0)
        {
            throw new LdapProbeException(account is null ? "lecture anonyme refusée" : "compte de lecture refusé", Describe(code, detail));
        }
    }

    /// <summary>Premier compte sous la base.</summary>
    private static async Task<string?> SearchAsync(Stream stream, LdapQuestion question, CancellationToken cancellationToken)
    {
        await SendAsync(stream, 3, w =>
        {
            using (w.PushSequence(new Asn1Tag(TagClass.Application, 3)))
            {
                w.WriteOctetString(Encoding.UTF8.GetBytes(question.SearchBase));
                w.WriteEnumeratedValue(Scope.Subtree);
                w.WriteEnumeratedValue(Aliases.Never);
                w.WriteInteger(1);
                w.WriteInteger(8);
                w.WriteBoolean(false);

                // (&(objectClass=…)(uid=*))
                using (w.PushSetOf(new Asn1Tag(TagClass.ContextSpecific, 0)))
                {
                    using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 3)))
                    {
                        w.WriteOctetString("objectClass"u8);
                        w.WriteOctetString(Encoding.UTF8.GetBytes(question.UserClass));
                    }

                    w.WriteOctetString(Encoding.UTF8.GetBytes(question.UserName), new Asn1Tag(TagClass.ContextSpecific, 7));
                }

                using (w.PushSequence())
                {
                    w.WriteOctetString(Encoding.UTF8.GetBytes(question.UserName));
                }
            }
        }, cancellationToken).ConfigureAwait(false);

        string? user = null;
        while (true)
        {
            var message = await ReceiveAsync(stream, cancellationToken).ConfigureAwait(false);
            switch (message.PeekTag())
            {
                case { TagClass: TagClass.Application, TagValue: 4 }:
                    user ??= User(message.ReadSequence(new Asn1Tag(TagClass.Application, 4)));
                    break;
                case { TagClass: TagClass.Application, TagValue: 19 }:
                    break;
                default:
                    var (code, detail) = Result(message);

                    // 4 : le serveur s'arrête au premier compte, comme demandé.
                    return code is 0 or 4 ? user : throw new LdapProbeException(code == 32 ? "base de recherche inconnue ou refusée" : "recherche refusée", Describe(code, detail));
            }
        }
    }

    private static string User(AsnReader entry)
    {
        var name = Encoding.UTF8.GetString(entry.ReadOctetString());
        var attributes = entry.ReadSequence();
        while (attributes.HasData)
        {
            var attribute = attributes.ReadSequence();
            attribute.ReadOctetString();
            var values = attribute.ReadSetOf();
            if (values.HasData)
            {
                return Encoding.UTF8.GetString(values.ReadOctetString());
            }
        }

        return name;
    }

    private static async Task SendAsync(Stream stream, int id, Action<AsnWriter> write, CancellationToken cancellationToken)
    {
        var writer = new AsnWriter(AsnEncodingRules.BER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(id);
            write(writer);
        }

        await stream.WriteAsync(writer.Encode(), cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Message suivant, sans son enveloppe ni son numéro.</summary>
    private static async Task<AsnReader> ReceiveAsync(Stream stream, CancellationToken cancellationToken)
    {
        var bytes = new List<byte>(await ReadAsync(stream, 2, cancellationToken).ConfigureAwait(false));
        int length = bytes[1];
        if (length >= 0x80)
        {
            var extra = await ReadAsync(stream, length & 0x7F, cancellationToken).ConfigureAwait(false);
            bytes.AddRange(extra);
            length = extra.Length is 0 or > 4 ? -1 : extra.Aggregate(0, (total, b) => (total << 8) | b);
        }

        if (length is < 0 or > MaxMessage)
        {
            throw new IOException("Longueur de message impossible.");
        }

        bytes.AddRange(await ReadAsync(stream, length, cancellationToken).ConfigureAwait(false));
        var message = new AsnReader(bytes.ToArray(), AsnEncodingRules.BER).ReadSequence();
        message.ReadInteger();
        return message;
    }

    private static async Task<byte[]> ReadAsync(Stream stream, int count, CancellationToken cancellationToken)
    {
        var bytes = new byte[count];
        await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        return bytes;
    }

    private static (int Code, string Detail) Result(AsnReader message)
    {
        var body = message.ReadSequence(new Asn1Tag(TagClass.Application, message.PeekTag().TagValue));
        var code = (int)new System.Numerics.BigInteger(body.ReadEnumeratedBytes().Span, isBigEndian: true);
        body.ReadOctetString();
        return (code, Encoding.UTF8.GetString(body.ReadOctetString()).TrimEnd('\0'));
    }

    private static string Describe(int code, string detail) => detail.Length > 0 ? $"LDAP {code} : {detail}" : $"LDAP {code}";

    private enum Scope
    {
        Base,
        One,
        Subtree,
    }

    private enum Aliases
    {
        Never,
    }
}
