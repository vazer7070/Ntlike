using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ntlike.Core.Drivers.Signing;

namespace Ntlike.Core.SecureBoot;

/// <summary>Signature Authenticode d'un fichier de démarrage, contrôlée jusqu'à l'autorité.</summary>
public sealed record BootSignature
{
    /// <summary>Autorité reconnue dans la chaîne ; <see cref="BootAuthority.None"/> si la signature est fausse.</summary>
    public required BootAuthority Authority { get; init; }

    /// <summary>Signataire, puis chaque certificat qui signe le précédent. Chaque lien est vérifié.</summary>
    public required IReadOnlyList<X509Certificate2> Chain { get; init; }

    /// <summary>Ce qui rend la signature fausse ; null si elle est bonne.</summary>
    public string? Problem { get; init; }

    public bool IsValid => Problem is null;

    /// <summary>Nom du signataire.</summary>
    public string? Signer => Chain.Count > 0 ? BootAuthorities.Name(Chain[0]) : null;

    /// <summary>Nom affiché de l'autorité : celui du certificat du site ou de l'autorité inconnue s'il y en a un.</summary>
    public string AuthorityName => Problem is not null
        ? "signature fausse"
        : Authority is BootAuthority.Site or BootAuthority.Other ? BootAuthorities.Name(Chain[^1]) : BootAuthorities.Name(Authority);

    /// <summary>Lit un message PKCS#7 de la table des signatures.</summary>
    internal static BootSignature Read(byte[] message, PortableExecutable file, BootFileReader reader)
    {
        try
        {
            return ReadMessage(message, file, reader);
        }
        catch (Exception ex) when (ex is AsnContentException or CryptographicException or ArgumentException or OverflowException)
        {
            return Broken("signature illisible", []);
        }
    }

    private static BootSignature ReadMessage(byte[] message, PortableExecutable file, BootFileReader reader)
    {
        var root = new AsnReader(message, AsnEncodingRules.BER).ReadSequence();

        // PKCS#7 enveloppé, ou SignedData seul : le micrologiciel accepte les deux.
        AsnReader signed;
        if (root.PeekTag() == Asn1Tag.ObjectIdentifier)
        {
            if (root.ReadObjectIdentifier() != "1.2.840.113549.1.7.2")
            {
                return Broken("signature illisible", []);
            }

            signed = root.ReadSequence(Context(0)).ReadSequence();
        }
        else
        {
            signed = root;
        }

        signed.ReadInteger();
        signed.ReadSetOf(skipSortOrderValidation: true);
        var info = signed.ReadSequence();
        if (info.ReadObjectIdentifier() != "1.3.6.1.4.1.311.2.1.4" || !info.HasData)
        {
            return Broken("signature d'un autre contenu", []);
        }

        var content = info.ReadSequence(Context(0)).ReadEncodedValue();
        var certificates = new List<X509Certificate2>();
        if (signed.HasData && signed.PeekTag().HasSameClassAndValue(Context(0)))
        {
            var set = signed.ReadSetOf(skipSortOrderValidation: true, Context(0));
            while (set.HasData)
            {
                var encoded = set.ReadEncodedValue();
                try
                {
                    certificates.Add(X509CertificateLoader.LoadCertificate(encoded.Span));
                }
                catch (CryptographicException)
                {
                    // Certificat d'une autre forme : il ne sert pas à la chaîne.
                }
            }
        }

        if (signed.HasData && signed.PeekTag().HasSameClassAndValue(Context(1)))
        {
            signed.ReadEncodedValue();
        }

        var signers = signed.ReadSetOf(skipSortOrderValidation: true);
        if (!signers.HasData)
        {
            return Broken("message sans signature", []);
        }

        var (signer, problem) = DriverCatalog.Verify(signers.ReadSequence(), content, certificates);
        IReadOnlyList<X509Certificate2> chain = signer is null ? [] : BuildChain(signer, certificates, reader);
        if (problem is null)
        {
            var indirect = new AsnReader(content, AsnEncodingRules.BER).ReadSequence();
            indirect.ReadEncodedValue();
            var digest = indirect.ReadSequence();
            var algorithm = DriverCatalog.Algorithm(digest.ReadSequence().ReadObjectIdentifier());
            problem = algorithm is not { } name ? "algorithme d'empreinte non pris en charge"
                : file.Hash(name).AsSpan().SequenceEqual(digest.ReadOctetString()) ? null
                : "fichier modifié après la signature";
        }

        return problem is null ? new BootSignature { Authority = chain.Select(reader.AuthorityOf).FirstOrDefault(a => a is not null) ?? BootAuthority.Other, Chain = chain } : Broken(problem, chain);
    }

    private static BootSignature Broken(string problem, IReadOnlyList<X509Certificate2> chain) =>
        new() { Authority = BootAuthority.None, Chain = chain, Problem = problem };

    /// <summary>
    /// Chaîne du signataire vers l'autorité, arrêtée au premier certificat connu : c'est lui que db contient, et pas sa racine. Les certificats du
    /// message ne suffisent pas toujours : ceux de Microsoft et du site complètent.
    /// </summary>
    private static List<X509Certificate2> BuildChain(X509Certificate2 signer, IReadOnlyList<X509Certificate2> message, BootFileReader reader)
    {
        var chain = new List<X509Certificate2> { signer };
        var candidates = reader.KnownCertificates.Concat(message).ToList();
        while (chain.Count < 10)
        {
            var last = chain[^1];
            if (reader.AuthorityOf(last) is not null)
            {
                break;
            }

            var issuer = candidates.Find(c => !chain.Contains(c) && CertificateSignature.IsSignedBy(last, c));
            if (issuer is null)
            {
                break;
            }

            chain.Add(issuer);
        }

        return chain;
    }

    private static Asn1Tag Context(int number) => new(TagClass.ContextSpecific, number, isConstructed: true);
}

/// <summary>Lien entre deux certificats, vérifié par la clé et non par les noms, sans les magasins du système ni les dates.</summary>
internal static class CertificateSignature
{
    public static bool IsSignedBy(X509Certificate2 certificate, X509Certificate2 issuer)
    {
        if (!certificate.IssuerName.RawData.AsSpan().SequenceEqual(issuer.SubjectName.RawData))
        {
            return false;
        }

        try
        {
            var (signed, oid, signature) = Parts(certificate);
            var algorithm = oid switch
            {
                "1.2.840.113549.1.1.5" => HashAlgorithmName.SHA1,
                "1.2.840.113549.1.1.11" or "1.2.840.10045.4.3.2" => HashAlgorithmName.SHA256,
                "1.2.840.113549.1.1.12" or "1.2.840.10045.4.3.3" => HashAlgorithmName.SHA384,
                "1.2.840.113549.1.1.13" or "1.2.840.10045.4.3.4" => HashAlgorithmName.SHA512,
                _ => default,
            };
            if (algorithm.Name is null)
            {
                return false;
            }

            using var rsa = issuer.GetRSAPublicKey();
            if (rsa is not null)
            {
                return rsa.VerifyData(signed.Span, signature, algorithm, RSASignaturePadding.Pkcs1);
            }

            using var ecdsa = issuer.GetECDsaPublicKey();
            return ecdsa?.VerifyData(signed.Span, signature, algorithm, DSASignatureFormat.Rfc3279DerSequence) == true;
        }
        catch (Exception ex) when (ex is AsnContentException or CryptographicException)
        {
            return false;
        }
    }

    /// <summary>Empreinte SHA-256 de la partie signée d'un certificat : c'est elle qu'une base dbx retient (EFI_CERT_X509_SHA256).</summary>
    public static byte[] SignedPartHash(X509Certificate2 certificate) => SHA256.HashData(Parts(certificate).Signed.Span);

    private static (ReadOnlyMemory<byte> Signed, string Algorithm, byte[] Signature) Parts(X509Certificate2 certificate)
    {
        var reader = new AsnReader(certificate.RawDataMemory, AsnEncodingRules.DER).ReadSequence();
        var signed = reader.ReadEncodedValue();
        var algorithm = reader.ReadSequence().ReadObjectIdentifier();
        return (signed, algorithm, reader.ReadBitString(out _));
    }
}
