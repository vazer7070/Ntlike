using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Additions;

/// <summary>Certificats lus en C# et écrits au format des magasins du registre (élément de certificat sérialisé).</summary>
internal static class CertificateFiles
{
    private const uint HashProperty = 3;
    private const uint CertificateContent = 32;

    /// <summary>
    /// Certificats DER d'un fichier .cer, .crt, .pem ou .p7b, sans doublon.
    /// </summary>
    /// <exception cref="CryptographicException">Contenu non reconnu.</exception>
    public static IReadOnlyList<byte[]> Read(byte[] content)
    {
        var blocks = new List<byte[]>();
        var text = Encoding.Latin1.GetString(content);
        if (text.Contains("-----BEGIN ", StringComparison.Ordinal))
        {
            var rest = text.AsSpan();
            while (PemEncoding.TryFind(rest, out var fields))
            {
                var label = rest[fields.Label].ToString();
                if (label.Contains("CERTIFICATE", StringComparison.Ordinal) && !label.Contains("REQUEST", StringComparison.Ordinal) || label is "PKCS7" or "CMS")
                {
                    blocks.Add(Convert.FromBase64String(rest[fields.Base64Data].ToString()));
                }

                rest = rest[fields.Location.End..];
            }
        }
        else if (text.TrimStart().StartsWith("MII", StringComparison.Ordinal))
        {
            // Base64 sans en-tête, tel que l'enregistrent certains outils.
            blocks.Add(FromBase64(text));
        }
        else
        {
            blocks.Add(content);
        }

        var certificates = new List<byte[]>();
        foreach (var block in blocks)
        {
            certificates.AddRange(ReadDer(block));
        }

        if (certificates.Count == 0)
        {
            throw new CryptographicException("aucun certificat dans ce fichier");
        }

        return certificates.DistinctBy(Convert.ToHexString).ToList();
    }

    /// <summary>Empreinte SHA-1 en majuscules : nom de la clé dans le magasin.</summary>
    public static string Thumbprint(byte[] der) => Convert.ToHexString(SHA1.HashData(der));

    /// <summary>
    /// Valeur <c>Blob</c> : suite d'éléments « propriété, 1, longueur » (entiers de 32 bits petit-boutistes) et données ; empreinte
    /// SHA-1 (3) puis certificat (32).
    /// </summary>
    public static byte[] ToBlob(byte[] der)
    {
        using var stream = new MemoryStream();
        Write(stream, HashProperty, SHA1.HashData(der));
        Write(stream, CertificateContent, der);
        return stream.ToArray();
    }

    public static RegistryOperation ToOperation(byte[] der, CertificateStoreKind store) => new()
    {
        Key = $@"HKLM\SOFTWARE\Microsoft\SystemCertificates\{RegistryStore(store)}\Certificates\{Thumbprint(der)}",
        Name = "Blob",
        Type = RegistryValueType.Binary,
        Data = Convert.ToHexString(ToBlob(der)),
    };

    /// <summary>Nom du magasin dans le registre.</summary>
    public static string RegistryStore(CertificateStoreKind store) => store switch
    {
        CertificateStoreKind.Root => "ROOT",
        CertificateStoreKind.IntermediateAuthority => "CA",
        CertificateStoreKind.TrustedPublisher => "TrustedPublisher",
        CertificateStoreKind.TrustedPeople => "TrustedPeople",
        CertificateStoreKind.Disallowed => "Disallowed",
        _ => "MY",
    };

    /// <summary>Vrai si le fichier .pfx s'ouvre avec ce mot de passe.</summary>
    public static bool CanOpenPfx(byte[] content, string? password)
    {
        try
        {
            var collection = X509CertificateLoader.LoadPkcs12Collection(content, password, X509KeyStorageFlags.EphemeralKeySet);
            foreach (var certificate in collection)
            {
                certificate.Dispose();
            }

            return collection.Count > 0;
        }
        catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static IEnumerable<byte[]> ReadDer(byte[] der)
    {
        if (IsSignedData(der))
        {
            return ReadSignedData(der);
        }

        using var certificate = X509CertificateLoader.LoadCertificate(der);
        return [certificate.RawData];
    }

    private static bool IsSignedData(byte[] der)
    {
        try
        {
            var content = new AsnReader(der, AsnEncodingRules.BER).ReadSequence();
            return content.PeekTag().HasSameClassAndValue(Asn1Tag.ObjectIdentifier);
        }
        catch (AsnContentException)
        {
            return false;
        }
    }

    /// <summary>PKCS #7 SignedData (RFC 2315, RFC 5652) : ensemble <c>certificates</c>, étiquette [0].</summary>
    private static List<byte[]> ReadSignedData(byte[] der)
    {
        try
        {
            var contentInfo = new AsnReader(der, AsnEncodingRules.BER).ReadSequence();
            if (contentInfo.ReadObjectIdentifier() != "1.2.840.113549.1.7.2")
            {
                throw new CryptographicException("ce fichier PKCS #7 ne contient pas de certificats");
            }

            var signedData = contentInfo.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)).ReadSequence();
            signedData.ReadInteger();
            signedData.ReadEncodedValue();
            signedData.ReadEncodedValue();
            var tag = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
            var result = new List<byte[]>();
            if (signedData.HasData && signedData.PeekTag() == tag)
            {
                var certificates = signedData.ReadSetOf(skipSortOrderValidation: true, tag);
                while (certificates.HasData)
                {
                    var isCertificate = certificates.PeekTag() == Asn1Tag.Sequence;
                    var value = certificates.ReadEncodedValue();
                    if (isCertificate)
                    {
                        result.Add(value.ToArray());
                    }
                }
            }

            return result;
        }
        catch (AsnContentException ex)
        {
            throw new CryptographicException("fichier PKCS #7 invalide", ex);
        }
    }

    private static byte[] FromBase64(string text)
    {
        try
        {
            return Convert.FromBase64String(text);
        }
        catch (FormatException ex)
        {
            throw new CryptographicException("contenu Base64 invalide", ex);
        }
    }

    private static void Write(MemoryStream stream, uint property, byte[] data)
    {
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(header, property);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], data.Length);
        stream.Write(header);
        stream.Write(data);
    }
}
