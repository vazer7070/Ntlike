using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ntlike.Core.Drivers.Signing;

namespace Ntlike.Core.Languages.Sources;

/// <summary>État de la signature d'un fichier .cab.</summary>
public enum CabinetSignatureState
{
    /// <summary>Signé par Microsoft et intact.</summary>
    Valid,

    /// <summary>Aucune signature.</summary>
    Unsigned,

    /// <summary>Modifié depuis sa signature, ou signature fausse.</summary>
    Broken,

    /// <summary>Signé par un autre éditeur, ou par une autorité inconnue de Windows.</summary>
    OtherPublisher,

    /// <summary>Pas un fichier .cab.</summary>
    NotCabinet,
}

/// <summary>Signature Authenticode d'un .cab, contrôlée sans Windows ; la chaîne de confiance l'est en plus quand NTLike s'exécute sous Windows.</summary>
/// <param name="State">Résultat.</param>
/// <param name="Signer">Organisation du signataire.</param>
/// <param name="Reason">Ce qui ne va pas.</param>
public sealed record CabinetSignature(CabinetSignatureState State, string? Signer = null, string? Reason = null)
{
    internal const string IndirectData = "1.3.6.1.4.1.311.2.1.4";
    private const string Organization = "2.5.4.10";
    internal const string Publisher = "Microsoft Corporation";
    private const int MaxSignature = 1024 * 1024;

    /// <summary>Contrôle un .cab.</summary>
    /// <param name="file">Contenu, où l'on peut se déplacer.</param>
    public static CabinetSignature Check(Stream file) => Check(file, checksAuthority: true);

    /// <param name="file">Contenu.</param>
    /// <param name="checksAuthority">Faux pour les essais, dont le certificat n'est connu d'aucun Windows.</param>
    internal static CabinetSignature Check(Stream file, bool checksAuthority)
    {
        ArgumentNullException.ThrowIfNull(file);
        Span<byte> header = stackalloc byte[60];
        file.Position = 0;
        if (file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length || !header[..4].SequenceEqual("MSCF"u8))
        {
            return new CabinetSignature(CabinetSignatureState.NotCabinet);
        }

        // Zone réservée de vingt octets : position et taille de la signature, qui termine le fichier.
        const int ReservedFlag = 4;
        if ((BinaryPrimitives.ReadUInt16LittleEndian(header[30..]) & ReservedFlag) == 0 || BinaryPrimitives.ReadUInt16LittleEndian(header[36..]) != 20)
        {
            return new CabinetSignature(CabinetSignatureState.Unsigned);
        }

        long start = BinaryPrimitives.ReadUInt32LittleEndian(header[44..]);
        long length = BinaryPrimitives.ReadUInt32LittleEndian(header[48..]);
        if (start == 0 || length == 0)
        {
            return new CabinetSignature(CabinetSignatureState.Unsigned);
        }

        if (start < header.Length || length > MaxSignature || start + length != file.Length)
        {
            return new CabinetSignature(CabinetSignatureState.Broken, Reason: "signature hors du fichier");
        }

        var content = new byte[length];
        file.Position = start;
        file.ReadExactly(content);
        try
        {
            if (DriverCatalog.ReadMessage(content, IndirectData) is not { } message)
            {
                return new CabinetSignature(CabinetSignatureState.Broken, Reason: "signature d'un type inconnu");
            }

            var signer = message.Signer is { } certificate ? OrganizationOf(certificate) : null;
            if (message.Problem is { } problem)
            {
                return new CabinetSignature(CabinetSignatureState.Broken, signer, problem);
            }

            var (algorithm, expected) = Digest(message.Content);
            if (!Hash(file, header, start, algorithm).AsSpan().SequenceEqual(expected))
            {
                return new CabinetSignature(CabinetSignatureState.Broken, signer, "fichier modifié après la signature");
            }

            return signer != Publisher ? new CabinetSignature(CabinetSignatureState.OtherPublisher, signer)
                : checksAuthority && IsTrusted(message.Signer!, message.Certificates) == false ? new CabinetSignature(CabinetSignatureState.OtherPublisher, signer, "autorité inconnue de Windows")
                : new CabinetSignature(CabinetSignatureState.Valid, signer);
        }
        catch (Exception ex) when (ex is AsnContentException or CryptographicException or ArgumentException or OverflowException)
        {
            return new CabinetSignature(CabinetSignatureState.Broken, Reason: "signature illisible");
        }
    }

    /// <summary>Empreinte du fichier sans ce que la signature ou la mise en série change : réservé, numéro de série, zone de la signature.</summary>
    private static byte[] Hash(Stream file, ReadOnlySpan<byte> header, long end, HashAlgorithmName algorithm)
    {
        using var hash = IncrementalHash.CreateHash(algorithm);
        hash.AppendData(header[..4]);
        hash.AppendData(header[8..34]);
        hash.AppendData(header[56..60]);
        file.Position = header.Length;
        var buffer = new byte[1024 * 1024];
        for (var rest = end - header.Length; rest > 0;)
        {
            var count = file.Read(buffer, 0, (int)Math.Min(buffer.Length, rest));
            if (count == 0)
            {
                throw new CryptographicException("Fichier incomplet.");
            }

            hash.AppendData(buffer, 0, count);
            rest -= count;
        }

        return hash.GetHashAndReset();
    }

    private static (HashAlgorithmName Algorithm, byte[] Digest) Digest(ReadOnlyMemory<byte> content)
    {
        var data = new AsnReader(content, AsnEncodingRules.BER).ReadSequence();
        data.ReadEncodedValue();
        var digest = data.ReadSequence();
        var algorithm = digest.ReadSequence().ReadObjectIdentifier() switch
        {
            "1.3.14.3.2.26" => HashAlgorithmName.SHA1,
            "2.16.840.1.101.3.4.2.1" => HashAlgorithmName.SHA256,
            "2.16.840.1.101.3.4.2.2" => HashAlgorithmName.SHA384,
            _ => throw new CryptographicException("Algorithme inconnu."),
        };
        return (algorithm, digest.ReadOctetString());
    }

    internal static string? OrganizationOf(X509Certificate2 certificate) =>
        certificate.SubjectName.EnumerateRelativeDistinguishedNames().FirstOrDefault(n => !n.HasMultipleElements && n.GetSingleElementType().Value == Organization)?.GetSingleElementValue();

    internal static bool? IsTrusted(X509Certificate2 signer, IReadOnlyList<X509Certificate2> certificates)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.IgnoreNotTimeValid;
        chain.ChainPolicy.ExtraStore.AddRange(certificates.ToArray());
        return chain.Build(signer);
    }
}
