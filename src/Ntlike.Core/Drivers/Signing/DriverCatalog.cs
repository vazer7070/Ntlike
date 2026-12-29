using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Drivers.Signing;

/// <summary>
/// Catalogue de signature (<c>.cat</c>) : liste d'empreintes (CTL) dans un message PKCS#7 signé. Lu sans Windows, pour dire de quoi une signature est
/// faite partout où NTLike s'exécute.
/// </summary>
public sealed class DriverCatalog
{
    private const string SignedData = "1.2.840.113549.1.7.2";
    private const string TrustList = "1.3.6.1.4.1.311.10.1";
    private const string IndirectData = "1.3.6.1.4.1.311.2.1.4";
    private const string MessageDigest = "1.2.840.113549.1.9.4";

    private readonly HashSet<string> _hashes;

    private DriverCatalog(HashSet<string> hashes, X509Certificate2? signer, IReadOnlyList<X509Certificate2> certificates, string? problem)
    {
        _hashes = hashes;
        Signer = signer;
        Certificates = certificates;
        Problem = problem;
    }

    /// <summary>Certificat du signataire ; null s'il manque au message.</summary>
    public X509Certificate2? Signer { get; }

    /// <summary>Certificats du message.</summary>
    public IReadOnlyList<X509Certificate2> Certificates { get; }

    /// <summary>Ce qui rend la signature invalide ; null si le catalogue est intact.</summary>
    public string? Problem { get; }

    /// <summary>Nombre d'empreintes.</summary>
    public int Count => _hashes.Count;

    /// <summary>L'empreinte de ce fichier (SHA-256 ou SHA-1) est dans le catalogue.</summary>
    public bool Contains(ReadOnlySpan<byte> file)
    {
#pragma warning disable CA5350 // SHA-1 : empreinte des catalogues anciens, choisie par leur auteur.
        return _hashes.Contains(Convert.ToHexString(SHA256.HashData(file))) || _hashes.Contains(Convert.ToHexString(SHA1.HashData(file)));
#pragma warning restore CA5350
    }

    /// <summary>Lit un catalogue ; null si le fichier n'en est pas un.</summary>
    public static DriverCatalog? Read(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        try
        {
            return ReadMessage(content, TrustList) is { } message ? new DriverCatalog(Hashes(message.Content), message.Signer, message.Certificates, message.Problem) : null;
        }
        catch (Exception ex) when (ex is AsnContentException or CryptographicException or ArgumentException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>Contenu et signature d'un message PKCS#7.</summary>
    /// <param name="content">Message.</param>
    /// <param name="type">Type du contenu attendu.</param>
    /// <returns>Null si le message contient autre chose.</returns>
    internal static (ReadOnlyMemory<byte> Content, X509Certificate2? Signer, IReadOnlyList<X509Certificate2> Certificates, string? Problem)? ReadMessage(ReadOnlyMemory<byte> content, string type)
    {
        var message = new AsnReader(content, AsnEncodingRules.BER).ReadSequence();
        if (message.ReadObjectIdentifier() != SignedData)
        {
            return null;
        }

        var signed = message.ReadSequence(Context(0)).ReadSequence();
        signed.ReadInteger();
        signed.ReadSetOf();
        var info = signed.ReadSequence();
        if (info.ReadObjectIdentifier() != type || !info.HasData)
        {
            return null;
        }

        var list = info.ReadSequence(Context(0)).ReadEncodedValue();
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
                    // Certificat d'une autre forme : il n'est pas celui du signataire.
                }
            }
        }

        if (signed.HasData && signed.PeekTag().HasSameClassAndValue(Context(1)))
        {
            signed.ReadEncodedValue();
        }

        var signers = signed.HasData ? signed.ReadSetOf(skipSortOrderValidation: true) : null;
        if (signers is not { HasData: true })
        {
            return (list, null, certificates, "catalogue sans signature");
        }

        var (signer, problem) = Verify(signers.ReadSequence(), list, certificates);
        return (list, signer, certificates, problem);
    }

    private static Asn1Tag Context(int number) => new(TagClass.ContextSpecific, number, isConstructed: true);

    private static HashSet<string> Hashes(ReadOnlyMemory<byte> list)
    {
        var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reader = new AsnReader(list, AsnEncodingRules.BER).ReadSequence();

        // Usage, identifiant de la liste, dates et algorithme précèdent les entrées : seule séquence dont les éléments commencent par une empreinte.
        while (reader.HasData)
        {
            if (reader.PeekTag() != Asn1Tag.Sequence)
            {
                reader.ReadEncodedValue();
                continue;
            }

            var entries = reader.ReadSequence();
            while (entries.HasData && entries.PeekTag() == Asn1Tag.Sequence)
            {
                var entry = entries.ReadSequence();
                if (!entry.HasData || !entry.PeekTag().HasSameClassAndValue(Asn1Tag.PrimitiveOctetString))
                {
                    break;
                }

                AddHash(hashes, entry.ReadOctetString());
                if (entry.HasData)
                {
                    AddIndirectHashes(hashes, entry.ReadSetOf(skipSortOrderValidation: true));
                }
            }
        }

        return hashes;
    }

    /// <summary>Identifiant d'une entrée : l'empreinte elle-même, ou son écriture hexadécimale en UTF-16 dans les catalogues de makecat et inf2cat.</summary>
    private static void AddHash(HashSet<string> hashes, byte[] identifier)
    {
        if (identifier.Length is 20 or 32)
        {
            hashes.Add(Convert.ToHexString(identifier));
        }
        else if (identifier.Length >= 80 && Encoding.Unicode.GetString(identifier).TrimEnd('\0') is { Length: 40 or 64 } text && text.All(char.IsAsciiHexDigit))
        {
            hashes.Add(text);
        }
    }

    private static void AddIndirectHashes(HashSet<string> hashes, AsnReader attributes)
    {
        while (attributes.HasData)
        {
            var attribute = attributes.ReadSequence();
            if (attribute.ReadObjectIdentifier() != IndirectData)
            {
                continue;
            }

            var values = attribute.ReadSetOf(skipSortOrderValidation: true);
            while (values.HasData)
            {
                var value = values.ReadSequence();
                value.ReadEncodedValue();
                var digest = value.ReadSequence();
                digest.ReadEncodedValue();
                AddHash(hashes, digest.ReadOctetString());
            }
        }
    }

    /// <summary>Contrôle la signature d'un message PKCS#7 sur son contenu.</summary>
    internal static (X509Certificate2? Signer, string? Problem) Verify(AsnReader info, ReadOnlyMemory<byte> list, List<X509Certificate2> certificates)
    {
        info.ReadInteger();
        X509Certificate2? signer;
        if (info.PeekTag() == Asn1Tag.Sequence)
        {
            var identifier = info.ReadSequence();
            var issuer = identifier.ReadEncodedValue();
            var serial = identifier.ReadIntegerBytes();
            signer = certificates.Find(c => c.SerialNumberBytes.Span.SequenceEqual(serial.Span) && c.IssuerName.RawData.AsSpan().SequenceEqual(issuer.Span));
        }
        else
        {
            var key = info.ReadOctetString(new Asn1Tag(TagClass.ContextSpecific, 0));
            signer = certificates.Find(c => c.Extensions.OfType<X509SubjectKeyIdentifierExtension>().Any(e => e.SubjectKeyIdentifierBytes.Span.SequenceEqual(key)));
        }

        var algorithm = Algorithm(info.ReadSequence().ReadObjectIdentifier());
        ReadOnlyMemory<byte> attributes = default;
        if (info.PeekTag().HasSameClassAndValue(Context(0)))
        {
            attributes = info.ReadEncodedValue();
        }

        info.ReadEncodedValue();
        var signature = info.ReadOctetString();
        if (signer is null)
        {
            return (null, "certificat du signataire absent");
        }

        if (algorithm is not { } name)
        {
            return (signer, "algorithme d'empreinte non pris en charge");
        }

        // Empreinte du contenu, sans son en-tête (PKCS#7).
        var content = AsnDecoder.ReadEncodedValue(list.Span, AsnEncodingRules.BER, out var offset, out var length, out _) == Asn1Tag.Sequence ? list.Slice(offset, length) : list;
        byte[] signedHash;
        if (attributes.Length > 0)
        {
            // Les attributs sont signés comme un SET, pas avec leur étiquette du message.
            var set = attributes.ToArray();
            set[0] = 0x31;
            if (Digest(set) is not { } digest || !digest.AsSpan().SequenceEqual(CryptographicOperations.HashData(name, content.Span)))
            {
                return (signer, "contenu modifié après la signature");
            }

            signedHash = CryptographicOperations.HashData(name, set);
        }
        else
        {
            signedHash = CryptographicOperations.HashData(name, content.Span);
        }

        using var rsa = signer.GetRSAPublicKey();
        using var ecdsa = rsa is null ? signer.GetECDsaPublicKey() : null;
        var isValid = rsa?.VerifyHash(signedHash, signature, name, RSASignaturePadding.Pkcs1)
            ?? ecdsa?.VerifyHash(signedHash, signature, DSASignatureFormat.Rfc3279DerSequence);
        return (signer, isValid switch { true => null, false => "signature fausse", _ => "clé non prise en charge" });
    }

    private static byte[]? Digest(byte[] attributes)
    {
        var reader = new AsnReader(attributes, AsnEncodingRules.BER).ReadSetOf(skipSortOrderValidation: true);
        while (reader.HasData)
        {
            var attribute = reader.ReadSequence();
            if (attribute.ReadObjectIdentifier() == MessageDigest)
            {
                return attribute.ReadSetOf(skipSortOrderValidation: true).ReadOctetString();
            }
        }

        return null;
    }

    internal static HashAlgorithmName? Algorithm(string oid) => oid switch
    {
        "1.3.14.3.2.26" => HashAlgorithmName.SHA1,
        "2.16.840.1.101.3.4.2.1" => HashAlgorithmName.SHA256,
        "2.16.840.1.101.3.4.2.2" => HashAlgorithmName.SHA384,
        "2.16.840.1.101.3.4.2.3" => HashAlgorithmName.SHA512,
        _ => null,
    };
}
