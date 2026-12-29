using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Ntlike.Core.Tests.Drivers;

/// <summary>Écrit des catalogues de signature avec un certificat d'essai, comme inf2cat et signtool.</summary>
internal static class TestCatalog
{
    public const string Whql = "1.3.6.1.4.1.311.10.3.5";
    public const string Attestation = "1.3.6.1.4.1.311.10.3.5.1";
    private const string CodeSigning = "1.3.6.1.5.5.7.3.3";
    private const string Sha256 = "2.16.840.1.101.3.4.2.1";

    public static X509Certificate2 Certificate(string name, params string[] usages)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}, O={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var collection = new OidCollection();
        foreach (var usage in usages.Prepend(CodeSigning))
        {
            collection.Add(new Oid(usage));
        }

        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(collection, false));
        return request.CreateSelfSigned(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2040, 1, 1, 0, 0, 0, TimeSpan.Zero));
    }

    /// <param name="certificate">Signataire ; null = catalogue non signé.</param>
    /// <param name="files">Contenu des fichiers couverts.</param>
    /// <param name="asText">Empreintes écrites en hexadécimal UTF-16 (makecat), sinon en binaire.</param>
    /// <param name="hasCertificate">Le message contient le certificat.</param>
    public static byte[] Build(X509Certificate2? certificate, IEnumerable<byte[]> files, bool asText = false, bool hasCertificate = true)
    {
        return Sign(certificate, List(files, asText), "1.3.6.1.4.1.311.10.1", hasCertificate);
    }

    /// <summary>Message PKCS#7 qui contient et signe ce contenu.</summary>
    public static byte[] Sign(X509Certificate2? certificate, byte[] list, string type, bool hasCertificate = true)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier("1.2.840.113549.1.7.2");
            using (writer.PushSequence(Context(0)))
            using (writer.PushSequence())
            {
                writer.WriteInteger(1);
                using (writer.PushSetOf())
                {
                    WriteAlgorithm(writer, Sha256);
                }

                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier(type);
                    using (writer.PushSequence(Context(0)))
                    {
                        writer.WriteEncodedValue(list);
                    }
                }

                if (certificate is not null && hasCertificate)
                {
                    using (writer.PushSetOf(Context(0)))
                    {
                        writer.WriteEncodedValue(certificate.RawData);
                    }
                }

                using (writer.PushSetOf())
                {
                    if (certificate is not null)
                    {
                        WriteSigner(writer, certificate, list, type);
                    }
                }
            }
        }

        return writer.Encode();
    }

    private static Asn1Tag Context(int number) => new(TagClass.ContextSpecific, number, isConstructed: true);

    private static byte[] List(IEnumerable<byte[]> files, bool asText)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier("1.3.6.1.4.1.311.12.1.1");
            }

            writer.WriteOctetString(new byte[16]);
            writer.WriteUtcTime(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            WriteAlgorithm(writer, "1.3.6.1.4.1.311.12.1.3");
            using (writer.PushSequence())
            {
                foreach (var file in files)
                {
                    var hash = SHA256.HashData(file);
                    using (writer.PushSequence())
                    {
                        writer.WriteOctetString(asText ? Encoding.Unicode.GetBytes(Convert.ToHexString(hash) + "\0") : hash);
                        using (writer.PushSetOf())
                        using (writer.PushSequence())
                        {
                            writer.WriteObjectIdentifier("1.3.6.1.4.1.311.12.2.1");
                            using (writer.PushSetOf())
                            {
                                writer.WriteOctetString([1, 2, 3]);
                            }
                        }
                    }
                }
            }
        }

        return writer.Encode();
    }

    private static void WriteSigner(AsnWriter writer, X509Certificate2 certificate, byte[] list, string type)
    {
        AsnDecoder.ReadEncodedValue(list, AsnEncodingRules.DER, out var offset, out var length, out _);
        var attributes = new AsnWriter(AsnEncodingRules.DER);
        using (attributes.PushSetOf())
        {
            Attribute("1.2.840.113549.1.9.3", w => w.WriteObjectIdentifier(type));
            Attribute("1.2.840.113549.1.9.4", w => w.WriteOctetString(SHA256.HashData(list.AsSpan(offset, length))));
        }

        var signed = attributes.Encode();
        using var key = certificate.GetRSAPrivateKey()!;
        using (writer.PushSequence())
        {
            writer.WriteInteger(1);
            using (writer.PushSequence())
            {
                writer.WriteEncodedValue(certificate.IssuerName.RawData);
                writer.WriteInteger(certificate.SerialNumberBytes.Span);
            }

            WriteAlgorithm(writer, Sha256);
            var tagged = signed.ToArray();
            tagged[0] = 0xA0;
            writer.WriteEncodedValue(tagged);
            WriteAlgorithm(writer, "1.2.840.113549.1.1.1");
            writer.WriteOctetString(key.SignData(signed, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        }

        void Attribute(string oid, Action<AsnWriter> value)
        {
            using (attributes.PushSequence())
            {
                attributes.WriteObjectIdentifier(oid);
                using (attributes.PushSetOf())
                {
                    value(attributes);
                }
            }
        }
    }

    private static void WriteAlgorithm(AsnWriter writer, string oid)
    {
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(oid);
            writer.WriteNull();
        }
    }
}
