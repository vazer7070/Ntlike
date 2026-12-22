using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ntlike.Core.Files;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.Services.Desktop;

/// <summary>Certificat lu dans un fichier.</summary>
/// <param name="Name">Nom courant du sujet.</param>
/// <param name="Issuer">Nom courant de l'émetteur.</param>
/// <param name="IsAuthority">Certificat d'une autorité de certification.</param>
/// <param name="SignsCode">Usage prévu : signature de code.</param>
public sealed record CertificateFact(
    string Name, string Subject, string Issuer, DateTime ValidFrom, DateTime ValidUntil, string Thumbprint, bool IsSelfSigned, bool IsAuthority, bool SignsCode, bool HasPrivateKey);

/// <summary>Certificats d'un fichier, lus comme à la construction.</summary>
public static class CertificateFacts
{
    private const int BlobHeader = 12;
    private const uint CertificateContent = 32;
    private const string CodeSigning = "1.3.6.1.5.5.7.3.3";

    /// <summary>Vrai pour un fichier avec clé privée (.pfx, .p12).</summary>
    public static bool IsPfx(string? path) =>
        path is not null && (path.Trim().EndsWith(".pfx", StringComparison.OrdinalIgnoreCase) || path.Trim().EndsWith(".p12", StringComparison.OrdinalIgnoreCase));

    /// <summary>Certificats du premier élément de <c>additions.certificates</c>.</summary>
    internal static object? Read(PlanContext context, IReadOnlyList<PlanStep> steps)
    {
        var item = context.Preset.Additions.Certificates[0];
        if (IsPfx(item.Path))
        {
            return context.Inputs.TryReadBytes(FilesPlanner.ResolveInputPath(context, item.Path)) is { } content ? ReadPfx(content, Password(context, item)) : null;
        }

        return steps.SelectMany(s => s.Actions).OfType<ApplyRegistryAction>().SelectMany(a => a.Operations)
            .Where(o => o.Name == "Blob" && o.Data is not null)
            .Select(o => FromBlob(Convert.FromHexString(o.Data!)))
            .OfType<CertificateFact>()
            .ToList();
    }

    /// <summary>Magasin proposé : racine, autorité intermédiaire, éditeur, ou personnel avec une clé privée.</summary>
    public static CertificateStoreKind SuggestStore(string path, IReadOnlyList<CertificateFact> certificates)
    {
        ArgumentNullException.ThrowIfNull(certificates);
        return IsPfx(path) ? CertificateStoreKind.Personal
            : certificates.Count == 0 || certificates.Any(c => c is { IsSelfSigned: true, SignsCode: false }) ? CertificateStoreKind.Root
            : certificates.Any(c => c.IsAuthority) ? CertificateStoreKind.IntermediateAuthority
            : certificates.Any(c => c.SignsCode) ? CertificateStoreKind.TrustedPublisher
            : CertificateStoreKind.TrustedPeople;
    }

    private static string? Password(PlanContext context, CertificateAddition item)
    {
        try
        {
            return context.Secrets.Resolve(item.Password, "Mot de passe");
        }
        catch (SecretResolutionException)
        {
            return null;
        }
    }

    private static List<CertificateFact>? ReadPfx(byte[] content, string? password)
    {
        try
        {
            var certificates = X509CertificateLoader.LoadPkcs12Collection(content, password, X509KeyStorageFlags.EphemeralKeySet);
            var facts = certificates.OrderByDescending(c => c.HasPrivateKey).Select(Describe).ToList();
            foreach (var certificate in certificates)
            {
                certificate.Dispose();
            }

            return facts;
        }
        catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Élément de magasin : suite de « propriété, 1, longueur, données » ; le certificat est la propriété 32.</summary>
    private static CertificateFact? FromBlob(byte[] blob)
    {
        for (var offset = 0; offset + BlobHeader <= blob.Length;)
        {
            var property = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(offset));
            var length = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(offset + 8));
            offset += BlobHeader;
            if (length < 0 || length > blob.Length - offset)
            {
                return null;
            }

            if (property == CertificateContent)
            {
                try
                {
                    using var certificate = X509CertificateLoader.LoadCertificate(blob.AsSpan(offset, length));
                    return Describe(certificate);
                }
                catch (CryptographicException)
                {
                    return null;
                }
            }

            offset += length;
        }

        return null;
    }

    private static CertificateFact Describe(X509Certificate2 certificate) => new(
        Name(certificate, forIssuer: false),
        certificate.Subject,
        Name(certificate, forIssuer: true),
        certificate.NotBefore,
        certificate.NotAfter,
        certificate.Thumbprint,
        certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData),
        certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(e => e.CertificateAuthority),
        certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(e => e.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == CodeSigning)),
        certificate.HasPrivateKey);

    private static string Name(X509Certificate2 certificate, bool forIssuer) =>
        certificate.GetNameInfo(X509NameType.SimpleName, forIssuer) is { Length: > 0 } name ? name : forIssuer ? certificate.Issuer : certificate.Subject;
}
