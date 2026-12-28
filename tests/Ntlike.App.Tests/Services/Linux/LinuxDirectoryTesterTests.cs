using System.Formats.Asn1;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Unattend;
using Ntlike.App.Tests.ViewModels.Unattend;
using Ntlike.Core.Linux.Domain;

namespace Ntlike.App.Tests.Services.Linux;

/// <summary>Bouton « Tester » de FreeIPA et de LDAP, et le client LDAP face à un serveur local.</summary>
public sealed class LinuxDirectoryTesterTests
{
    private readonly FakeDns _dns = new();
    private readonly FakeTcp _tcp = new();
    private readonly FakeLdap _ldap = new();
    private readonly FakePages _pages = new();

    [Fact]
    public async Task FreeIPA_repond_et_donne_son_certificat()
    {
        _dns.Records.AddRange([new SrvRecord(0, 100, 389, "ipa1.exemple.lan"), new SrvRecord(1, 100, 389, "ipa2.exemple.lan")]);
        _tcp.Reachable.Add("ipa2.exemple.lan");
        _pages.Contents["http://ipa2.exemple.lan/ipa/config/ca.crt"] = Encoding.ASCII.GetBytes(Authority("EXEMPLE.LAN").ExportCertificatePem());

        var outcome = await TestAsync(d => d.Directory = LinuxDirectory.FreeIpa);

        Assert.Equal((true, "ipa2.exemple.lan répond (FreeIPA, 3 ms)", "CN=EXEMPLE.LAN"), (outcome.IsSuccess, outcome.Message, outcome.Detail));
        Assert.Equal("_ldap._tcp.exemple.lan", _dns.LastName);
    }

    [Fact]
    public async Task FreeIPA_absent_est_explique()
    {
        Assert.Equal("Aucun serveur FreeIPA dans le DNS.", (await TestAsync(d => d.Directory = LinuxDirectory.FreeIpa)).Message);
        Assert.Equal("web.exemple.lan ne répond pas (port 443).", (await TestAsync(Given)).Message);
        _tcp.Reachable.Add("web.exemple.lan");
        Assert.Equal("web.exemple.lan répond, mais ce n'est pas un serveur FreeIPA.", (await TestAsync(Given)).Message);

        static void Given(LinuxDomainOptions options) => (options.Directory, options.Server) = (LinuxDirectory.FreeIpa, "web.exemple.lan");
    }

    [Fact]
    public async Task Un_serveur_LDAP_en_echec_donne_le_resultat()
    {
        _ldap.Servers["ldap1"] = "alice";
        _ldap.Servers["ldap2"] = new LdapProbeException("certificat refusé", "Autorité inconnue");

        var outcome = await TestAsync(d => Ldap(d, "ldap1", "ldaps://ldap2"));

        Assert.Equal((false, "ldap2 : certificat refusé."), (outcome.IsSuccess, outcome.Message));
        Assert.Equal("ldap1 répond (chiffré, compte trouvé : alice)\nldap2 : certificat refusé.\nAutorité inconnue", outcome.Detail);
        Assert.All(_ldap.Questions, q => Assert.Null(q.Account));
    }

    /// <summary>SSSD n'ouvre une session que par StartTLS, même quand l'annuaire est lu en clair.</summary>
    [Fact]
    public async Task Un_annuaire_en_clair_qui_refuse_StartTLS_n_ouvre_aucune_session()
    {
        _ldap.Servers["ldap1"] = "alice";
        Assert.Equal("ldap1 répond (en clair, compte trouvé : alice)", (await TestAsync(d => { Ldap(d, "ldap1"); d.Ldap.StartTls = false; })).Message);

        _ldap.EncryptionFailure = new LdapProbeException("StartTLS refusé");
        Assert.Equal("ldap1 : aucune session ne s'ouvrira, StartTLS refusé.", (await TestAsync(d => { Ldap(d, "ldap1"); d.Ldap.StartTls = false; })).Message);
    }

    [Fact]
    public async Task Une_base_sans_compte_ou_un_serveur_Kerberos_muet_est_un_echec()
    {
        _ldap.Servers["ldap1"] = null;
        Assert.Equal("ldap1 : aucun compte sous la base de recherche.", (await TestAsync(d => Ldap(d, "ldap1"))).Message);

        _ldap.Servers["ldap1"] = "alice";
        Assert.Equal("kdc.exemple.lan ne répond pas (Kerberos, port 88).", (await TestAsync(Kerberos)).Message);
        _tcp.Reachable.Add("kdc.exemple.lan");
        Assert.True((await TestAsync(Kerberos)).IsSuccess);

        static void Kerberos(LinuxDomainOptions options)
        {
            Ldap(options, "ldap1");
            (options.Ldap.SignIn, options.Ldap.KerberosServer) = (LinuxLdapSignIn.Kerberos, "kdc.exemple.lan");
        }
    }

    [Fact]
    public async Task Sans_adresse_les_serveurs_LDAP_viennent_du_DNS()
    {
        _dns.Records.AddRange([new SrvRecord(0, 100, 636, "ldap1"), new SrvRecord(0, 100, 389, "ldap2")]);
        (_ldap.Servers["ldap1"], _ldap.Servers["ldap2"]) = ("alice", "alice");

        Assert.True((await TestAsync(d => Ldap(d))).IsSuccess);

        Assert.Equal(["ldaps://ldap1", "ldap://ldap2"], _ldap.Questions.Select(q => q.Server.ToString()));
    }

    [Theory]
    [InlineData(false, true, true, "alice")]
    [InlineData(true, true, true, "alice")]
    [InlineData(false, false, false, "alice")]
    [InlineData(false, true, false, "certificat refusé")]
    [InlineData(true, true, false, "certificat refusé")]
    public async Task Le_client_lit_un_vrai_serveur(bool isTls, bool startTls, bool hasAuthority, string expected)
    {
        using var server = new LocalLdapServer();
        var question = server.Question(isTls, startTls) with { Authority = hasAuthority ? [server.Certificate.RawData] : [] };

        var result = await AskAsync(question);

        Assert.Equal(expected, result);
        if (expected == "alice")
        {
            Assert.Equal(isTls || startTls, server.WasEncrypted);
        }
    }

    [Theory]
    [InlineData("mauvais", "dc=exemple", "compte de lecture refusé")]
    [InlineData(null, "dc=exemple", "lecture anonyme refusée")]
    [InlineData("secret", "dc=absent", "base de recherche inconnue ou refusée")]
    [InlineData("secret", "dc=vide", "")]
    public async Task Le_client_dit_ce_que_le_serveur_refuse(string? password, string searchBase, string expected)
    {
        using var server = new LocalLdapServer();
        Assert.Equal(expected, await AskAsync(server.Question(false, true) with { VerifyCertificate = false, Account = password is null ? null : "cn=lecture", Password = password, SearchBase = searchBase }));
    }

    [Fact]
    public async Task Un_serveur_absent_ou_qui_ne_parle_pas_LDAP_est_signale()
    {
        using var server = new LocalLdapServer { Garbage = true };
        var question = server.Question(false, false);
        Assert.Equal("réponse incompréhensible", await AskAsync(question));

        server.Dispose();
        Assert.StartsWith("pas de réponse (port ", await AskAsync(question), StringComparison.Ordinal);
    }

    [Fact]
    public void Un_certificat_est_lu_en_PEM_et_en_DER()
    {
        using var certificate = Authority("Racine");
        var pem = certificate.ExportCertificatePem();

        Assert.Equal(certificate.RawData, Assert.Single(LinuxDirectoryTester.Certificates(certificate.RawData)));
        Assert.Equal(2, LinuxDirectoryTester.Certificates(Encoding.ASCII.GetBytes("Racine\n" + pem + "\n" + pem)).Count);
        Assert.Empty(LinuxDirectoryTester.Certificates("bonjour"u8.ToArray()));
        Assert.Empty(LinuxDirectoryTester.Certificates(null));
    }

    private static async Task<string> AskAsync(LdapQuestion question)
    {
        try
        {
            return (await new LdapProbe().AskAsync(question)).User ?? string.Empty;
        }
        catch (LdapProbeException ex)
        {
            return ex.Message;
        }
    }

    private Task<TestOutcome> TestAsync(Action<LinuxDomainOptions> change)
    {
        var options = new LinuxDomainOptions { Enabled = true, Domain = "exemple.lan" };
        change(options);
        return new LinuxDirectoryTester(new DomainControllerTester(_dns, _tcp), _dns, _tcp, _ldap, _pages).TestAsync(options, null, null);
    }

    private static void Ldap(LinuxDomainOptions options, params string[] servers)
    {
        options.Directory = LinuxDirectory.Ldap;
        options.Ldap.Servers.AddRange(servers);
    }

    private static X509Certificate2 Authority(string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null);
    }

    /// <summary>Annuaire d'un seul compte : lecture avec <c>secret</c>, base <c>dc=exemple</c>.</summary>
    private sealed class LocalLdapServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public LocalLdapServer()
        {
            _listener.Start();
            _ = ServeAsync();
        }

        public X509Certificate2 Certificate { get; } = Authority("127.0.0.1");

        public bool Garbage { get; init; }

        public bool WasEncrypted { get; private set; }

        public LdapQuestion Question(bool isTls, bool startTls) =>
            new(new LinuxLdapServer("127.0.0.1", ((IPEndPoint)_listener.LocalEndpoint).Port, isTls), startTls, true, [], "cn=lecture", "secret", "dc=exemple", "posixAccount", "uid");

        public void Dispose() => _listener.Dispose();

        private async Task ServeAsync()
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync();
                Stream stream = client.GetStream();
                var first = new byte[1];
                await client.Client.ReceiveAsync(first, SocketFlags.Peek);
                if (Garbage)
                {
                    await stream.WriteAsync("HTTP/1.1 400 Bad Request\r\n\r\n"u8.ToArray());
                    return;
                }

                // 0x16 : poignée de main TLS.
                if (first[0] == 0x16)
                {
                    stream = await EncryptAsync(stream);
                }

                while (true)
                {
                    var buffer = new byte[4096];
                    var length = await stream.ReadAsync(buffer);
                    if (length == 0)
                    {
                        return;
                    }

                    var message = new AsnReader(buffer.AsMemory(0, length), AsnEncodingRules.BER).ReadSequence();
                    message.TryReadInt32(out var id);
                    switch (message.PeekTag().TagValue)
                    {
                        case 23:
                            await stream.WriteAsync(Result(id, 24, 0));
                            stream = await EncryptAsync(stream);
                            break;
                        case 0:
                            var bind = message.ReadSequence(new Asn1Tag(TagClass.Application, 0));
                            bind.ReadInteger();
                            var name = bind.ReadOctetString();
                            var password = Encoding.UTF8.GetString(bind.ReadOctetString(new Asn1Tag(TagClass.ContextSpecific, 0)));
                            await stream.WriteAsync(Result(id, 1, name.Length == 0 ? 48 : password == "secret" ? 0 : 49));
                            break;
                        case 3:
                            var root = Encoding.UTF8.GetString(message.ReadSequence(new Asn1Tag(TagClass.Application, 3)).ReadOctetString());
                            if (root == "dc=exemple")
                            {
                                await stream.WriteAsync(Entry(id));
                            }

                            await stream.WriteAsync(Result(id, 5, root switch { "dc=exemple" => 4, "dc=vide" => 0, _ => 32 }));
                            break;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or System.Security.Authentication.AuthenticationException)
            {
                // Fin de l'essai.
            }
        }

        private async Task<Stream> EncryptAsync(Stream inner)
        {
            var stream = new SslStream(inner);
            await stream.AuthenticateAsServerAsync(Certificate);
            WasEncrypted = true;
            return stream;
        }

        private static byte[] Result(int id, int tag, int code) => Message(id, w =>
        {
            using (w.PushSequence(new Asn1Tag(TagClass.Application, tag)))
            {
                w.WriteEnumeratedValue((LdapCode)code);
                w.WriteOctetString([]);
                w.WriteOctetString("essai"u8);
            }
        });

        private static byte[] Entry(int id) => Message(id, w =>
        {
            using (w.PushSequence(new Asn1Tag(TagClass.Application, 4)))
            {
                w.WriteOctetString("uid=alice,dc=exemple"u8);
                using (w.PushSequence())
                using (w.PushSequence())
                {
                    w.WriteOctetString("uid"u8);
                    using (w.PushSetOf())
                    {
                        w.WriteOctetString("alice"u8);
                    }
                }
            }
        });

        private static byte[] Message(int id, Action<AsnWriter> write)
        {
            var writer = new AsnWriter(AsnEncodingRules.BER);
            using (writer.PushSequence())
            {
                writer.WriteInteger(id);
                write(writer);
            }

            return writer.Encode();
        }

        private enum LdapCode
        {
            Success,
        }
    }
}
